using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using NetTopologySuite.Geometries;
using NetTopologySuite.IO;
using ZMap.Model;

namespace ZMap.Source.ShapeFile;

/// <summary>
/// ShapeFile 数据源 Provider：包装现有 <see cref="ShapeFileSource"/> 并发现文件元数据。
/// </summary>
/// <remarks>
/// 文件快照由引擎创建并在克隆间共享；Provider 只保存已加载原型，
/// 每次请求克隆原型，避免并发请求共享文件游标。
/// </remarks>
public sealed class ShapeFileSourceProvider : ISourceProvider, IFileSourceDependencies, IDisposable
{
    private readonly Dictionary<string, ShapeFileSource> _prototypes = new(StringComparer.Ordinal);
    private readonly Lock _sync = new();
    private int _disposed;

    /// <summary>
    /// Provider 标识。
    /// </summary>
    public string ProviderId => "shapefile";

    /// <summary>
    /// 数据读取形态。
    /// </summary>
    public SourceDataKind DataKind => SourceDataKind.Vector;

    /// <summary>配置存储类型。</summary>
    public SourceStorageKind StorageKind => SourceStorageKind.File;

    /// <summary>返回 ShapeFile 的 DBF/SHX/PRJ 关联文件。</summary>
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
            Path.ChangeExtension(source.Uri, ".dbf"),
            Path.ChangeExtension(source.Uri, ".shx"),
            Path.ChangeExtension(source.Uri, ".prj")
        ];
    }

    /// <summary>
    /// 发现 ShapeFile 的 SRID、文件头范围、几何类型与 DBF 字段。
    /// </summary>
    /// <param name="definition">文件数据源定义；格式必须为 shapefile。</param>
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
        var configuredSrid = (definition as FileSourceDefinition)?.SourceSrid;
        var source = new ShapeFileSource(file, configuredSrid) { FilePolicy = context?.FilePolicy };
        try
        {
            ValidateCompanionFiles(source.FilePolicy, source.File);
            await source.LoadAsync(cancellationToken);
            var header = ReadHeader(source.File);
            AddPrototype(definition.Id, source);
            return new SourceInfo
            {
                Srid = source.Srid > 0 ? source.Srid : null,
                Extent = header.Extent?.ToModelExtent(),
                GeometryType = header.GeometryType,
                Fields = ReadFields(source.File),
                Format = "shapefile"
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
    /// <returns>调用方负责释放的矢量 Reader。</returns>
    /// <exception cref="ArgumentException">定义或 Provider 状态不合法。</exception>
    /// <exception cref="OperationCanceledException">打开被取消。</exception>
    public Task<ISourceReader> OpenAsync(SourceDefinition definition, SourceInfo info, SourceOpenContext context,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(info);
        ShapeFileSource clone;
        lock (_sync)
        {
            if (_disposed != 0)
            {
                throw new ObjectDisposedException(nameof(ShapeFileSourceProvider));
            }

            if (!_prototypes.TryGetValue(definition.Id, out var prototype))
            {
                throw new ArgumentException($"Source '{definition.Id}' was not discovered.", nameof(definition));
            }
            // 引用计数必须在持锁期间增加，避免原型并发释放。
            clone = prototype.Clone();
        }

        // 配置中的 sourceSRID 优先于文件元数据，确保 Reader 与发布给渲染器的 SourceInfo 一致。
        clone.Srid = info.Srid ?? clone.Srid;
        return Task.FromResult<ISourceReader>(new ShapeFileVectorReader(clone, info));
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

    private void AddPrototype(string id, ShapeFileSource source)
    {
        lock (_sync)
        {
            if (_disposed != 0)
            {
                throw new ObjectDisposedException(nameof(ShapeFileSourceProvider));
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
            throw new ArgumentException("ShapeFile provider requires a file source definition.", nameof(definition));
        }

        if (string.IsNullOrWhiteSpace(file.Uri))
        {
            throw new ArgumentException("ShapeFile path is required.", nameof(definition));
        }

        if (!string.Equals(file.Format, "shapefile", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("ShapeFile format must be 'shapefile'.", nameof(definition));
        }

        var full = context?.FilePolicy?.Validate(file.Uri) ?? Path.GetFullPath(file.Uri);
        if (!string.Equals(Path.GetExtension(full), ".shp", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("ShapeFile source requires a .shp file.", nameof(definition));
        }

        return full;
    }

    private static void ValidateCompanionFiles(SourceFilePolicy policy, string file)
    {
        if (policy == null)
        {
            return;
        }

        policy.Validate(Path.ChangeExtension(file, ".dbf"));
        policy.Validate(Path.ChangeExtension(file, ".shx"));
        policy.Validate(Path.ChangeExtension(file, ".prj"));
    }

    private static (Envelope Extent, SourceGeometryType? GeometryType) ReadHeader(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var reader = new BinaryReader(stream);
        var fileCode = reader.ReadBytes(4);
        if (stream.Length < 100 || fileCode.Length != 4 || fileCode[0] != 0 || fileCode[1] != 0 ||
            fileCode[2] != 39 || fileCode[3] != 10)
        {
            throw new ArgumentException("ShapeFile header is invalid.", nameof(file));
        }

        stream.Seek(32, SeekOrigin.Begin);
        var shapeType = reader.ReadInt32();
        var minX = reader.ReadDouble();
        var minY = reader.ReadDouble();
        var maxX = reader.ReadDouble();
        var maxY = reader.ReadDouble();
        var extent = minX == 0 && minY == 0 && maxX == 0 && maxY == 0
            ? null
            : new Envelope(minX, maxX, minY, maxY);
        return (extent, MapGeometryType(shapeType));
    }

    private static ImmutableArray<SourceField> ReadFields(string file)
    {
        var dbf = Path.ChangeExtension(file, ".dbf");
        using var stream = new FileStream(dbf, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var reader = new BinaryReader(stream);
        var header = new DbaseFileHeader();
        header.ReadHeader(reader, dbf);
        return header.Fields
            .Select(field => new SourceField
            {
                Name = field.Name,
                Type = field.Type?.Name ?? field.DbaseType.ToString()
            })
            .ToImmutableArray();
    }

    private static SourceGeometryType? MapGeometryType(int shapeType)
    {
        return shapeType switch
        {
            1 or 11 or 21 => SourceGeometryType.Point,
            3 or 13 or 23 => SourceGeometryType.LineString,
            5 or 15 or 25 => SourceGeometryType.Polygon,
            8 or 18 or 28 => SourceGeometryType.MultiPoint,
            _ => null
        };
    }

    private sealed class ShapeFileVectorReader : IVectorReader
    {
        private readonly ShapeFileSource _source;
        private int _disposed;

        internal ShapeFileVectorReader(ShapeFileSource source, SourceInfo info)
        {
            _source = source;
            Info = info;
        }

        public SourceInfo Info { get; }

        public async IAsyncEnumerable<Feature> QueryAsync(VectorReadRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            cancellationToken.ThrowIfCancellationRequested();
            if (!string.IsNullOrWhiteSpace(request.Filter))
            {
                throw new NotSupportedException("ShapeFile request filtering is not supported.");
            }

            if (!request.Fields.IsDefaultOrEmpty)
            {
                throw new NotSupportedException("ShapeFile field projection is not supported in the first version.");
            }

            if (!string.IsNullOrWhiteSpace(request.OrderBy))
            {
                throw new NotSupportedException("ShapeFile request ordering is not supported.");
            }

            using var timeout = request.Timeout.HasValue
                ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
                : null;
            if (timeout != null)
            {
                timeout.CancelAfter(request.Timeout.Value);
            }

            var token = timeout?.Token ?? cancellationToken;
            var count = 0;
            await foreach (var feature in _source.GetFeaturesAsync(request.Extent.ToEnvelope(), null, token))
            {
                if (request.MaxFeatures is > 0 && count >= request.MaxFeatures.Value)
                {
                    yield break;
                }

                count++;
                yield return feature;
            }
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
