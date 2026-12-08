using System.Threading;

namespace ZMap;

public interface IGraphicsService : IDisposable
{
    /// <summary>
    /// 应用跟踪标识符
    /// </summary>
    string TraceIdentifier { get; set; }

    /// <summary>
    /// 渲染宽度
    /// </summary>
    int Width { get; }

    /// <summary>
    /// 渲染高度
    /// </summary>
    int Height { get; }

    /// <summary>
    /// 获取渲染的图像
    /// </summary>
    /// <param name="format">已规范化的输出媒体类型（见 <see cref="ImageFormats"/>）。</param>
    /// <param name="bordered">是否绘制边框。</param>
    /// <returns>调用方负责释放的图像流。</returns>
    Stream GetImage(string format, bool bordered = false);

    /// <summary>
    /// 获取渲染的图像，并在编码前后观察请求取消。
    /// </summary>
    /// <param name="format">已规范化的输出媒体类型；后端不支持时应抛出 <see cref="NotSupportedException"/>。</param>
    /// <param name="bordered">是否绘制边界。</param>
    /// <param name="cancellationToken">请求取消信号。</param>
    /// <returns>调用方负责释放的成功输出流。</returns>
    /// <remarks>
    /// 默认实现转发到无取消参数的重载，已有外部实现保持兼容；实现应重写以提供确定性取消。
    /// 同步编码本身通常不可中断，取消应在编码前后检查并释放已编码缓冲。
    /// </remarks>
    Stream GetImage(string format, bool bordered, CancellationToken cancellationToken) => GetImage(format, bordered);

    /// <summary>
    /// 渲染影像数据
    /// </summary>
    /// <param name="extent"></param>
    /// <param name="geometry"></param>
    /// <param name="image"></param>
    /// <param name="style"></param>
    void Render(Envelope extent, Envelope geometry, ImageData image, RasterStyle style);

    /// <summary>使用请求上下文绘制栅格，使样式表达式能够读取缩放级别和比例尺。</summary>
    /// <param name="extent">输出范围。</param>
    /// <param name="geometry">影像范围。</param>
    /// <param name="image">影像数据。</param>
    /// <param name="style">栅格样式。</param>
    /// <param name="context">当前请求的表达式上下文。</param>
    void Render(Envelope extent, Envelope geometry, ImageData image, RasterStyle style, ExpressionContext context);

    /// <summary>绘制栅格并观察请求取消。</summary>
    /// <param name="extent">输出范围。</param>
    /// <param name="geometry">影像范围。</param>
    /// <param name="image">影像数据。</param>
    /// <param name="style">栅格样式。</param>
    /// <param name="context">当前请求的表达式上下文。</param>
    /// <param name="cancellationToken">请求取消信号。</param>
    /// <remarks>默认实现转发到无取消参数的重载，已有外部实现保持兼容。</remarks>
    void Render(Envelope extent, Envelope geometry, ImageData image, RasterStyle style, ExpressionContext context,
        CancellationToken cancellationToken) => Render(extent, geometry, image, style, context);

    /// <summary>
    /// 渲染矢量数据
    /// </summary>
    /// <param name="extent"></param>
    /// <param name="geometry"></param>
    /// <param name="style"></param>
    void Render(Envelope extent, Geometry geometry, VectorStyle style, ExpressionContext context);

    /// <summary>绘制矢量符号并观察请求取消。</summary>
    /// <param name="extent">输出范围。</param>
    /// <param name="geometry">待渲染几何对象。</param>
    /// <param name="style">矢量样式。</param>
    /// <param name="context">当前请求的表达式上下文。</param>
    /// <param name="cancellationToken">请求取消信号。</param>
    /// <remarks>默认实现转发到无取消参数的重载，已有外部实现保持兼容。</remarks>
    void Render(Envelope extent, Geometry geometry, VectorStyle style, ExpressionContext context,
        CancellationToken cancellationToken) => Render(extent, geometry, style, context);

    /// <summary>
    /// 使用 Feature 渲染矢量数据的兼容入口。
    /// </summary>
    /// <param name="extent">渲染范围。</param>
    /// <param name="geometry">待渲染几何对象。</param>
    /// <param name="style">矢量样式。</param>
    /// <param name="feature">当前空间要素。</param>
    void Render(Envelope extent, Geometry geometry, VectorStyle style, Feature feature)
    {
        Render(extent, geometry, style, new ExpressionContext(feature));
    }
}
