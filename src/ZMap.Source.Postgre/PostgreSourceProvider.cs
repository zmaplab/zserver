using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using NetTopologySuite.Geometries;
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
public sealed class PostgreSourceProvider : ISourceProvider, IDisposable
{
    private readonly Dictionary<string, PostgreSource> _prototypes = new(StringComparer.Ordinal);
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
        PostgreSource prototype;
        lock (_sync)
        {
            if (_disposed != 0)
            {
                throw new ObjectDisposedException(nameof(PostgreSourceProvider));
            }

            if (!_prototypes.TryGetValue(definition.Id, out prototype))
            {
                throw new ArgumentException($"Source '{definition.Id}' was not discovered.", nameof(definition));
            }
        }

        var clone = (PostgreSource)prototype.Clone();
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

    private static PostgreSource CreateSource(SourceDefinition definition, SourceOpenContext context, SourceInfo info)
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
