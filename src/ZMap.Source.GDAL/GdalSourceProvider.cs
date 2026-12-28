using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NetTopologySuite.Geometries;
using ZMap.Model;
using ZMap.Source;

namespace ZMap.Source.GDAL;

/// <summary>
/// GDAL 栅格数据源 Provider：包装现有 <see cref="GDALSource"/> 并暴露不可变读取契约。
/// </summary>
/// <remarks>
/// GDAL 元数据在引擎构造阶段同步读取；Provider 在构造前应用文件访问策略，
/// 每次请求克隆原型，克隆共享 GDAL 数据集池。
/// </remarks>
public sealed class GdalSourceProvider : ISourceProvider, IFileSourceDependencies, IDisposable
{
    private readonly Dictionary<string, GDALSource> _prototypes = new(StringComparer.Ordinal);
    private readonly object _sync = new();
    private int _disposed;

    /// <summary>
    /// Provider 标识。
    /// </summary>
    public string ProviderId => "gdal";

    /// <summary>
    /// 数据读取形态。
    /// </summary>
    public SourceDataKind DataKind => SourceDataKind.Raster;

    /// <summary>配置存储类型。</summary>
    public SourceStorageKind StorageKind => SourceStorageKind.File;

    /// <summary>返回 GDAL 的主文件关联投影、辅助金字塔和掩膜文件。</summary>
    /// <param name="source">文件数据源定义；不得为 null。</param>
    /// <returns>关联文件路径。</returns>
    public IEnumerable<string> GetDependentFiles(FileSourceDefinition source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (string.IsNullOrWhiteSpace(source.Uri))
        {
            return [];
        }

        return
        [
            Path.ChangeExtension(source.Uri, ".prj"),
            source.Uri + ".aux.xml",
            source.Uri + ".ovr",
            source.Uri + ".msk"
        ];
    }

    /// <summary>
    /// 发现 GDAL 栅格的 SRID、范围与波段数。
    /// </summary>
    /// <param name="definition">文件数据源定义。</param>
    /// <param name="context">包含文件访问策略的打开上下文。</param>
    /// <param name="cancellationToken">候选构建取消信号。</param>
    /// <returns>不含绝对路径的元数据。</returns>
    /// <exception cref="ArgumentException">扩展名、格式或文件内容不合法。</exception>
    /// <exception cref="OperationCanceledException">发现被取消。</exception>
    public Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var file = ResolveFile(definition, context);
        var source = CreateSource(file, context?.FilePolicy);
        try
        {
            var metadata = source.Metadata;
            AddPrototype(definition.Id, source);
            return Task.FromResult(new SourceInfo
            {
                Srid = metadata.SRID > 0 ? metadata.SRID : null,
                Extent = metadata.Extent?.ToModelExtent(),
                Fields = [],
                Format = Path.GetExtension(file).TrimStart('.').ToLowerInvariant(),
                Bands = metadata.Bands > 0 ? metadata.Bands : null
            });
        }
        catch
        {
            source.Dispose();
            throw;
        }
    }

    /// <summary>
    /// 为单次请求打开独立 Reader；Reader 克隆已加载原型。
    /// </summary>
    /// <param name="definition">文件数据源定义。</param>
    /// <param name="info">候选阶段发现的元数据。</param>
    /// <param name="context">打开上下文。</param>
    /// <param name="cancellationToken">请求取消信号。</param>
    /// <returns>调用方负责释放的栅格 Reader。</returns>
    /// <exception cref="ArgumentException">定义或 Provider 状态不合法。</exception>
    /// <exception cref="OperationCanceledException">打开被取消。</exception>
    public Task<ISourceReader> OpenAsync(SourceDefinition definition, SourceInfo info, SourceOpenContext context,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(info);
        GDALSource clone;
        lock (_sync)
        {
            if (_disposed != 0)
            {
                throw new ObjectDisposedException(nameof(GdalSourceProvider));
            }

            if (!_prototypes.TryGetValue(definition.Id, out var prototype))
            {
                throw new ArgumentException($"Source '{definition.Id}' was not discovered.", nameof(definition));
            }
            // 引用计数必须在持锁期间增加，避免原型并发释放。
            clone = prototype.Clone();
        }

        return Task.FromResult<ISourceReader>(new GdalRasterReader(clone, info));
    }

    /// <summary>
    /// 释放已加载原型与 GDAL 数据集池。
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        lock (_sync)
        {
            foreach (var prototype in _prototypes.Values)
            {
                prototype.Dispose();
            }

            _prototypes.Clear();
        }
    }

    private void AddPrototype(string id, GDALSource source)
    {
        lock (_sync)
        {
            if (_disposed != 0)
            {
                throw new ObjectDisposedException(nameof(GdalSourceProvider));
            }

            // 重复构建同一数据源时替换旧原型，旧原型连接池由引用计数安全释放。
            if (_prototypes.Remove(id, out var previous))
            {
                previous.Dispose();
            }

            _prototypes[id] = source;
        }
    }

    private static GDALSource CreateSource(string file, SourceFilePolicy policy)
    {
        policy?.Validate(file);
        foreach (var suffix in new[] { ".aux.xml", ".ovr", ".msk" })
        {
            policy?.Validate(file + suffix);
        }

        policy?.Validate(Path.ChangeExtension(file, ".prj"));
        return new GDALSource(file) { FilePolicy = policy };
    }

    private static string ResolveFile(SourceDefinition definition, SourceOpenContext context)
    {
        if (definition is not FileSourceDefinition file)
        {
            throw new ArgumentException("GDAL provider requires a file source definition.", nameof(definition));
        }

        if (string.IsNullOrWhiteSpace(file.Uri))
        {
            throw new ArgumentException("GDAL file path is required.", nameof(definition));
        }

        var format = file.Format?.Trim();
        if (!string.Equals(format, "gdal", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(format, "geotiff", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(format, "tif", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(format, "tiff", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("GDAL format must be gdal, geotiff, tif or tiff.", nameof(definition));
        }

        var full = context?.FilePolicy?.Validate(file.Uri) ?? Path.GetFullPath(file.Uri);
        var extension = Path.GetExtension(full);
        if (!string.Equals(extension, ".tif", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(extension, ".tiff", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("GDAL source requires a .tif or .tiff file.", nameof(definition));
        }

        return full;
    }

    private sealed class GdalRasterReader : IRasterReader
    {
        private readonly GDALSource _source;
        private int _disposed;

        internal GdalRasterReader(GDALSource source, SourceInfo info)
        {
            _source = source;
            Info = info;
        }

        public SourceInfo Info { get; }

        public Task<ImageData> ReadAsync(RasterReadRequest request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (!request.Bands.IsDefaultOrEmpty)
            {
                throw new NotSupportedException("GDAL band selection is not supported in the first version.");
            }

            if (!string.IsNullOrWhiteSpace(request.Resampling))
            {
                throw new NotSupportedException("GDAL resampling selection is not supported in the first version.");
            }

            if (request.Width <= 0 || request.Height <= 0)
            {
                throw new ArgumentException("Raster width and height must be greater than zero.", nameof(request));
            }

            return _source.GetImageAsync(request.Extent.ToEnvelope(), cancellationToken);
        }

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _source.Dispose();
            }

            return ValueTask.CompletedTask;
        }
    }
}
