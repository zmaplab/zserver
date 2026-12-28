using System;
using System.Linq;
using SkiaSharp;
using ZMap.Source;
using ZMap.Style;

namespace ZMap.Renderer.SkiaSharp.Internal;

/// <summary>
/// Skia 后端支持的符号器类型与静态效果边界（发布期校验唯一来源）。
/// </summary>
internal static class SkiaSymbolizerCatalog
{
    /// <summary>判断 Skia 是否实现指定具体符号器的绘制。</summary>
    public static bool Supports(Symbolizer symbolizer)
    {
        ArgumentNullException.ThrowIfNull(symbolizer);
        var type = symbolizer.GetType();
        return type == typeof(FillSymbolizer) || type == typeof(ResourceFillSymbolizer) ||
               type == typeof(LineSymbolizer) || type == typeof(TextSymbolizer) ||
               type == typeof(MarkerSymbolizer) || type == typeof(RasterSymbolizer);
    }

    /// <summary>拒绝 Skia 当前明确不支持的静态效果和资源配置。</summary>
    public static bool Validate(Symbolizer symbolizer, SourceFilePolicy resourcePolicy, out string reason)
    {
        ArgumentNullException.ThrowIfNull(symbolizer);
        reason = null;
        if (!Supports(symbolizer))
        {
            reason = "symbolizer type is unsupported";
            return false;
        }

        switch (symbolizer)
        {
            case ResourceFillSymbolizer resource:
                if (resource is SpriteFillSymbolizer)
                {
                    reason = "sprite fill is unsupported";
                    return false;
                }

                if (TryConstant(resource.Uri, out string uri) &&
                    !SkiaResourceLoader.IsAllowedResource(uri, resourcePolicy))
                {
                    reason = "resource URI is invalid or outside allowed roots";
                    return false;
                }

                break;
            case FillSymbolizer fill:
                if (TryConstant(fill.Pattern, out string pattern) && !string.IsNullOrWhiteSpace(pattern))
                {
                    reason = "fill pattern is unsupported";
                    return false;
                }

                if (TryConstant(fill.Translate, out double[] translate) &&
                    translate?.Any(value => value != 0) == true)
                {
                    reason = "fill translation is unsupported";
                    return false;
                }

                break;
            case LineSymbolizer line:
                if (TryConstant(line.Pattern, out string linePattern) && !string.IsNullOrWhiteSpace(linePattern) ||
                    TryConstant(line.Translate, out double[] lineTranslate) &&
                    lineTranslate?.Any(value => value != 0) == true ||
                    TryConstant(line.GapWidth, out int? gap) && gap.GetValueOrDefault() != 0 ||
                    TryConstant(line.Offset, out int? offset) && offset.GetValueOrDefault() != 0 ||
                    TryConstant(line.Gradient, out int? gradient) && gradient.GetValueOrDefault() != 0)
                {
                    reason = "line effect is unsupported";
                    return false;
                }

                if (TryConstant(line.LineCap, out string cap) &&
                    !string.IsNullOrWhiteSpace(cap) &&
                    (!Enum.TryParse<SKStrokeCap>(cap, true, out var parsedCap) ||
                     !Enum.IsDefined(parsedCap)) ||
                    TryConstant(line.LineJoin, out string join) &&
                    !string.IsNullOrWhiteSpace(join) &&
                    (!Enum.TryParse<SKStrokeJoin>(join, true, out var parsedJoin) ||
                     !Enum.IsDefined(parsedJoin)))
                {
                    reason = "line enum is invalid";
                    return false;
                }

                break;
            case TextSymbolizer text:
                if (TryConstant(text.Radius, out float? radius) && radius.GetValueOrDefault() != 0 ||
                    TryConstant(text.RadiusColor, out string radiusColor) &&
                    !string.IsNullOrWhiteSpace(radiusColor) ||
                    TryConstant(text.Weight, out string weight) && !string.IsNullOrWhiteSpace(weight) ||
                    TryConstant(text.Style, out string textStyle) && !string.IsNullOrWhiteSpace(textStyle) ||
                    TryConstant(text.Translate, out double[] textTranslate) &&
                    textTranslate?.Any(value => value != 0) == true)
                {
                    reason = "text effect is unsupported";
                    return false;
                }

                break;
            case MarkerSymbolizer marker:
                if (TryConstant(marker.Rotation, out float? rotation) && rotation.GetValueOrDefault() != 0)
                {
                    reason = "marker rotation is unsupported";
                    return false;
                }

                break;
            case RasterSymbolizer raster:
                if (TryConstant(raster.HueRotate, out float? hue) && hue.GetValueOrDefault() != 0 ||
                    TryConstant(raster.BrightnessMin, out float? min) && min.GetValueOrDefault() != 0 ||
                    TryConstant(raster.BrightnessMax, out float? max) && max.GetValueOrDefault() != 1 ||
                    TryConstant(raster.Saturation, out float? saturation) && saturation.GetValueOrDefault() != 0 ||
                    TryConstant(raster.Contrast, out float? contrast) && contrast.GetValueOrDefault() != 0)
                {
                    reason = "raster color adjustment is unsupported";
                    return false;
                }

                break;
        }

        return true;
    }

    private static bool TryConstant<T>(StyleValue<T> value, out T result)
    {
        if (value is ConstantStyleValue<T> constant)
        {
            result = constant.Value;
            return true;
        }

        result = default;
        return false;
    }
}
