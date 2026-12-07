namespace ZMap.Renderer;

/// <summary>
/// 栅格数据绘制器
/// </summary>
/// <typeparam name="TGraphics"></typeparam>
public interface IRasterRender<in TGraphics> : IRenderer
{
    void Render(TGraphics graphics, Envelope content, Envelope extent, int width, int height, ImageData image);

    /// <summary>使用当前请求的表达式上下文绘制栅格。</summary>
    /// <param name="graphics">目标画布。</param>
    /// <param name="content">影像空间范围。</param>
    /// <param name="extent">输出空间范围。</param>
    /// <param name="width">输出宽度。</param>
    /// <param name="height">输出高度。</param>
    /// <param name="image">影像数据。</param>
    /// <param name="context">当前请求的表达式上下文。</param>
    void Render(TGraphics graphics, Envelope content, Envelope extent, int width, int height, ImageData image,
        ExpressionContext context);
}
