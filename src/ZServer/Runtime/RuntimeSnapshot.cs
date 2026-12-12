using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Threading;
using ZMap.Runtime;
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
        ImmutableDictionary<string, RuntimeLayerGroup> groups)
    {
        Version = version;
        Model = model ?? throw new ArgumentNullException(nameof(model));
        Layers = layers ?? throw new ArgumentNullException(nameof(layers));
        Groups = groups ?? throw new ArgumentNullException(nameof(groups));
    }

    /// <summary>快照版本。</summary>
    public long Version { get; }

    /// <summary>配置模型。</summary>
    public ConfigurationModel Model { get; }

    /// <summary>运行时图层。</summary>
    public ImmutableDictionary<string, RuntimeLayer> Layers { get; }

    /// <summary>运行时图层组。</summary>
    public ImmutableDictionary<string, RuntimeLayerGroup> Groups { get; }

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
            Model.Sources.Dispose();
            var cacheVersion = Interlocked.Exchange(ref _tileCacheVersion, null);
            if (cacheVersion != null)
            {
                SnapshotTileCache.Shared.Release(cacheVersion);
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
    private readonly Func<List<Newtonsoft.Json.Linq.JObject>, long, CancellationToken, Task<RuntimeSnapshot>> _builder;
    private readonly object _sync = new();
    private readonly Dictionary<RuntimeSnapshot, int> _references = new();
    private RuntimeSnapshot _current;
    private long _version;
    private int _disposed;

    /// <summary>创建快照管理器。</summary>
    /// <param name="builder">候选快照构建器。</param>
    public RuntimeSnapshots(Func<List<Newtonsoft.Json.Linq.JObject>, long, CancellationToken, Task<RuntimeSnapshot>> builder)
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
        ThrowIfDisposed();
        var version = Interlocked.Increment(ref _version);
        var candidate = await _builder(configurations, version, cancellationToken);
        candidate.AttachTileCacheVersion(SnapshotTileCache.Shared.NewVersion());
        RuntimeSnapshot previous;
        lock (_sync)
        {
            ThrowIfDisposed();
            previous = _current;
            _current = candidate;
            if (!_references.ContainsKey(candidate))
            {
                _references[candidate] = 0;
            }
        }

        ReleaseIfUnused(previous);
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
            snapshot.Dispose();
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
            snapshot.Dispose();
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
