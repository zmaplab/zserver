using System;
using System.Linq;
using NetTopologySuite.Geometries;
using SkiaSharp;
using ZMap.Renderer.SkiaSharp.Utilities;
using ZMap.Rendering;
using ZMap.Source;
using ZMap.Style;

namespace ZMap.Renderer.SkiaSharp.Internal;

/// <summary>
/// V2 已求值绘制参数的 Skia 直绘实现：不再把 Evaluated* 回炉构造旧 Style Symbolizer。
/// 旧样式渲染器只服务兼容入口，新生产路径通过这里直接生成画笔并绘制。
/// </summary>
internal static class SkiaEvaluatedDrawer
{
    /// <summary>绘制已求值面参数；资源填充与实色填充走各自画笔构造路径。</summary>
    public static void DrawFill(SKCanvas canvas, Geometry geometry, Envelope extent, int width, int height,
        EvaluatedFillSymbolizer fill, SkiaResourceLoader resources, SkiaDrawingScratch scratch)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(geometry);
        ArgumentNullException.ThrowIfNull(extent);
        ArgumentNullException.ThrowIfNull(fill);
        ArgumentNullException.ThrowIfNull(resources);
        ArgumentNullException.ThrowIfNull(scratch);

        if (fill.UsesResource)
        {
            using var paint = resources.CreateResourceFillPaint(fill.ResourceUri, fill.Color, fill.Opacity,
                fill.Antialias);
            SkiaGeometryDrawing.Draw(canvas, paint, geometry, extent, width, height, scratch.Geometry);
            return;
        }

        SkiaPaintBuilder.ConfigureFillPaint(scratch.FillPaint, fill.Color, fill.Opacity, fill.Antialias,
            fill.Pattern, fill.Translate);
        SkiaGeometryDrawing.Draw(canvas, scratch.FillPaint, geometry, extent, width, height, scratch.Geometry);
    }

    /// <summary>绘制已求值线参数。</summary>
    public static void DrawLine(SKCanvas canvas, Geometry geometry, Envelope extent, int width, int height,
        EvaluatedLineSymbolizer line, SkiaDrawingScratch scratch)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(geometry);
        ArgumentNullException.ThrowIfNull(extent);
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(scratch);

        SkiaPaintBuilder.ConfigureLinePaint(scratch.LinePaint, line.Color, line.Opacity, line.Width,
            line.DashArray, line.DashOffset, line.LineJoin, line.LineCap, line.Translate, line.GapWidth,
            line.Offset, line.Gradient, line.Pattern, line.Blur);
        SkiaGeometryDrawing.Draw(canvas, scratch.LinePaint, geometry, extent, width, height, scratch.Geometry);
    }

    /// <summary>绘制已求值文字参数（含背景描边、变换、对齐和字体）。</summary>
    public static void DrawText(SKCanvas canvas, Geometry geometry, Envelope extent, int width, int height,
        EvaluatedTextSymbolizer style, SkiaDrawingScratch scratch)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(geometry);
        ArgumentNullException.ThrowIfNull(extent);
        ArgumentNullException.ThrowIfNull(style);
        ArgumentNullException.ThrowIfNull(scratch);
        if (string.IsNullOrEmpty(style.Label))
        {
            return;
        }

        var text = style.Label;
        if (style.Translate != null && Array.Exists(style.Translate, value => value != 0) ||
            style.Radius != 0 || !string.IsNullOrWhiteSpace(style.RadiusColor) || style.RadiusOpacity != 0 ||
            !string.IsNullOrWhiteSpace(style.Weight) || !string.IsNullOrWhiteSpace(style.Style))
        {
            throw new UnsupportedRenderingEffectException(
                "Text translation, radius, weight and style are not supported.");
        }

        var offset = style.Offset;
        if (offset != null &&
            (offset.Length != 2 || Array.Exists(offset, value => !float.IsFinite(value))))
        {
            throw new UnsupportedRenderingEffectException("Text offset must contain two finite values.");
        }

        switch (style.Transform)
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
                throw new UnsupportedRenderingEffectException(
                    $"Unsupported text transform '{style.Transform}'.");
        }

        if (style.Size <= 0 || !float.IsFinite(style.Size))
        {
            throw new UnsupportedRenderingEffectException("Text size or rotation is invalid.");
        }

        if (!float.IsFinite(style.Rotate))
        {
            throw new UnsupportedRenderingEffectException("Text size or rotation is invalid.");
        }

        if (!string.IsNullOrEmpty(style.Align) &&
            (!Enum.TryParse<SKTextAlign>(style.Align, true, out var parsedAlign) ||
             !Enum.IsDefined(parsedAlign)))
        {
            throw new UnsupportedRenderingEffectException("Unsupported text alignment.");
        }

        var interiorPoint = geometry.InteriorPoint;
        var interiorCoordinate = new Coordinate(interiorPoint.X, interiorPoint.Y);
        var centroidPoint = CoordinateTransformUtility.WordToExtent(extent, width, height, interiorCoordinate);
        var offsetX = centroidPoint.X;
        var offsetY = centroidPoint.Y;
        if (offset != null)
        {
            offsetX += offset.ElementAtOrDefault(0);
            offsetY += offset.ElementAtOrDefault(1);
        }

        var paint = scratch.TextPaint;
        paint.Reset();
        paint.Style = SKPaintStyle.Fill;
        paint.IsAntialias = true;
        paint.Color = ColorUtility.GetColor(style.Color ?? "#000000", style.Opacity);
        using var font = CreateFont(style);
        if (!string.IsNullOrWhiteSpace(style.BackgroundColor))
        {
            font.MeasureText(text, out var rect, paint);
            var point = new SKPoint(offsetX - rect.Width / 2, offsetY);
            using var textPath = font.GetTextPath(text, point);
            var outlinePath = scratch.TextOutlinePath;
            outlinePath.Rewind();
            outlinePath.FillType = SKPathFillType.Winding;
            var backgroundPaint = scratch.TextBackgroundPaint;
            backgroundPaint.Reset();
            backgroundPaint.Style = SKPaintStyle.StrokeAndFill;
            backgroundPaint.StrokeWidth = style.OutlineSize <= 0 ? 3 : style.OutlineSize;
            backgroundPaint.IsAntialias = true;
            backgroundPaint.Color = ColorUtility.GetColor(style.BackgroundColor, style.BackgroundOpacity);
            backgroundPaint.GetFillPath(textPath, outlinePath);
            canvas.DrawPath(outlinePath, backgroundPaint);
        }

        var align = Enum.TryParse<SKTextAlign>(style.Align, true, out var parsed)
            ? parsed
            : SKTextAlign.Center;
        canvas.DrawText(text, offsetX, offsetY, align, font, paint);
    }

    /// <summary>绘制已求值标记参数，URI 为空时使用默认白色图标。</summary>
    public static void DrawMarker(SKCanvas canvas, Geometry geometry, Envelope extent, int width, int height,
        EvaluatedMarkerSymbolizer marker, SkiaResourceLoader resources, SkiaDrawingScratch scratch)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(geometry);
        ArgumentNullException.ThrowIfNull(extent);
        ArgumentNullException.ThrowIfNull(marker);
        ArgumentNullException.ThrowIfNull(resources);
        ArgumentNullException.ThrowIfNull(scratch);

        if (marker.Size <= 0 || !float.IsFinite(marker.Rotation))
        {
            throw new UnsupportedRenderingEffectException("Marker size or rotation is invalid.");
        }

        if (marker.Rotation != 0)
        {
            throw new UnsupportedRenderingEffectException("Marker rotation is not supported.");
        }

        var interiorPoint = geometry.InteriorPoint;
        var centroid = new Coordinate(interiorPoint.X, interiorPoint.Y);
        var centroidPoint = CoordinateTransformUtility.WordToExtent(extent, width, height, centroid);
        var half = marker.Size / 2f;
        var rect = new SKRect(centroidPoint.X - half, centroidPoint.Y - half, centroidPoint.X + half,
            centroidPoint.Y + half);
        using var lease = resources.AcquireSymbolBitmap(marker.Uri);
        scratch.MarkerPaint.Reset();
        scratch.MarkerPaint.Color = ColorUtility.GetColor("#ffffffff", marker.Opacity);
        canvas.DrawBitmap(lease?.Resource ?? SkiaResourceLoader.DefaultMarkerBitmap, rect, scratch.MarkerPaint);
    }

    /// <summary>绘制已求值栅格参数；空影像直接跳过。</summary>
    public static void DrawRaster(SKCanvas canvas, Envelope geometry, Envelope extent, int width, int height,
        ImageData image, EvaluatedRasterSymbolizer raster)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(extent);
        ArgumentNullException.ThrowIfNull(raster);
        if (image == null || image.IsEmpty)
        {
            return;
        }

        using var paint = SkiaPaintBuilder.CreateRasterPaint(raster.Opacity, raster.HueRotate,
            raster.BrightnessMin, raster.BrightnessMax, raster.Saturation, raster.Contrast);
        SkiaRasterDrawer.DrawImage(canvas, geometry, extent, width, height, image, paint);
    }

    private static SKFont CreateFont(EvaluatedTextSymbolizer style)
    {
        var families = style.Font?.ToArray() ?? Array.Empty<string>();
        var font = FontUtility.Get(families).ToFont();
        font.Size = style.Size;
        font.SkewX = style.Rotate;
        return font;
    }
}
