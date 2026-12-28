using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ZMap.Infrastructure;

namespace ZMap.Engine.Runtime;

/// <summary>原子发布运行时快照并管理旧版本租约。</summary>
public sealed class RuntimeSnapshots : IRuntimeSnapshotManager, IDisposable
{
    private readonly object _sync = new();
    private readonly Dictionary<RuntimeSnapshot, int> _references = new();
    private RuntimeSnapshot _current;
    private long _version;
    private int _disposed;

    /// <inheritdoc />
    public long? CurrentVersion
    {
        get
        {
            lock (_sync)
            {
                return _current?.Version;
            }
        }
    }

    /// <inheritdoc />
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
            return new RuntimeSnapshotLease(_current, Release);
        }
    }

    /// <inheritdoc />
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

    /// <inheritdoc />
    public long NextVersion()
    {
        lock (_sync)
        {
            ThrowIfDisposed();
            return ++_version;
        }
    }

    /// <inheritdoc />
    public bool Publish(RuntimeSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        RuntimeSnapshot previous = null;
        var transferOwnership = true;
        try
        {
            lock (_sync)
            {
                // 先确认快照是否已经由管理器持有：重复发布时无论取消还是管理器已关闭，
                // 都不能释放仍在使用的已发布快照或活动租约。
                if (_references.ContainsKey(snapshot))
                {
                    transferOwnership = false;
                    return false;
                }

                ThrowIfDisposed();
                cancellationToken.ThrowIfCancellationRequested();

                if (_current != null && _current.Version >= snapshot.Version)
                {
                    return false;
                }

                previous = _current;
                _references.Add(snapshot, 0);
                _current = snapshot;
                _version = Math.Max(_version, snapshot.Version);
                transferOwnership = false;
                return true;
            }
        }
        finally
        {
            if (transferOwnership)
            {
                ResourceDisposal.DisposeSafely(snapshot);
            }
            else if (previous != null)
            {
                ReleaseIfUnused(previous);
            }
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
