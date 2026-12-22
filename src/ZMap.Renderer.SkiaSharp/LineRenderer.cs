using System;
using SkiaSharp;
using ZMap.Renderer.SkiaSharp.Utilities;
using ZMap.Style;

namespace ZMap.Renderer.SkiaSharp;

public class LineRenderer(LineSymbolizer style) : SkiaRenderer, ILineRenderer<SKCanvas>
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
        if (!string.IsNullOrWhiteSpace(style.Pattern?.Evaluate(context)) ||
            style.Translate?.Evaluate(context) is { } translation && Array.Exists(translation, x => x != 0) ||
            (style.GapWidth?.Evaluate(context) ?? 0) != 0 ||
            (style.Offset?.Evaluate(context) ?? 0) != 0 ||
            (style.Gradient?.Evaluate(context) ?? 0) != 0)
            throw new UnsupportedRenderingEffectException(
                "Line pattern, translation, gap, offset and gradient are not supported.");
        var blur = style.Blur?.Evaluate(context, 0) ?? 0;

        if (!string.IsNullOrEmpty(cap) && !Enum.TryParse<SKStrokeCap>(cap, true, out _))
            throw new UnsupportedRenderingEffectException($"Unsupported line cap '{cap}'.");
        if (!string.IsNullOrEmpty(lineJoin) && !Enum.TryParse<SKStrokeJoin>(lineJoin, true, out _))
            throw new UnsupportedRenderingEffectException($"Unsupported line join '{lineJoin}'.");
        if (dashArray.Length > 0 &&
            (dashArray.Length % 2 != 0 || Array.Exists(dashArray, x => !float.IsFinite(x) || x <= 0)))
            throw new UnsupportedRenderingEffectException(
                "Line dash array must contain an even number of positive finite values.");

        var paint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            StrokeWidth = width,
            IsAntialias = true,
            Color = ColorUtility.GetColor(color, opacity)
        };

        if (Enum.TryParse<SKStrokeCap>(cap, true, out var strokeCap))
        {
            paint.StrokeCap = strokeCap;
        }

        if (Enum.TryParse<SKStrokeJoin>(lineJoin, true, out var join))
        {
            paint.StrokeJoin = join;
        }

        if (dashArray.Length > 0)
        {
            using var pathEffect = SKPathEffect.CreateDash(dashArray, dashOffset);
            paint.PathEffect = pathEffect;
        }

        if (blur > 0)
        {
            using var imageFilter = SKImageFilter.CreateBlur(blur, blur);
            paint.ImageFilter = imageFilter;
        }

        return paint;
    }
}
