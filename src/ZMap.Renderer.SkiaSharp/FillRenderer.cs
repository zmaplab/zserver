using SkiaSharp;
using ZMap.Renderer.SkiaSharp.Internal;
using ZMap.Style;

namespace ZMap.Renderer.SkiaSharp;

public class FillRenderer(FillSymbolizer style) : SkiaRenderer
{
    protected readonly FillSymbolizer Style = style;

    protected override SKPaint CreatePaint(ExpressionContext context)
    {
        var pattern = Style.Pattern?.Evaluate(context);
        var opacity = Style.Opacity?.Evaluate(context, 1) ?? 1;
        var color = Style.Color?.Evaluate(context, "#000000") ?? "#000000";
        var translation = Style.Translate?.Evaluate(context);
        return SkiaPaintBuilder.CreateFillPaint(color, opacity, Style.Antialias, pattern, translation);
    }
}
