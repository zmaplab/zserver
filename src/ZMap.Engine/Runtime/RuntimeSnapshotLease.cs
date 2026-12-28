using System;
using System.Threading;

namespace ZMap.Engine.Runtime;

/// <summary>运行时快照租约，保证请求期间版本和资源保持有效。</summary>
public sealed class RuntimeSnapshotLease : IDisposable
{
    private readonly Action<RuntimeSnapshot> _release;
    private RuntimeSnapshot _snapshot;

    /// <summary>创建快照租约。</summary>
    /// <param name="snapshot">租约持有的快照；不得为 null。</param>
    /// <param name="release">租约释放时通知快照管理器的回调；不得为 null。</param>
    /// <exception cref="ArgumentNullException">快照或释放回调为 null。</exception>
    public RuntimeSnapshotLease(RuntimeSnapshot snapshot, Action<RuntimeSnapshot> release)
    {
        _snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
        _release = release ?? throw new ArgumentNullException(nameof(release));
    }

    /// <summary>租约持有的快照。</summary>
    public RuntimeSnapshot Snapshot => _snapshot ?? throw new ObjectDisposedException(nameof(RuntimeSnapshotLease));

    /// <summary>释放租约。</summary>
    public void Dispose()
    {
        var snapshot = Interlocked.Exchange(ref _snapshot, null);
        if (snapshot != null)
        {
            _release(snapshot);
        }
    }
}
