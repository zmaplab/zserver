using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using NetTopologySuite.Geometries;
using ZMap.Infrastructure;
using ZMap.Model;
using ZMap.Source;

namespace ZMap.Source.Postgre;

/// <summary>
/// PostGIS 数据源 Provider：包装现有 <see cref="PostgreSource"/>，共享每档案连接池。
/// </summary>
/// <remarks>
/// Provider 在候选阶段保存已发现定义的引擎原型；每次请求克隆原型，
/// 克隆共享同一物理连接池，请求读取不修改原型状态。
/// </remarks>
public sealed class PostgreSourceProvider : ISourceProvider, IBatchSourceProvider, IDisposable
{
    private Dictionary<string, PostgreSource> _prototypes = new(StringComparer.Ordinal);
    private readonly object _sync = new();
    private int _disposed;

    /// <summary>
    /// Provider 标识。
    /// </summary>
    public string ProviderId => "postgis";

    /// <summary>
    /// 数据读取形态。
    /// </summary>
    public SourceDataKind DataKind => SourceDataKind.Vector;

    /// <summary>PostGIS Reader 支持编译受控 JSON 请求过滤。</summary>
    public bool SupportsRequestFilter => true;

    /// <summary>验证 PostGIS 请求过滤语法，不连接数据库。</summary>
    /// <param name="filter">非空 JSON 过滤。</param>
    /// <exception cref="ArgumentException">过滤结构或复杂度不受支持。</exception>
    /// <exception cref="Newtonsoft.Json.JsonException">过滤不是合法 JSON。</exception>
    public void ValidateRequestFilter(string filter) => PostgreSource.ValidateFilterExpression(filter);

    /// <summary>PostGIS 支持受限且参数化的旧固定过滤。</summary>
    public bool SupportsLegacyFixedFilter => true;

    /// <summary>PostGIS 数据集支持在发现和读取时约束 ID 与属性列。</summary>
    public bool SupportsSourceProperties => true;

    /// <summary>检查旧固定过滤的语法与已发现字段的读取权限，不连接数据库。</summary>
    /// <param name="filter">非空固定过滤表达式。</param>
    /// <param name="info">已发现的数据源字段和权限。</param>
    /// <exception cref="ArgumentNullException">元数据为 null。</exception>
    /// <exception cref="ArgumentException">过滤语法不受支持或字段不可读。</exception>
    public void ValidateLegacyFixedFilter(string filter, SourceInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        using var source = new PostgreSource("validation") { Table = "validation", Geometry = "geom", Where = filter };
        source.ValidateDefinition(true);
        var fields = info.Fields.ToDictionary(field => field.Name,
            field => (field.Type, field.Readable), StringComparer.Ordinal);
        source.ValidateFixedFilterFields(fields, 0);
    }

    /// <summary>
    /// 发现 PostGIS 数据集的 SRID、估算范围、几何类型与字段。
    /// </summary>
    /// <param name="definition">数据库数据源定义；必须是 <see cref="DatabaseSourceDefinition"/>。</param>
    /// <param name="context">包含已解析连接档案的打开上下文。</param>
    /// <param name="cancellationToken">候选构建取消信号。</param>
    /// <returns>不含连接凭据的元数据。</returns>
    /// <exception cref="ArgumentException">定义类型、连接或数据集不合法。</exception>
    /// <exception cref="OperationCanceledException">发现被取消。</exception>
    public async Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
        CancellationToken cancellationToken)
    {
        var source = CreateSource(definition, context, null);
        try
        {
            var metadata = await source.DiscoverMetadataAsync(cancellationToken);
            AddPrototype(definition.Id, source);
            return new SourceInfo
            {
                Srid = metadata.Srid,
                Extent = metadata.Extent?.ToModelExtent(),
                GeometryType = metadata.GeometryType,
                Fields = metadata.Fields,
                Format = "postgis"
            };
        }
        catch
        {
            source.Dispose();
            throw;
        }
    }

    /// <summary>按连接批量发现 PostGIS 数据源，字段目录只查询一次。</summary>
    /// <param name="requests">同一连接档案的 PostGIS 数据源请求。</param>
    /// <param name="cancellationToken">候选构建取消信号。</param>
    /// <returns>按数据源标识索引的发现结果。</returns>
    public async Task<IReadOnlyDictionary<string, SourceInfo>> DiscoverBatchAsync(
        IReadOnlyList<SourceDiscoveryRequest> requests, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(requests);
        if (requests.Count == 0)
            throw new ArgumentException("PostGIS discovery batch cannot be empty.", nameof(requests));
        var sources = new List<PostgreSource>(requests.Count);
        try
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var request in requests)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (request?.Definition == null || string.IsNullOrWhiteSpace(request.SourceId) ||
                    !string.Equals(request.SourceId, request.Definition.Id, StringComparison.Ordinal) ||
                    !ids.Add(request.SourceId))
                    throw new ArgumentException("Batch source identifiers must be unique and match their definitions.",
                        nameof(requests));
                sources.Add(CreateSource(request.Definition, request.Context, null));
            }
            var metadata = await PostgreSource.DiscoverBatchMetadataAsync(sources, cancellationToken);
            var result = new Dictionary<string, SourceInfo>(StringComparer.Ordinal);
            for (var index = 0; index < requests.Count; index++)
            {
                var item = metadata[index];
                result.Add(requests[index].SourceId, new SourceInfo
                {
                    Srid = item.Srid,
                    Extent = item.Extent?.ToModelExtent(),
                    GeometryType = item.GeometryType,
                    Fields = item.Fields,
                    Format = "postgis"
                });
            }
            PublishPrototypes(requests.Select((request, index) =>
                new KeyValuePair<string, PostgreSource>(request.SourceId, sources[index])), cancellationToken);
            return result;
        }
        catch
        {
            foreach (var source in sources)
                ResourceDisposal.DisposeSafely(source);
            throw;
        }
    }

    /// <summary>将完整批次原子替换到当前 Provider，并在发布后释放被替换的旧原型。</summary>
    /// <param name="sources">唯一源标识及其候选原型。</param>
    /// <param name="cancellationToken">发布前检查的取消信号。</param>
    /// <exception cref="ArgumentNullException">候选集合为 null。</exception>
    /// <exception cref="ArgumentException">候选标识重复或原型为空。</exception>
    /// <exception cref="OperationCanceledException">发布前已取消。</exception>
    /// <exception cref="ObjectDisposedException">Provider 已释放。</exception>
    internal void PublishPrototypes(IEnumerable<KeyValuePair<string, PostgreSource>> sources,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sources);
        var additions = sources.ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal);
        if (additions.Any(item => string.IsNullOrWhiteSpace(item.Key) || item.Value == null))
            throw new ArgumentException("Prototype identifiers and values are required.", nameof(sources));
        var replaced = new List<PostgreSource>();
        lock (_sync)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(_disposed != 0, this);
            // 先构造完整字典，保证失败或取消不会暴露部分批次。
            var next = new Dictionary<string, PostgreSource>(_prototypes, StringComparer.Ordinal);
            foreach (var item in additions)
            {
                if (next.TryGetValue(item.Key, out var previous) && !ReferenceEquals(previous, item.Value))
                    replaced.Add(previous);
                next[item.Key] = item.Value;
            }
            _prototypes = next;
        }
        foreach (var source in replaced)
            ResourceDisposal.DisposeSafely(source);
    }

    /// <summary>
    /// 为单次请求打开独立 Reader；Reader 克隆原型并共享连接池。
    /// </summary>
    /// <param name="definition">数据库数据源定义。</param>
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
        PostgreSource clone;
        lock (_sync)
        {
            if (_disposed != 0)
            {
                throw new ObjectDisposedException(nameof(PostgreSourceProvider));
            }

            if (!_prototypes.TryGetValue(definition.Id, out var prototype))
            {
                throw new ArgumentException($"Source '{definition.Id}' was not discovered.", nameof(definition));
            }
            // 克隆必须在锁内完成，避免原型被并发替换或释放。
            clone = prototype.Clone();
        }

        clone.Srid = info.Srid ?? clone.Srid;
        return Task.FromResult<ISourceReader>(
            new PostgreVectorReader(clone, info, definition.Name));
    }

    /// <summary>
    /// 释放候选阶段保存的全部引擎原型与连接池。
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

    private void AddPrototype(string id, PostgreSource source)
    {
        lock (_sync)
        {
            if (_disposed != 0)
            {
                throw new ObjectDisposedException(nameof(PostgreSourceProvider));
            }

            // 重复构建同一数据源时替换旧原型，旧原型连接池由引用计数安全释放。
            if (_prototypes.Remove(id, out var previous))
            {
                previous.Dispose();
            }

            _prototypes[id] = source;
        }
    }

    /// <summary>按数据库定义创建请求隔离的数据源原型，保留列限制。</summary>
    /// <param name="definition">数据库数据源定义。</param>
    /// <param name="context">已解析的连接上下文。</param>
    /// <param name="info">已发现元数据；发现阶段可为空。</param>
    /// <returns>调用方负责释放的 PostGIS 数据源。</returns>
    /// <exception cref="ArgumentException">定义或连接上下文无效。</exception>
    internal static PostgreSource CreateSource(SourceDefinition definition, SourceOpenContext context, SourceInfo info)
    {
        if (definition is not DatabaseSourceDefinition database)
        {
            throw new ArgumentException("PostGIS provider requires a database source definition.",
                nameof(definition));
        }

        if (context?.Connection == null)
        {
            throw new ArgumentException("PostGIS provider requires a resolved connection profile.", nameof(context));
        }

        var table = string.IsNullOrWhiteSpace(database.Schema) ||
                    database.TableOrView.Contains('.', StringComparison.Ordinal)
            ? database.TableOrView
            : database.Schema + "." + database.TableOrView;
        return new PostgreSource(context.Connection.ConnectionString)
        {
            ProfileId = context.Connection.Identity,
            Name = database.Name,
            Table = table,
            Geometry = database.GeometryColumn ?? "geom",
            Id = database.IdColumn,
            Properties = database.Properties.IsDefaultOrEmpty ? null : database.Properties.ToHashSet(StringComparer.Ordinal),
            Srid = info?.Srid ?? database.SourceSrid ?? 0
        };
    }

    private sealed class PostgreVectorReader : IVectorReader
    {
        private readonly PostgreSource _source;
        private readonly string _name;
        private int _disposed;

        internal PostgreVectorReader(PostgreSource source, SourceInfo info, string name)
        {
            _source = source;
            Info = info;
            _name = name;
        }

        public SourceInfo Info { get; }

        public async IAsyncEnumerable<Feature> QueryAsync(VectorReadRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            cancellationToken.ThrowIfCancellationRequested();
            if (!request.Fields.IsDefaultOrEmpty)
            {
                throw new NotSupportedException("PostGIS field projection is not supported in the first version.");
            }

            if (!string.IsNullOrWhiteSpace(request.OrderBy))
            {
                throw new NotSupportedException("PostGIS request ordering is not supported in the first version.");
            }
            if (!string.IsNullOrWhiteSpace(request.LegacyFixedFilter))
            {
                _source.Where = request.LegacyFixedFilter;
                _source.ValidateDefinition(true);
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
            await foreach (var feature in _source.GetFeaturesAsync(request.Extent.ToEnvelope(), request.Filter, token))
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

        public override string ToString()
        {
            return $"PostgreVectorReader {{ Source = {_name} }}";
        }
    }
}
