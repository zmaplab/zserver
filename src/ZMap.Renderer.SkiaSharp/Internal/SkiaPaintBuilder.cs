using System;
using SkiaSharp;
using ZMap.Renderer.SkiaSharp.Utilities;

namespace ZMap.Renderer.SkiaSharp.Internal;

/// <summary>
/// Skia 绘制参数校验与 SKPaint 构造的共享实现。旧样式渲染器和已求值渲染路径共用同一套
/// 效果边界，避免发布期校验、旧绘制器和 V2 直绘路径的拒绝规则漂移。
/// </summary>
internal static class SkiaPaintBuilder
{
    /// <summary>校验面填充效果并创建画笔。</summary>
    public static SKPaint CreateFillPaint(string color, float opacity, bool antialias, string pattern,
        double[] translate)
    {
        var paint = new SKPaint();
        try
        {
            ConfigureFillPaint(paint, color, opacity, antialias, pattern, translate);
            return paint;
        }
        catch
        {
            paint.Dispose();
            throw;
        }
    }

    /// <summary>把面填充参数写入可复用画笔，先重置旧状态避免串样式。</summary>
    public static void ConfigureFillPaint(SKPaint paint, string color, float opacity, bool antialias,
        string pattern, double[] translate)
    {
        ArgumentNullException.ThrowIfNull(paint);

        if (!string.IsNullOrWhiteSpace(pattern))
        {
            throw new UnsupportedRenderingEffectException("Fill pattern is not supported.");
        }

        if (translate != null && Array.Exists(translate, value => value != 0))
        {
            throw new UnsupportedRenderingEffectException("Fill translation is not supported.");
        }

        paint.Reset();
        paint.Style = SKPaintStyle.Fill;
        paint.IsAntialias = antialias;
        paint.Color = ColorUtility.GetColor(color, opacity);
    }

    /// <summary>校验线效果和动态值并创建描边画笔。</summary>
    public static SKPaint CreateLinePaint(string color, float opacity, int width, float[] dashArray,
        float dashOffset, string lineJoin, string lineCap, double[] translate, int gapWidth, int offset,
        int gradient, string pattern, int blur)
    {
        var paint = new SKPaint();
        try
        {
            ConfigureLinePaint(paint, color, opacity, width, dashArray, dashOffset, lineJoin, lineCap,
                translate, gapWidth, offset, gradient, pattern, blur);
            return paint;
        }
        catch
        {
            paint.Dispose();
            throw;
        }
    }

    /// <summary>把线描边参数写入可复用画笔，先重置旧状态避免残留路径效果或滤镜。</summary>
    public static void ConfigureLinePaint(SKPaint paint, string color, float opacity, int width,
        float[] dashArray, float dashOffset, string lineJoin, string lineCap, double[] translate,
        int gapWidth, int offset, int gradient, string pattern, int blur)
    {
        ArgumentNullException.ThrowIfNull(paint);

        if (!string.IsNullOrWhiteSpace(pattern) ||
            translate != null && Array.Exists(translate, value => value != 0) ||
            gapWidth != 0 ||
            offset != 0 ||
            gradient != 0)
        {
            throw new UnsupportedRenderingEffectException(
                "Line pattern, translation, gap, offset and gradient are not supported.");
        }

        if (width < 0 || blur < 0 || !float.IsFinite(dashOffset))
        {
            throw new UnsupportedRenderingEffectException("Line width, blur or dash offset is invalid.");
        }

        if (!string.IsNullOrEmpty(lineCap) &&
            (!Enum.TryParse<SKStrokeCap>(lineCap, true, out var parsedCap) || !Enum.IsDefined(parsedCap)))
        {
            throw new UnsupportedRenderingEffectException("Unsupported line cap.");
        }

        if (!string.IsNullOrEmpty(lineJoin) &&
            (!Enum.TryParse<SKStrokeJoin>(lineJoin, true, out var parsedJoin) || !Enum.IsDefined(parsedJoin)))
        {
            throw new UnsupportedRenderingEffectException("Unsupported line join.");
        }

        dashArray ??= Array.Empty<float>();
        if (dashArray.Length > 0 &&
            (dashArray.Length % 2 != 0 || Array.Exists(dashArray, value => !float.IsFinite(value) || value <= 0)))
        {
            throw new UnsupportedRenderingEffectException(
                "Line dash array must contain an even number of positive finite values.");
        }

        paint.Reset();
        paint.Style = SKPaintStyle.Stroke;
        paint.StrokeWidth = width;
        paint.IsAntialias = true;
        paint.Color = ColorUtility.GetColor(color, opacity);

        if (Enum.TryParse<SKStrokeCap>(lineCap, true, out var strokeCap))
        {
            paint.StrokeCap = strokeCap;
        }

        if (Enum.TryParse<SKStrokeJoin>(lineJoin, true, out var strokeJoin))
        {
            paint.StrokeJoin = strokeJoin;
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
    }

    /// <summary>校验栅格调色效果和透明度并创建绘制画笔。</summary>
    public static SKPaint CreateRasterPaint(float opacity, float hueRotate, float brightnessMin,
        float brightnessMax, float saturation, float contrast)
    {
        if (hueRotate != 0 || brightnessMin != 0 || brightnessMax != 1 || saturation != 0 || contrast != 0)
        {
            throw new UnsupportedRenderingEffectException("Raster color adjustments are not supported.");
        }

        if (!float.IsFinite(opacity) || opacity < 0 || opacity > 1)
        {
            throw new UnsupportedRenderingEffectException(
                $"Raster opacity must be between 0 and 1, but was '{opacity}'.");
        }

        return new SKPaint
        {
            Color = SKColors.White.WithAlpha((byte)Math.Round(opacity * 255))
        };
    }
}
