using System.Threading;

namespace ZMap.Source;

public interface IRasterSource : ISource
{
    /// <summary>
    /// 数据源读出的数据，需要转码成图片
    /// </summary>
    /// <param name="extent"></param>
    /// <returns></returns>
    Task<ImageData> GetImageAsync(Envelope extent);

    /// <summary>读取指定范围的影像，并在读取期间观察请求取消。</summary>
    /// <param name="extent">读取范围。</param>
    /// <param name="cancellationToken">请求取消信号。</param>
    /// <returns>影像数据；范围不存在时返回 null。</returns>
    /// <remarks>默认实现转发到无取消参数的重载，已有外部数据源实现保持兼容；实现应重写以支持取消。</remarks>
    Task<ImageData> GetImageAsync(Envelope extent, CancellationToken cancellationToken) =>
        GetImageAsync(extent);
}
