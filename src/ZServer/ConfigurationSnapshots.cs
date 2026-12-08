using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json.Linq;
using ZMap;
using ZMap.Infrastructure;
using ZMap.Source;
using ZMap.Store;
using ZServer.Store;

namespace ZServer;

/// <summary>构建独立拥有资源的配置图，原子发布并按租约计数释放旧版本。</summary>
public sealed class ConfigurationSnapshots : IDisposable
{
    private readonly object _gate = new();
    private readonly SemaphoreSlim _refresh = new(1, 1);
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly Func<IGridSetStore> _gridFactory;
    private readonly Func<ISldStore> _sldFactory;
    private readonly Func<SpatialDatabaseSource, CancellationToken, Task> _databaseValidator;
    private static readonly ILogger Logger = Log.CreateLogger<ConfigurationSnapshots>();
    private Snapshot _current;
    private bool _disposed;

    /// <summary>创建快照管理器，配置图由管理器独立创建和释放。</summary>
    /// <param name="httpClientFactory">远端数据源使用的 HTTP 客户端工厂。</param>
    /// <exception cref="ArgumentNullException">HTTP 客户端工厂为空。</exception>
    public ConfigurationSnapshots(IHttpClientFactory httpClientFactory)
    {
        _httpClientFactory = httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory));
        _gridFactory = () => new GridSetStore();
        _sldFactory = () => new SldStore();
    }

    internal ConfigurationSnapshots(IServiceProvider fallback, Func<IGridSetStore> gridFactory, Func<ISldStore> sldFactory,
        Func<SpatialDatabaseSource, CancellationToken, Task> databaseValidator = null)
    {
        _httpClientFactory = fallback.GetService(typeof(IHttpClientFactory)) as IHttpClientFactory;
        _gridFactory = gridFactory;
        _sldFactory = sldFactory;
        _databaseValidator = databaseValidator;
    }

    /// <summary>借用已发布版本，租约覆盖完整请求及输出读取。</summary>
    /// <returns>当前版本的租约。</returns>
    /// <exception cref="InvalidOperationException">没有成功发布的版本。</exception>
    public SnapshotLease Acquire()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_current == null) throw new InvalidOperationException("Configuration is not ready.");
            _current.References++;
            return new SnapshotLease(this, _current);
        }
    }

    /// <summary>构建并验证候选图，成功时原子发布。</summary>
    /// <param name="configurations">完整配置文档。</param>
    /// <param name="cancellationToken">取消候选构建。</param>
    /// <returns>发布任务。</returns>
    /// <exception cref="ArgumentNullException">配置集合为空。</exception>
    public async Task PublishAsync(List<JObject> configurations, CancellationToken cancellationToken = default)
        => await PublishAsync(configurations, null, cancellationToken);

    internal IReadOnlyDictionary<string, byte[]> CaptureSldFiles()
    {
        var store = _sldFactory();
        try
        {
            return store is SldStore sld ? sld.CaptureFiles() : null;
        }
        finally
        {
            (store as IDisposable)?.Dispose();
        }
    }

    internal async Task PublishAsync(List<JObject> configurations, IReadOnlyDictionary<string, byte[]> sldFiles,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configurations);
        await _refresh.WaitAsync(cancellationToken);
        try
        {
            var graph = new Graph();
            try
            {
                var grids = graph.Own(_gridFactory());
                var sources = graph.Own<ISourceStore>(new SourceStore());
                var styles = graph.Own<IStyleGroupStore>(new StyleGroupStore());
                var sld = graph.Own(_sldFactory());
                var resources = graph.Own<IResourceGroupStore>(new ResourceGroupStore());
                var layers = graph.Own<ILayerStore>(new LayerStore(styles, resources, sources, sld));
                var groups = graph.Own<ILayerGroupStore>(new LayerGroupStore(resources, layers));
                graph.Own<ILayerQueryService>(new LayerQueryService(groups, layers, styles));
                foreach (var store in new IRefresher[] { grids, sources, styles, sld, resources, layers, groups })
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (ReferenceEquals(store, layers))
                        await ((SourceStore)sources).PrepareAsync(
                            _httpClientFactory, cancellationToken);
                    if (ReferenceEquals(store, sld) && sld is SldStore sldStore && sldFiles != null)
                        await sldStore.RefreshCaptured(sldFiles);
                    else
                        await store.RefreshAsync(configurations);
                }
                var boundLayers = await layers.GetAllAsync();
                try
                {
                    var databaseGroups = boundLayers
                        .Where(layer => layer.Source is SpatialDatabaseSource)
                        .GroupBy(layer => (layer.Source.GetType(), ((SpatialDatabaseSource)layer.Source).ConnectionString));
                    foreach (var group in databaseGroups)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var items = group.ToArray();
                        var validatingIndex = 0;
                        try
                        {
                            if (_databaseValidator == null)
                            {
                                var databases = items.Select(layer => (SpatialDatabaseSource)layer.Source).ToArray();
                                await databases[0].LoadBatchAsync(databases, cancellationToken);
                            }
                            else
                            {
                                // 仅供测试注入的验证器；生产实现按连接批量访问数据库。
                                for (; validatingIndex < items.Length; validatingIndex++)
                                    await _databaseValidator((SpatialDatabaseSource)items[validatingIndex].Source, cancellationToken);
                            }
                        }
                        catch (DatasetValidationException exception) when (
                            exception.DatasetIndex >= 0 && exception.DatasetIndex < items.Length)
                        {
                            throw new ArgumentException(
                                $"layers.{items[exception.DatasetIndex].Name}.source.{exception.ParamName}: {exception.Message}",
                                exception.ParamName);
                        }
                        catch (ArgumentException exception) when (exception.ParamName is
                                   "Table" or "Geometry" or "Id" or "Properties")
                        {
                            throw new ArgumentException(
                                $"layers.{items[validatingIndex].Name}.source.{exception.ParamName}: {exception.Message}",
                                exception.ParamName);
                        }
                        catch (Exception exception) when (exception is not OperationCanceledException)
                        {
                            throw new InvalidOperationException(
                                $"layers.{items[validatingIndex].Name}.source: database dataset validation failed ({exception.GetType().Name}).");
                        }
                    }
                }
                finally
                {
                    foreach (var layer in boundLayers)
                        ResourceDisposal.DisposeSafely(layer.Source);
                }
                cancellationToken.ThrowIfCancellationRequested();
                var next = new Snapshot(graph);
                Snapshot old;
                lock (_gate)
                {
                    ObjectDisposedException.ThrowIf(_disposed, this);
                    cancellationToken.ThrowIfCancellationRequested();
                    old = _current;
                    _current = next;
                    graph = null;
                }
                if (old != null) Release(old);
            }
            finally
            {
                graph?.Dispose();
            }
        }
        finally
        {
            _refresh.Release();
        }
    }

    private void Release(Snapshot snapshot)
    {
        bool dispose;
        lock (_gate) dispose = --snapshot.References == 0;
        if (dispose)
        {
            try { snapshot.Graph.Dispose(); }
            finally { SnapshotTileCache.Shared.Release(snapshot.Version); }
        }
    }

    /// <summary>释放发布者引用；活动租约仍可使用旧图。</summary>
    public void Dispose()
    {
        Snapshot old;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            old = _current;
            _current = null;
        }
        if (old != null) Release(old);
    }

    internal sealed class Graph : IServiceProvider, IDisposable
    {
        private readonly Dictionary<Type, object> _services = new();
        private readonly List<IDisposable> _owned = new();
        internal T Own<T>(T item) where T : class
        {
            ArgumentNullException.ThrowIfNull(item);
            _services.Add(typeof(T), item);
            if (item is IDisposable disposable) _owned.Add(disposable);
            return item;
        }
        public object GetService(Type type) => _services.TryGetValue(type, out var value) ? value : null;
        public void Dispose()
        {
            for (var i = _owned.Count - 1; i >= 0; i--)
            {
                try { _owned[i].Dispose(); }
                catch (Exception) { Logger.LogWarning("释放配置图资源失败"); }
            }
            _owned.Clear();
        }
    }

    internal sealed class Snapshot(Graph graph)
    {
        public readonly Graph Graph = graph;
        public readonly string Version = SnapshotTileCache.Shared.NewVersion();
        public int References = 1;
    }

    /// <summary>持有固定版本直至请求完成。</summary>
    public sealed class SnapshotLease : IDisposable
    {
        private ConfigurationSnapshots _owner;
        private readonly Snapshot _snapshot;
        internal SnapshotLease(ConfigurationSnapshots owner, Snapshot snapshot) { _owner = owner; _snapshot = snapshot; }
        /// <summary>配置版本标识。</summary>
        public string Version => _snapshot.Version;
        private Graph ActiveGraph
        {
            get
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _owner) == null, this);
                return _snapshot.Graph;
            }
        }
        /// <summary>当前版本的图层查询。</summary>
        public ILayerQueryService LayerQuery => (ILayerQueryService)ActiveGraph.GetService(typeof(ILayerQueryService));
        /// <summary>当前版本的网格配置。</summary>
        public IGridSetStore GridSets => (IGridSetStore)ActiveGraph.GetService(typeof(IGridSetStore));
        internal IServiceProvider Services => ActiveGraph;
        /// <summary>释放请求引用。</summary>
        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Release(_snapshot);
    }
}
