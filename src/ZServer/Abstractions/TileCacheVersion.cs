using System;
using System.Threading;

namespace ZServer.Caching;

/// <summary>与一个运行时快照绑定的缓存版本；最后一个快照租约释放后回收该版本缓存。</summary>
public sealed class TileCacheVersion : IDisposable
{
    private Action<TileCacheVersion> _release;

    /// <summary>创建缓存版本。</summary>
    /// <param name="instanceId">缓存实例标识。</param>
    /// <param name="snapshotId">快照级版本标识。</param>
    /// <param name="release">版本释放回调；可为空。</param>
    public TileCacheVersion(string instanceId, string snapshotId, Action<TileCacheVersion> release = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(snapshotId);
        InstanceId = instanceId;
        SnapshotId = snapshotId;
        _release = release;
    }

    /// <summary>缓存实例标识。</summary>
    public string InstanceId { get; }

    /// <summary>快照级版本标识。</summary>
    public string SnapshotId { get; }

    /// <summary>完整版本标识。</summary>
    public string Value => InstanceId + "-" + SnapshotId;

    /// <summary>释放版本；重复调用无效。</summary>
    public void Dispose()
    {
        var release = Interlocked.Exchange(ref _release, null);
        release?.Invoke(this);
    }
}
