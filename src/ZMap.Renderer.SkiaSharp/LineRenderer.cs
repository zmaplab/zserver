using System;
using SkiaSharp;
using ZMap.Renderer.SkiaSharp.Utilities;
using ZMap.Style;

namespace ZMap.Renderer.SkiaSharp;

public class LineRenderer(LineStyle style) : SkiaRenderer, ILineRenderer<SKCanvas>
{
    protected override SKPaint CreatePaint()
    {
        var opacity = style.Opacity.Value ?? 1;
        var width = style.Width.Value ?? 1;
        var color = style.Color.Value;
        var dashArray = style.DashArray.Value ?? Array.Empty<float>();
        var dashOffset = style.DashOffset.Value ?? 1;
        var lineJoin = style.LineJoin.Value;
        var cap = style.LineCap.Value;
        // var translate = _style.Translate.Value;
        // var translateAnchor = _style.TranslateAnchor?.Value;
        // var gapWidth = _style.GapWidth.Value;
        // var offset = _style.Offset.Value;
        var blur = style.Blur.Value ?? 0;
        // var gradient = _style.Gradient.Value;
            
        var paint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            StrokeWidth = width,
            IsAntialias = true,
            Color = ColorUtility.GetColor(color, opacity)
        };

        if (Enum.TryParse<SKStrokeCap>(cap, out var strokeCap))
        {
            paint.StrokeCap = strokeCap;
        }

        if (Enum.TryParse<SKStrokeJoin>(lineJoin, out var join))
        {
            paint.StrokeJoin = join;
        }

        if (dashArray is { Length: 2 })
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
