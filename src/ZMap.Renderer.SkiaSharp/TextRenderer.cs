using System;
using System.Linq;
using NetTopologySuite.Geometries;
using SkiaSharp;
using ZMap.Renderer.SkiaSharp.Utilities;
using ZMap.Style;

namespace ZMap.Renderer.SkiaSharp;

public class TextRenderer(TextSymbolizer style) : SkiaRenderer
{
    public override void Render(SKCanvas graphics, Geometry geometry, Envelope extent, int width, int height,
        ExpressionContext context)
    {
        if (style.Label == null)
        {
            return;
        }

        var interiorPoint = geometry.InteriorPoint;

        var interiorCoordinate = new Coordinate(interiorPoint.X, interiorPoint.Y);
        // comments: 不能过滤， 缓存区外的数据也要绘制，如跨边界的文字
        // if (!extent.Contains(interiorCoordinate))
        // {
        //     return;
        // }

        var text = style.Label.Evaluate(context);

        // if (string.IsNullOrWhiteSpace(_style.Property.Body))
        // {
        //     text = feature[_style.Property.Value];
        // }
        // else
        // {
        //     var func = DynamicCompilationUtilities.GetFunc<string>(_style.Property.Body);
        //     text = func?.Value;
        // }

        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var transform = style.Transform?.Evaluate(context, TextTransform.None) ?? TextTransform.None;
        var offset = style.Offset?.Evaluate(context);
        var translate = style.Translate?.Evaluate(context);
        if (offset != null && (offset.Length != 2 || Array.Exists(offset, value => !float.IsFinite(value))))
            throw new UnsupportedRenderingEffectException("Text offset must contain two finite values.");
        if ((translate != null && Array.Exists(translate, x => x != 0)) ||
            (style.Radius?.Evaluate(context) ?? 0) != 0 ||
            !string.IsNullOrEmpty(style.RadiusColor?.Evaluate(context)) ||
            style.RadiusOpacity?.Evaluate(context) != null ||
            !string.IsNullOrEmpty(style.Weight?.Evaluate(context)) ||
            !string.IsNullOrEmpty(style.Style?.Evaluate(context)))
            throw new UnsupportedRenderingEffectException(
                "Text translation, radius, weight and style are not supported.");

        switch (transform)
        {
            case TextTransform.Lowercase:
                text = text.ToLowerInvariant();
                break;
            case TextTransform.Uppercase:
                text = text.ToUpperInvariant();
                break;
            case TextTransform.None:
                break;
            default:
                throw new UnsupportedRenderingEffectException($"Unsupported text transform '{transform}'.");
        }

        // ReSharper disable once InconsistentNaming
        var centroidSKPoint = CoordinateTransformUtility.WordToExtent(extent,
            width,
            height, interiorCoordinate);

        var offsetX = centroidSKPoint.X;
        var offsetY = centroidSKPoint.Y;

        if (offset != null)
        {
            offsetX += offset.ElementAtOrDefault(0);
            offsetY += offset.ElementAtOrDefault(1);
        }

        using var paint = CreatePaint(context);
        using var font = CreateFont(context);
        var backgroundColor = style.BackgroundColor?.Evaluate(context);
        if (!string.IsNullOrWhiteSpace(backgroundColor))
        {
            font.MeasureText(text, out var rect, paint);
            var point = new SKPoint(offsetX - rect.Width / 2, offsetY);
            using var textPath = font.GetTextPath(text, point);
            // Create a new path for the outlines of the path
            using var outlinePath = new SKPath();
            using var backgroundPaint = CreateBackgroundPaint(backgroundColor, context);
            backgroundPaint.GetFillPath(textPath, outlinePath);
            graphics.DrawPath(outlinePath, backgroundPaint);
        }

        var alignValue = style.Align?.Evaluate(context);
        if (!string.IsNullOrEmpty(alignValue) &&
            (!Enum.TryParse<SKTextAlign>(alignValue, true, out var parsedAlign) || !Enum.IsDefined(parsedAlign)))
            throw new UnsupportedRenderingEffectException("Unsupported text alignment.");
        var align = Enum.TryParse<SKTextAlign>(alignValue, true, out var a) ? a : SKTextAlign.Center;
        graphics.DrawText(text, offsetX, offsetY, align, font, paint);
    }

    private SKPaint CreateBackgroundPaint(string color, ExpressionContext context)
    {
        var size = style.OutlineSize?.Evaluate(context, 2) ?? 2;
        if (size <= 0)
        {
            size = 3;
        }

        return new SKPaint
        {
            Style = SKPaintStyle.StrokeAndFill,
            StrokeWidth = size,
            IsAntialias = true,
            Color = ColorUtility.GetColor(color, style.BackgroundOpacity?.Evaluate(context, 1) ?? 1)
        };
    }

    protected override SKPaint CreatePaint(ExpressionContext context)
    {
        // TODO: 暂时只取第一个字体

        var color = style.Color?.Evaluate(context, "#000000") ?? "#000000";

        var paint = new SKPaint
        {
            Style = SKPaintStyle.Fill,
            IsAntialias = true,
            Color = ColorUtility.GetColor(color, style.Opacity?.Evaluate(context, 1) ?? 1),
        };

        return paint;
    }

    private SKFont CreateFont(ExpressionContext context)
    {
        var fontFamily = style.Font?.Evaluate(context)?.ElementAtOrDefault(0);
        var size = style.Size?.Evaluate(context, 14) ?? 14;
        var rotate = style.Rotate?.Evaluate(context, 0) ?? 0;
        if (size <= 0 || !float.IsFinite(rotate))
            throw new UnsupportedRenderingEffectException("Text size or rotation is invalid.");
        var font = FontUtility.Get(fontFamily).ToFont();
        font.Size = size;
        font.SkewX = rotate;
        return font;
    }
}
