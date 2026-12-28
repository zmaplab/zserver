using NetTopologySuite.Geometries;
using SkiaSharp;
using ZMap.Renderer.SkiaSharp.Internal;
using ZMap.Source;
using ZMap.Style;

namespace ZMap.Renderer.SkiaSharp;

public class RasterRender(RasterSymbolizer style)
{
    private SKPaint CreatePaint(ExpressionContext context)
    {
        var expressionContext = context ?? new ExpressionContext();
        var hueRotate = style.HueRotate?.Evaluate(expressionContext) ?? 0;
        var brightnessMin = style.BrightnessMin?.Evaluate(expressionContext) ?? 0;
        var brightnessMax = style.BrightnessMax?.Evaluate(expressionContext) ?? 1;
        var saturation = style.Saturation?.Evaluate(expressionContext) ?? 0;
        var contrast = style.Contrast?.Evaluate(expressionContext) ?? 0;
        var opacity = style.Opacity?.Evaluate(expressionContext, 1) ?? 1;
        return SkiaPaintBuilder.CreateRasterPaint(opacity, hueRotate, brightnessMin, brightnessMax,
            saturation, contrast);
    }

    public void Render(SKCanvas graphics, Envelope geometry, Envelope extent, int width, int height, ImageData image)
    {
        Render(graphics, geometry, extent, width, height, image, new ExpressionContext());
    }

    /// <inheritdoc />
    public void Render(SKCanvas graphics, Envelope geometry, Envelope extent, int width, int height, ImageData image,
        ExpressionContext context)
    {
        using var paint = CreatePaint(context);
        SkiaRasterDrawer.DrawImage(graphics, geometry, extent, width, height, image, paint);
    }

    public override string ToString()
    {
        return $"{style}";
    }
}
