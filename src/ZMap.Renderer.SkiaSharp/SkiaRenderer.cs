using NetTopologySuite.Geometries;
using SkiaSharp;
using ZMap.Renderer.SkiaSharp.Internal;
using ZMap.Style;

namespace ZMap.Renderer.SkiaSharp;

/// <summary>
/// 旧样式渲染器兼容基类：接收含表达式求值的旧 <see cref="Symbolizer"/> 并直接绘制。
/// V2 已求值路径使用 <see cref="Internal.SkiaEvaluatedDrawer"/>，不再构造此体系。
/// </summary>
public abstract class SkiaRenderer
{
    /// <summary>根据当前表达式上下文创建画笔。</summary>
    protected abstract SKPaint CreatePaint(ExpressionContext context);

    /// <summary>使用旧样式上下文绘制几何。</summary>
    public void Render(SKCanvas graphics, Geometry geometry, Envelope extent, int width, int height,
        Feature feature)
    {
        Render(graphics, geometry, extent, width, height, new ExpressionContext(feature));
    }

    /// <summary>使用旧样式表达式上下文绘制几何。</summary>
    public virtual void Render(SKCanvas graphics, Geometry geometry, Envelope extent, int width, int height,
        ExpressionContext context)
    {
        using var buffer = new SkiaGeometryBuffer();
        Render(graphics, geometry, extent, width, height, context, buffer);
    }

    /// <summary>使用调用方复用的几何缓冲绘制旧样式几何。</summary>
    internal void Render(SKCanvas graphics, Geometry geometry, Envelope extent, int width, int height,
        ExpressionContext context, SkiaGeometryBuffer buffer)
    {
        using var paint = CreatePaint(context);
        if (paint != null)
        {
            SkiaGeometryDrawing.Draw(graphics, paint, geometry, extent, width, height, buffer);
        }
    }
}
