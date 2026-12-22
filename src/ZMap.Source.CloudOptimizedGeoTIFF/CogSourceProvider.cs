using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NetTopologySuite.Geometries;
using TagImageFileFormat;
using ZMap.Model;
using ZMap.Source;
using ZMap.TileGrid;
using ProjNet.CoordinateSystems;

namespace ZMap.Source.CloudOptimizedGeoTIFF;

/// <summary>
/// COG GeoTIFF 数据源 Provider：包装现有 <see cref="COGGeoTiffSource"/> 并发现栅格元数据。
/// </summary>
/// <remarks>
/// COG 按瓦片矩阵行列读取，属于预切片瓦片数据源；Provider 保存已加载原型，
/// 每次请求克隆原型并共享文件快照。
/// </remarks>
public sealed class CogSourceProvider : ISourceProvider, IDisposable
{
    private readonly Dictionary<string, COGGeoTiffSource> _prototypes = new(StringComparer.Ordinal);
    private readonly object _sync = new();
    private int _disposed;

    /// <summary>
    /// Provider 标识。
    /// </summary>
    public string ProviderId => "cog";

    /// <summary>
    /// 数据读取形态。
    /// </summary>
    public SourceDataKind DataKind => SourceDataKind.Tile;

    /// <summary>
    /// 发现 COG 的 SRID、范围、波段数、矩阵集与格式。
    /// </summary>
    /// <param name="definition">文件数据源定义；格式必须为 cog。</param>
    /// <param name="context">包含文件访问策略的打开上下文。</param>
    /// <param name="cancellationToken">候选构建取消信号。</param>
    /// <returns>不含绝对路径的元数据。</returns>
    /// <exception cref="ArgumentException">扩展名、格式或文件内容不合法。</exception>
    /// <exception cref="OperationCanceledException">发现被取消。</exception>
    public async Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
        CancellationToken cancellationToken)
    {
        var file = ResolveFile(definition, context);
        cancellationToken.ThrowIfCancellationRequested();
        var source = new COGGeoTiffSource(file) { FilePolicy = context?.FilePolicy };
        try
        {
            await source.LoadAsync(cancellationToken);
            var bands = ReadBandCount(file);
            AddPrototype(definition.Id, source);
            return new SourceInfo
            {
                Srid = source.Srid > 0 ? source.Srid : null,
                Extent = source.Envelope?.ToModelExtent(),
                Fields = [],
                Format = "cog",
                GridSet = source.GridSet?.Name,
                Bands = bands
            };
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
    /// <returns>调用方负责释放的瓦片 Reader。</returns>
    /// <exception cref="ArgumentException">定义或 Provider 状态不合法。</exception>
    /// <exception cref="OperationCanceledException">打开被取消。</exception>
    public Task<ISourceReader> OpenAsync(SourceDefinition definition, SourceInfo info, SourceOpenContext context,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(info);
        COGGeoTiffSource clone;
        lock (_sync)
        {
            if (_disposed != 0)
            {
                throw new ObjectDisposedException(nameof(CogSourceProvider));
            }

            if (!_prototypes.TryGetValue(definition.Id, out var prototype))
            {
                throw new ArgumentException($"Source '{definition.Id}' was not discovered.", nameof(definition));
            }
            // 引用计数必须在持锁期间增加，避免原型并发释放。
            clone = prototype.Clone();
        }

        return Task.FromResult<ISourceReader>(new CogTileReader(clone, info));
    }

    /// <summary>
    /// 释放已加载原型与共享文件快照。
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

    private void AddPrototype(string id, COGGeoTiffSource source)
    {
        lock (_sync)
        {
            if (_disposed != 0)
            {
                throw new ObjectDisposedException(nameof(CogSourceProvider));
            }

            // 重复构建同一数据源时替换旧原型，旧原型连接池由引用计数安全释放。
            if (_prototypes.Remove(id, out var previous))
            {
                previous.Dispose();
            }

            _prototypes[id] = source;
        }
    }

    private static string ResolveFile(SourceDefinition definition, SourceOpenContext context)
    {
        if (definition is not FileSourceDefinition file)
        {
            throw new ArgumentException("COG provider requires a file source definition.", nameof(definition));
        }

        if (string.IsNullOrWhiteSpace(file.Uri))
        {
            throw new ArgumentException("COG file path is required.", nameof(definition));
        }

        if (!string.Equals(file.Format, "cog", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("COG format must be 'cog'.", nameof(definition));
        }

        var full = context?.FilePolicy?.Validate(file.Uri) ?? Path.GetFullPath(file.Uri);
        var extension = Path.GetExtension(full);
        if (!string.Equals(extension, ".tif", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(extension, ".tiff", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("COG source requires a .tif or .tiff file.", nameof(definition));
        }

        return full;
    }

    private static int? ReadBandCount(string file)
    {
        using var stream = File.OpenRead(file);
        var tiff = TIFF.Load(stream);
        var directory = tiff.ImageFileDirectories.FirstOrDefault();
        return directory == null || directory.SamplesPerPixel <= 0 ? null : (int)directory.SamplesPerPixel;
    }

    private sealed class CogTileReader : ISpatialTileReader
    {
        private readonly COGGeoTiffSource _source;
        private int _disposed;

        internal CogTileReader(COGGeoTiffSource source, SourceInfo info)
        {
            _source = source;
            Info = info;
        }

        public SourceInfo Info { get; }

        /// <summary>获取当前 COG Reader 持有的源瓦片网格。</summary>
        public GridSet GridSet => _source.GridSet;

        /// <summary>获取 COG 文件声明的实际源坐标系。</summary>
        public CoordinateSystem CoordinateSystem => _source.CoordinateSystem;

        public Task<ImageData> ReadAsync(TileReadRequest request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (string.IsNullOrWhiteSpace(request.Matrix))
            {
                throw new ArgumentException("Tile matrix is required.", nameof(request));
            }

            if (!int.TryParse(request.Matrix, out var matrix) || matrix < 0)
            {
                throw new ArgumentException("COG tile matrix must be a non-negative integer.", nameof(request));
            }

            if (request.Column is < 0 or > int.MaxValue || request.Row is < 0 or > int.MaxValue)
            {
                throw new ArgumentException("COG tile column and row are out of range.", nameof(request));
            }

            return _source.GetImageAsync(request.Matrix, (int)request.Column, (int)request.Row, cancellationToken);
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
