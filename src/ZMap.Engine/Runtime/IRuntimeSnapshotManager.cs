using System.Threading;

namespace ZMap.Engine.Runtime;

/// <summary>
/// 管理已发布运行时快照的版本、租约和资源生命周期。
/// </summary>
/// <remarks>
/// 管理器只接收已经完成构建和校验的 <see cref="RuntimeSnapshot"/>，不感知 JSON、SLD 或其他配置来源格式。
/// </remarks>
public interface IRuntimeSnapshotManager
{
    /// <summary>获取当前快照租约。</summary>
    /// <returns>当前快照租约。</returns>
    RuntimeSnapshotLease Acquire();

    /// <summary>判断当前是否已有可用运行时快照。</summary>
    bool IsReady { get; }

    /// <summary>当前已发布快照版本；尚未发布时为 null。</summary>
    long? CurrentVersion { get; }

    /// <summary>预留下一个快照版本。</summary>
    /// <returns>单调递增的快照版本。</returns>
    /// <exception cref="System.ObjectDisposedException">管理器已经释放。</exception>
    long NextVersion();

    /// <summary>发布已经完成构建及校验的候选快照。</summary>
    /// <param name="snapshot">候选快照；调用后资源所有权转移给管理器。</param>
    /// <remarks>同一快照实例已由管理器持有时直接返回 false，且不会因取消信号或管理器关闭而释放该快照。</remarks>
    /// <param name="cancellationToken">发布前检查的取消信号。</param>
    /// <returns>成功发布时为 true；已存在相同或更新版本时为 false。</returns>
    /// <exception cref="System.ArgumentNullException"><paramref name="snapshot"/> 为 null。</exception>
    /// <exception cref="System.ObjectDisposedException">管理器已经释放。</exception>
    /// <exception cref="System.OperationCanceledException">发布前收到取消信号。</exception>
    bool Publish(RuntimeSnapshot snapshot, CancellationToken cancellationToken = default);
}
