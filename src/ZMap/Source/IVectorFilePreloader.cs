using System.Threading;

namespace ZMap.Source;

/// <summary>
/// 预加载矢量文件的最小引擎端口，供宿主热身逻辑调用。
/// </summary>
public interface IVectorFilePreloader
{
    /// <summary>
    /// 读取并遍历一个矢量文件，在成功、失败或取消时释放临时资源。
    /// </summary>
    /// <param name="path">待预加载的矢量文件路径。</param>
    /// <param name="cancellationToken">预加载取消信号。</param>
    /// <param name="afterLoad">内部测试观察资源生命周期时使用的可选回调。</param>
    /// <returns>预加载任务。</returns>
    Task PreloadAsync(string path, CancellationToken cancellationToken, Action<IVectorReader> afterLoad = null);
}
