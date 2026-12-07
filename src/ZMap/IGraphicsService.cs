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
    /// <param name="format"></param>
    /// <param name="bordered"></param>
    /// <returns></returns>
    Stream GetImage(string format, bool bordered = false);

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

    /// <summary>
    /// 渲染矢量数据
    /// </summary>
    /// <param name="extent"></param>
    /// <param name="geometry"></param>
    /// <param name="style"></param>
    void Render(Envelope extent, Geometry geometry, VectorStyle style, ExpressionContext context);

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
