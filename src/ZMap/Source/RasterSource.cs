using System.Threading;

namespace ZMap.Source;

public abstract class RasterSource : IRasterSource
{
    public string Key { get; set; }
    public string Name { get; set; }

    /// <summary>
    /// 
    /// </summary>
    // ReSharper disable once InconsistentNaming
    public int Srid { get; set; }

    /// <summary>
    /// 投影系统
    /// </summary>
    public CoordinateSystem CoordinateSystem { get; set; }

    /// <summary>
    /// 数据源读出的数据， 需要转码成图片
    /// </summary>
    /// <param name="extent"></param>
    /// <returns></returns>
    public abstract Task<ImageData> GetImageAsync(Envelope extent);

    /// <summary>读取指定范围的影像，并在读取期间观察请求取消。</summary>
    /// <param name="extent">读取范围。</param>
    /// <param name="cancellationToken">请求取消信号。</param>
    /// <returns>影像数据；范围不存在时返回 null。</returns>
    /// <remarks>默认转发到无取消参数的重载；具体驱动应重写以支持取消。</remarks>
    public virtual Task<ImageData> GetImageAsync(Envelope extent, CancellationToken cancellationToken) =>
        GetImageAsync(extent);

    public abstract Envelope Envelope { get; }
    public abstract Task LoadAsync();

    /// <summary>初始化数据源，并在加载前后观察请求取消。</summary>
    /// <param name="cancellationToken">请求取消信号。</param>
    /// <returns>初始化任务。</returns>
    /// <remarks>默认转发到无取消参数的重载；原生同步读取不可中断的驱动不应宣称支持加载期间取消。</remarks>
    /// <exception cref="OperationCanceledException">请求已取消。</exception>
    public virtual Task LoadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return LoadAsync();
    }

    public abstract ISource Clone();
    public abstract void Dispose();
}
