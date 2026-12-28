using System;
using SkiaSharp;
using ZMap.Renderer.SkiaSharp.Internal;
using ZMap.Style;

namespace ZMap.Renderer.SkiaSharp;

public class LineRenderer(LineSymbolizer style) : SkiaRenderer
{
    protected override SKPaint CreatePaint(ExpressionContext context)
    {
        var opacity = style.Opacity?.Evaluate(context, 1) ?? 1;
        var width = style.Width?.Evaluate(context, 1) ?? 1;
        var color = style.Color?.Evaluate(context, "#000000") ?? "#000000";
        var dashArray = style.DashArray?.Evaluate(context) ?? Array.Empty<float>();
        var dashOffset = style.DashOffset?.Evaluate(context, 1) ?? 1;
        var lineJoin = style.LineJoin?.Evaluate(context);
        var cap = style.LineCap?.Evaluate(context);
        var pattern = style.Pattern?.Evaluate(context);
        var translate = style.Translate?.Evaluate(context);
        var gapWidth = style.GapWidth?.Evaluate(context) ?? 0;
        var offset = style.Offset?.Evaluate(context) ?? 0;
        var gradient = style.Gradient?.Evaluate(context) ?? 0;
        var blur = style.Blur?.Evaluate(context, 0) ?? 0;
        return SkiaPaintBuilder.CreateLinePaint(color, opacity, width, dashArray, dashOffset, lineJoin, cap,
            translate, gapWidth, offset, gradient, pattern, blur);
    }
}
