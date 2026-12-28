using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using ZMap.Infrastructure;
using ZMap.Model;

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
    private readonly PostgreSource.SharedPools _pools = new();
    private readonly Lock _sync = new();
    private int _disposed;

    /// <summary>
    /// Provider 标识。
    /// </summary>
    public string ProviderId => "postgis";

    /// <summary>兼容配置中的 PostgreSQL 别名。</summary>
    public IReadOnlyCollection<string> Aliases => ["postgresql"];

    /// <summary>
    /// 数据读取形态。
    /// </summary>
    public SourceDataKind DataKind => SourceDataKind.Vector;

    /// <summary>配置存储类型。</summary>
    public SourceStorageKind StorageKind => SourceStorageKind.Database;

    /// <summary>PostGIS Reader 支持编译受控 JSON 请求过滤。</summary>
    public bool SupportsRequestFilter => true;

    /// <summary>验证 PostGIS 请求过滤语法，不连接数据库。</summary>
    /// <param name="filter">非空 JSON 过滤。</param>
    /// <exception cref="ArgumentException">过滤不是合法 JSON、结构或复杂度不受支持。</exception>
    public void ValidateRequestFilter(string filter) => PostgreSource.ValidateFilterExpression(filter);

    /// <summary>按发现字段可读性和图层白名单验证请求过滤。</summary>
    /// <param name="filter">非空过滤表达式。</param>
    /// <param name="info">候选阶段发现的字段元数据。</param>
    /// <param name="allowedFields">图层字段白名单；为空表示不额外缩小字段集合。</param>
    public void ValidateRequestFilter(string filter, SourceInfo info, IReadOnlySet<string> allowedFields = null)
    {
        ArgumentNullException.ThrowIfNull(info);
        var fields = info.Fields.Where(field => field.Readable &&
                (allowedFields == null || allowedFields.Count == 0 || allowedFields.Contains(field.Name)))
            .Select(field => field.Name)
            .ToHashSet(StringComparer.Ordinal);
        PostgreSource.ValidateFilterExpression(filter, fields);
    }

    /// <summary>PostGIS 支持受限且参数化的旧固定过滤。</summary>
    public bool SupportsFixedFilter => true;

    /// <summary>PostGIS 数据集支持在发现和读取时约束 ID 与属性列。</summary>
    public bool SupportsSourceProperties => true;

    /// <summary>检查旧固定过滤的语法与已发现字段的读取权限，不连接数据库。</summary>
    /// <param name="filter">非空固定过滤表达式。</param>
    /// <param name="info">已发现的数据源字段和权限。</param>
    /// <exception cref="ArgumentNullException">元数据为 null。</exception>
    /// <exception cref="ArgumentException">过滤语法不受支持或字段不可读。</exception>
    public void ValidateFixedFilter(string filter, SourceInfo info)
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
        if (Volatile.Read(ref _disposed) != 0)
        {
            throw new ObjectDisposedException(nameof(PostgreSourceProvider));
        }

        var source = CreateSource(definition, context, null, _pools);
        try
        {
            var metadata = (await ResolveMetadataAsync([source], cancellationToken))[0];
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
        if (Volatile.Read(ref _disposed) != 0)
        {
            throw new ObjectDisposedException(nameof(PostgreSourceProvider));
        }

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
                sources.Add(CreateSource(request.Definition, request.Context, null, _pools));
            }
            var metadata = await ResolveMetadataAsync(sources, cancellationToken);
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

        try
        {
            lock (_sync)
            {
                foreach (var prototype in _prototypes.Values)
                {
                    prototype.Dispose();
                }

                _prototypes.Clear();
            }
        }
        finally
        {
            _pools.Release();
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

    private static async Task<PostgreSourceMetadata[]> ResolveMetadataAsync(
        IReadOnlyList<PostgreSource> sources, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sources);
        if (sources.Count == 0)
            throw new ArgumentException("PostgreSQL discovery batch cannot be empty.", nameof(sources));

        var first = sources[0];
        for (var index = 0; index < sources.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var source = sources[index];
            if (source == null || source.ConnectionString != first.ConnectionString ||
                source.ProfileId != first.ProfileId)
                throw new ArgumentException("PostgreSQL discovery batch must use one connection profile.",
                    nameof(sources));
            try
            {
                source.ValidateDefinition(true);
            }
            catch (ArgumentException exception)
            {
                throw new DatasetValidationException(index, exception.ParamName ?? "source",
                    "Dataset definition is invalid.");
            }
        }

        var result = new PostgreSourceMetadata[sources.Count];
        var missingByKey = new Dictionary<PostgreDiscoveryCache.Key, (PostgreSource Source, List<int> Indexes)>();
        for (var index = 0; index < sources.Count; index++)
        {
            var source = sources[index];
            var key = PostgreDiscoveryCache.CreateKey(source);
            if (PostgreDiscoveryCache.TryGet(key, out var cached))
            {
                ValidateDiscoveredMetadata(source, cached, index);
                result[index] = cached;
                continue;
            }

            if (missingByKey.TryGetValue(key, out var existing))
            {
                existing.Indexes.Add(index);
            }
            else
            {
                missingByKey.Add(key, (source, [index]));
            }
        }

        if (missingByKey.Count == 0)
        {
            return result;
        }

        var keys = missingByKey.Keys.ToList();
        var missingSources = keys.Select(key => missingByKey[key].Source).ToList();
        ImmutableArray<PostgreSourceMetadata> discovered;
        try
        {
            discovered = await PostgreSource.DiscoverBatchMetadataAsync(missingSources, cancellationToken);
        }
        catch (DatasetValidationException exception)
        {
            var originalIndex = exception.DatasetIndex >= 0 && exception.DatasetIndex < keys.Count
                ? missingByKey[keys[exception.DatasetIndex]].Indexes[0]
                : 0;
            throw new DatasetValidationException(originalIndex, exception.ParamName, exception.Message);
        }

        for (var index = 0; index < keys.Count; index++)
        {
            var metadata = discovered[index];
            var entry = missingByKey[keys[index]];
            PostgreDiscoveryCache.Set(keys[index], metadata);
            foreach (var originalIndex in entry.Indexes)
            {
                ValidateDiscoveredMetadata(sources[originalIndex], metadata, originalIndex);
                result[originalIndex] = metadata;
            }
        }

        return result;
    }

    private static void ValidateDiscoveredMetadata(PostgreSource source, PostgreSourceMetadata metadata, int index)
    {
        var fields = new Dictionary<string, (string Type, bool Readable)>(
            metadata.Fields.Length, StringComparer.Ordinal);
        foreach (var field in metadata.Fields)
            fields[field.Name] = (field.Type, field.Readable);
        source.ValidateDatasetFields(fields, index, validateFixedFilter: true);
    }

    /// <summary>按数据库定义创建请求隔离的数据源原型，保留列限制。</summary>
    /// <param name="definition">数据库数据源定义。</param>
    /// <param name="context">已解析的连接上下文。</param>
    /// <param name="info">已发现元数据；发现阶段可为空。</param>
    /// <param name="pools">同一 Provider 共享的连接池作用域；为 null 时创建独立池。</param>
    /// <returns>调用方负责释放的 PostGIS 数据源。</returns>
    /// <exception cref="ArgumentException">定义或连接上下文无效。</exception>
    internal static PostgreSource CreateSource(SourceDefinition definition, SourceOpenContext context, SourceInfo info,
        PostgreSource.SharedPools pools = null)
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
        var source = pools == null
            ? new PostgreSource(context.Connection.ConnectionString)
            : new PostgreSource(context.Connection.ConnectionString, pools);
        source.ProfileId = context.Connection.Identity;
        source.Name = database.Name;
        source.Table = table;
        source.Geometry = database.GeometryColumn ?? "geom";
        source.Id = database.IdColumn;
        source.Properties = database.Properties.IsDefaultOrEmpty
            ? null
            : database.Properties.ToHashSet(StringComparer.Ordinal);
        source.Srid = info?.Srid ?? database.SourceSrid ?? 0;
        source.OverlapOperator = string.IsNullOrWhiteSpace(database.OverlapOperator)
            ? "&&"
            : database.OverlapOperator;
        return source;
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
            if (!string.IsNullOrWhiteSpace(request.FixedFilter))
            {
                _source.Where = request.FixedFilter;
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
            var readableFields = Info.Fields.Where(field => field.Readable)
                .Select(field => field.Name)
                .ToHashSet(StringComparer.Ordinal);
            if (!request.AllowedFilterFields.IsDefaultOrEmpty)
            {
                readableFields.IntersectWith(request.AllowedFilterFields);
            }

            await foreach (var feature in _source.GetFeaturesAsync(request.Extent.ToEnvelope(), request.Filter,
                               token, readableFields, request.MaxFeatures))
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
