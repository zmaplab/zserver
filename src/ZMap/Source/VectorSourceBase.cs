using System.Threading;

namespace ZMap.Source;

public abstract class VectorSourceBase : IVectorSource
{
    public string Key { get; set; }

    /// <summary>
    /// 数据源名称
    /// </summary>
    public string Name { get; set; }

    /// <summary>
    /// 空间标识符
    /// </summary>
    public int Srid { get; set; }

    /// <summary>
    /// 投影系统
    /// </summary>
    public CoordinateSystem CoordinateSystem { get; set; }

    /// <summary>
    /// 查询指定范围内的要素
    /// </summary>
    /// <param name="extent"></param>
    /// <param name="fitler"></param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    public abstract IAsyncEnumerable<Feature> GetFeaturesAsync(
        Envelope extent,
        string fitler,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 数据源覆盖范围
    /// </summary>
    /// <returns></returns>
    public abstract Envelope Envelope { get; }

    /// <summary>
    /// 复制数据源对象
    /// </summary>
    /// <returns></returns>
    public abstract ISource Clone();

    /// <summary>
    /// 释放
    /// </summary>
    public abstract void Dispose();

    public abstract Task LoadAsync();

    /// <summary>初始化数据源，并在加载期间观察请求取消。</summary>
    /// <param name="cancellationToken">请求取消信号。</param>
    /// <returns>初始化任务。</returns>
    /// <remarks>默认转发到无取消参数的重载；支持取消的驱动应重写。</remarks>
    public virtual Task LoadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return LoadAsync();
    }
}
