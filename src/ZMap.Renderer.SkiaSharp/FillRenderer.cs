using System;
using SkiaSharp;
using ZMap.Renderer.SkiaSharp.Utilities;
using ZMap.Style;

namespace ZMap.Renderer.SkiaSharp;

public class FillRenderer(FillSymbolizer style) : SkiaRenderer, IFillRenderer<SKCanvas>
{
    protected readonly FillSymbolizer Style = style;

    protected override SKPaint CreatePaint(ExpressionContext context)
    {
        var opacity = Style.Opacity?.Evaluate(context, 1) ?? 1;
        var color = Style.Color?.Evaluate(context, "#000000") ?? "#000000";
        var antialias = Style.Antialias;
        var translation = Style.Translate?.Evaluate(context);
        if (translation != null && Array.Exists(translation, x => x != 0))
            throw new UnsupportedRenderingEffectException("Fill translation is not supported.");

        return new SKPaint
        {
            Style = SKPaintStyle.Fill,
            IsAntialias = antialias,
            Color = ColorUtility.GetColor(color, opacity)
        };
    }
}
