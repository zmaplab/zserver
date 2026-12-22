using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ZMap.Infrastructure;
using ZMap.Runtime;
using ZMap.Store;
using ZServer.Store;
using ZServer.Model;

namespace ZServer.Runtime;

/// <summary>
/// 带版本号的不可变运行时对象图。
/// </summary>
public sealed class RuntimeSnapshot : IDisposable
{
    private int _disposed;

    private string _tileCacheVersion;

    /// <summary>创建运行时快照。</summary>
    public RuntimeSnapshot(
        long version,
        ConfigurationModel model,
        ImmutableDictionary<string, RuntimeLayer> layers,
        ImmutableDictionary<string, RuntimeLayerGroup> groups,
        IGridSetStore gridSets = null)
    {
        Version = version;
        Model = model ?? throw new ArgumentNullException(nameof(model));
        Layers = layers ?? throw new ArgumentNullException(nameof(layers));
        Groups = groups ?? throw new ArgumentNullException(nameof(groups));
        GridSets = gridSets ?? new GridSetStore();
    }

    /// <summary>快照版本。</summary>
    public long Version { get; }

    /// <summary>配置模型。</summary>
    public ConfigurationModel Model { get; }

    /// <summary>运行时图层。</summary>
    public ImmutableDictionary<string, RuntimeLayer> Layers { get; }

    /// <summary>运行时图层组。</summary>
    public ImmutableDictionary<string, RuntimeLayerGroup> Groups { get; }

    /// <summary>与快照配置同版本的瓦片网格集合。</summary>
    internal IGridSetStore GridSets { get; }

    /// <summary>当前快照关联的版本化瓦片缓存身份；未由管理器发布时为空。</summary>
    internal string TileCacheVersion => _tileCacheVersion;

    /// <summary>由 RuntimeSnapshots 关联版本化瓦片缓存目录。</summary>
    internal void AttachTileCacheVersion(string version)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            throw new ArgumentException("Tile cache version is required.", nameof(version));
        }

        if (Interlocked.CompareExchange(ref _tileCacheVersion, version, null) != null)
        {
            throw new InvalidOperationException("Tile cache version is already attached.");
        }
    }

    /// <summary>释放快照持有的数据源目录。</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            try
            {
                Model.Sources.Dispose();
            }
            finally
            {
                var cacheVersion = Interlocked.Exchange(ref _tileCacheVersion, null);
                if (cacheVersion != null)
                {
                    SnapshotTileCache.Shared.Release(cacheVersion);
                }
            }
        }
    }
}

/// <summary>运行时快照租约，保证请求期间版本和资源保持有效。</summary>
public sealed class RuntimeSnapshotLease : IDisposable
{
    private readonly RuntimeSnapshots _owner;
    private RuntimeSnapshot _snapshot;

    internal RuntimeSnapshotLease(RuntimeSnapshots owner, RuntimeSnapshot snapshot)
    {
        _owner = owner;
        _snapshot = snapshot;
    }

    /// <summary>租约持有的快照。</summary>
    public RuntimeSnapshot Snapshot => _snapshot ?? throw new ObjectDisposedException(nameof(RuntimeSnapshotLease));

    /// <summary>释放租约。</summary>
    public void Dispose()
    {
        var snapshot = Interlocked.Exchange(ref _snapshot, null);
        if (snapshot != null)
        {
            _owner.Release(snapshot);
        }
    }
}

/// <summary>原子发布运行时快照并管理旧版本租约。</summary>
public sealed class RuntimeSnapshots : IDisposable
{
    private readonly Func<List<Newtonsoft.Json.Linq.JObject>, long, IReadOnlyDictionary<string, byte[]>,
        CancellationToken, Task<RuntimeSnapshot>> _builder;
    private readonly object _sync = new();
    private readonly Dictionary<RuntimeSnapshot, int> _references = new();
    private RuntimeSnapshot _current;
    private long _version;
    private int _disposed;

    internal long? CurrentVersion
    {
        get
        {
            lock (_sync) return _current?.Version;
        }
    }

    /// <summary>创建快照管理器。</summary>
    /// <param name="builder">候选快照构建器。</param>
    public RuntimeSnapshots(Func<List<Newtonsoft.Json.Linq.JObject>, long, CancellationToken, Task<RuntimeSnapshot>> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        _builder = (configurations, version, _, cancellationToken) => builder(configurations, version, cancellationToken);
    }

    /// <summary>创建使用同一批已捕获 SLD 文件构建候选的快照管理器。</summary>
    /// <param name="builder">接收配置、版本、SLD 字节和取消信号的候选构建器。</param>
    /// <exception cref="ArgumentNullException">构建器为空。</exception>
    public RuntimeSnapshots(Func<List<Newtonsoft.Json.Linq.JObject>, long, IReadOnlyDictionary<string, byte[]>,
        CancellationToken, Task<RuntimeSnapshot>> builder)
    {
        _builder = builder ?? throw new ArgumentNullException(nameof(builder));
    }

    /// <summary>获取当前快照租约。</summary>
    /// <returns>当前快照租约。</returns>
    public RuntimeSnapshotLease Acquire()
    {
        lock (_sync)
        {
            ThrowIfDisposed();
            if (_current == null)
            {
                throw new InvalidOperationException("Configuration is not ready.");
            }

            _references[_current] = _references.TryGetValue(_current, out var count) ? count + 1 : 1;
            return new RuntimeSnapshotLease(this, _current);
        }
    }

    /// <summary>判断当前是否已有可用运行时快照。</summary>
    public bool IsReady
    {
        get
        {
            lock (_sync)
            {
                return _current != null && Volatile.Read(ref _disposed) == 0;
            }
        }
    }

    /// <summary>构建并原子发布候选快照。</summary>
    /// <param name="configurations">配置文档。</param>
    /// <param name="cancellationToken">发布取消信号。</param>
    public async Task PublishAsync(List<Newtonsoft.Json.Linq.JObject> configurations,
        CancellationToken cancellationToken = default)
    {
        using var candidate = await PrepareAsync(configurations, cancellationToken);
        candidate.Commit(cancellationToken);
    }

    // 在不改变当前快照的情况下构建候选，供刷新流程提交。
    internal async Task<Candidate> PrepareAsync(List<Newtonsoft.Json.Linq.JObject> configurations,
        CancellationToken cancellationToken, IReadOnlyDictionary<string, byte[]> sldFiles = null)
    {
        ThrowIfDisposed();
        var version = Interlocked.Increment(ref _version);
        var candidate = await _builder(configurations, version, sldFiles, cancellationToken)
            ?? throw new InvalidOperationException("Snapshot builder returned no candidate.");
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            candidate.AttachTileCacheVersion(SnapshotTileCache.Shared.NewVersion());
            lock (_sync) ThrowIfDisposed();
            return new Candidate(this, candidate, version);
        }
        catch
        {
            ResourceDisposal.DisposeSafely(candidate);
            throw;
        }
    }

    /// <summary>持有尚未发布的运行时候选；提交或释放后不能再次使用。</summary>
    internal sealed class Candidate : IDisposable
    {
        private readonly RuntimeSnapshots _owner;
        private readonly long _version;
        private RuntimeSnapshot _snapshot;

        internal Candidate(RuntimeSnapshots owner, RuntimeSnapshot snapshot, long version)
        {
            _owner = owner;
            _snapshot = snapshot;
            _version = version;
        }

        internal long Version => _snapshot.Version;

        internal bool ValidateLocked()
        {
            _owner.ThrowIfDisposed();
            ObjectDisposedException.ThrowIf(_snapshot == null, this);
            return _owner._current == null || _owner._current.Version < _version;
        }

        internal RuntimeSnapshot ApplyLocked()
        {
            var previous = _owner._current;
            _owner._references.Add(_snapshot, 0);
            _owner._current = _snapshot;
            _snapshot = null;
            return previous;
        }

        internal void CompleteCommit(RuntimeSnapshot previous) => _owner.ReleaseIfUnused(previous);

        /// <summary>发布候选；较旧的候选会被丢弃。</summary>
        /// <param name="cancellationToken">提交前检查的取消信号。</param>
        /// <returns>成功发布时为 true，已存在更新版本时为 false。</returns>
        /// <exception cref="ObjectDisposedException">管理器或候选已释放。</exception>
        /// <exception cref="OperationCanceledException">提交前收到取消信号。</exception>
        internal bool Commit(CancellationToken cancellationToken)
        {
            RuntimeSnapshot previous;
            lock (_owner._sync)
            {
                var canCommit = ValidateLocked();
                cancellationToken.ThrowIfCancellationRequested();
                if (!canCommit)
                    return false;
                previous = ApplyLocked();
            }
            CompleteCommit(previous);
            return true;
        }

        /// <summary>释放未提交的候选；已提交时无操作。</summary>
        public void Dispose()
        {
            RuntimeSnapshot snapshot;
            lock (_owner._sync)
            {
                snapshot = _snapshot;
                _snapshot = null;
            }
            ResourceDisposal.DisposeSafely(snapshot);
        }
    }

    internal void Release(RuntimeSnapshot snapshot)
    {
        lock (_sync)
        {
            if (!_references.TryGetValue(snapshot, out var count))
            {
                return;
            }

            _references[snapshot] = count - 1;
        }

        ReleaseIfUnused(snapshot);
    }

    /// <summary>释放管理器及当前/旧快照资源。</summary>
    public void Dispose()
    {
        List<RuntimeSnapshot> snapshots;
        lock (_sync)
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            snapshots = _references.Where(x => x.Value <= 0).Select(x => x.Key).ToList();
            foreach (var snapshot in snapshots)
            {
                _references.Remove(snapshot);
            }
            _current = null;
        }

        foreach (var snapshot in snapshots)
        {
            ResourceDisposal.DisposeSafely(snapshot);
        }
    }

    private void ReleaseIfUnused(RuntimeSnapshot snapshot)
    {
        if (snapshot == null)
        {
            return;
        }

        var dispose = false;
        lock (_sync)
        {
            if (!ReferenceEquals(snapshot, _current) &&
                _references.TryGetValue(snapshot, out var count) && count <= 0)
            {
                _references.Remove(snapshot);
                dispose = true;
            }
        }

        if (dispose)
        {
            ResourceDisposal.DisposeSafely(snapshot);
        }
    }

    private void ThrowIfDisposed()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            throw new ObjectDisposedException(nameof(RuntimeSnapshots));
        }
    }
}
