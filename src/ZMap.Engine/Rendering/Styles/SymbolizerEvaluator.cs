using System;
using System.Collections.Generic;
using System.IO;
using ZMap.Rendering;
using ZMap.Style;

namespace ZMap.Engine.Rendering.Styles;

/// <summary>将样式符号器的表达式求值为后端无关的绘制参数。</summary>
internal static class SymbolizerEvaluator
{
    /// <summary>执行已求值绘制，并把资源和效果异常转换为稳定的渲染诊断。</summary>
    /// <param name="draw">实际绘制动作。</param>
    /// <param name="request">原始渲染请求。</param>
    /// <param name="sheet">样式表。</param>
    /// <param name="rule">所属规则。</param>
    /// <param name="symbolizer">符号器。</param>
    public static void DrawEvaluated(Action draw, RenderRequest request, StyleSheet sheet,
        StyleRule rule, Symbolizer symbolizer)
    {
        try
        {
            draw();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (StyleRenderDiagnosticException)
        {
            throw;
        }
        catch (UnsupportedRenderingEffectException)
        {
            throw new StyleRenderDiagnosticException(request.SnapshotVersion, sheet.Id, rule.Id,
                symbolizer.GetType().Name, "effect", "UnsupportedEffect");
        }
        catch (Exception exception) when (exception is FileNotFoundException or
                                              UnauthorizedAccessException or InvalidDataException or
                                              ArgumentException)
        {
            throw new StyleRenderDiagnosticException(request.SnapshotVersion, sheet.Id, rule.Id,
                symbolizer.GetType().Name, "resource", "ResourceError");
        }
    }

    /// <summary>求值单个符号器。</summary>
    /// <param name="symbolizer">待求值符号器。</param>
    /// <param name="context">表达式上下文。</param>
    /// <param name="request">原始渲染请求。</param>
    /// <param name="sheet">样式表。</param>
    /// <param name="rule">所属规则。</param>
    /// <returns>后端无关的已求值符号器。</returns>
    public static EvaluatedSymbolizer Evaluate(Symbolizer symbolizer, ExpressionContext context,
        RenderRequest request, StyleSheet sheet, StyleRule rule)
    {
        try
        {
            return symbolizer switch
            {
                ResourceFillSymbolizer resource => new EvaluatedFillSymbolizer(
                    EvaluateValue(resource.Color, context, "#000000", "color", request, sheet, rule, symbolizer),
                    EvaluateValue(resource.Opacity, context, 1, "opacity", request, sheet, rule, symbolizer) ??
                    1,
                    resource.Antialias,
                    EvaluateValue(resource.Pattern, context, null, "pattern", request, sheet, rule, symbolizer),
                    EvaluateValue(resource.Translate, context, null, "translate", request, sheet, rule,
                        symbolizer),
                    EvaluateValue(resource.TranslateAnchor, context, null, "translateAnchor",
                        request, sheet, rule, symbolizer),
                    EvaluateValue(resource.Uri, context, null, "uri", request, sheet, rule, symbolizer),
                    true),
                FillSymbolizer fill => new EvaluatedFillSymbolizer(
                    EvaluateValue(fill.Color, context, "#000000", "color", request, sheet, rule, symbolizer),
                    EvaluateValue(fill.Opacity, context, 1, "opacity", request, sheet, rule, symbolizer) ?? 1,
                    fill.Antialias,
                    EvaluateValue(fill.Pattern, context, null, "pattern", request, sheet, rule, symbolizer),
                    EvaluateValue(fill.Translate, context, null, "translate", request, sheet, rule,
                        symbolizer),
                    EvaluateValue(fill.TranslateAnchor, context, null, "translateAnchor",
                        request, sheet, rule, symbolizer),
                    null,
                    false),
                LineSymbolizer line => new EvaluatedLineSymbolizer(
                    EvaluateValue(line.Color, context, "#000000", "color", request, sheet, rule, symbolizer),
                    EvaluateValue(line.Opacity, context, 1, "opacity", request, sheet, rule, symbolizer) ?? 1,
                    EvaluateValue(line.Width, context, 1, "width", request, sheet, rule, symbolizer) ?? 1,
                    EvaluateValue(line.DashArray, context, Array.Empty<float>(), "dashArray", request, sheet, rule,
                        symbolizer),
                    EvaluateValue(line.DashOffset, context, 1, "dashOffset", request, sheet, rule,
                        symbolizer) ?? 1,
                    EvaluateValue(line.LineJoin, context, null, "lineJoin", request, sheet, rule, symbolizer),
                    EvaluateValue(line.LineCap, context, null, "lineCap", request, sheet, rule, symbolizer),
                    EvaluateValue(line.Translate, context, null, "translate", request, sheet, rule,
                        symbolizer),
                    EvaluateValue(line.TranslateAnchor, context, default(TranslateAnchor), "translateAnchor",
                        request, sheet, rule, symbolizer),
                    EvaluateValue(line.GapWidth, context, 0, "gapWidth", request, sheet, rule, symbolizer) ?? 0,
                    EvaluateValue(line.Offset, context, 0, "offset", request, sheet, rule, symbolizer) ?? 0,
                    EvaluateValue(line.Blur, context, 0, "blur", request, sheet, rule, symbolizer) ?? 0,
                    EvaluateValue(line.Gradient, context, 0, "gradient", request, sheet, rule, symbolizer) ?? 0,
                    EvaluateValue(line.Pattern, context, null, "pattern", request, sheet, rule, symbolizer)),
                TextSymbolizer text => new EvaluatedTextSymbolizer(
                    EvaluateValue(text.Label, context, null, "label", request, sheet, rule, symbolizer),
                    EvaluateValue(text.Color, context, "#000000", "color", request, sheet, rule, symbolizer),
                    EvaluateValue(text.Translate, context, null, "translate", request, sheet, rule,
                        symbolizer),
                    EvaluateValue(text.Opacity, context, 1, "opacity", request, sheet, rule, symbolizer) ?? 1,
                    EvaluateValue(text.BackgroundColor, context, null, "backgroundColor",
                        request, sheet, rule, symbolizer),
                    EvaluateValue(text.BackgroundOpacity, context, 1, "backgroundOpacity",
                        request, sheet, rule, symbolizer) ?? 1,
                    EvaluateValue(text.Radius, context, 0, "radius", request, sheet, rule, symbolizer) ?? 0,
                    EvaluateValue(text.RadiusColor, context, null, "radiusColor",
                        request, sheet, rule, symbolizer),
                    EvaluateValue(text.RadiusOpacity, context, 0, "radiusOpacity",
                        request, sheet, rule, symbolizer) ?? 0,
                    EvaluateValue(text.Font, context, new List<string>(), "font", request, sheet, rule, symbolizer),
                    EvaluateValue(text.Size, context, 14, "size", request, sheet, rule, symbolizer) ?? 14,
                    EvaluateValue(text.Weight, context, null, "weight", request, sheet, rule, symbolizer),
                    EvaluateValue(text.Style, context, null, "style", request, sheet, rule, symbolizer),
                    EvaluateValue(text.Align, context, null, "align", request, sheet, rule, symbolizer),
                    EvaluateValue(text.Rotate, context, 0, "rotate", request, sheet, rule, symbolizer) ?? 0,
                    EvaluateValue(text.Transform, context, TextTransform.None, "transform",
                        request, sheet, rule, symbolizer),
                    EvaluateValue(text.Offset, context, null, "offset", request, sheet, rule, symbolizer),
                    EvaluateValue(text.OutlineSize, context, 2, "outlineSize", request, sheet, rule,
                        symbolizer) ?? 2),
                MarkerSymbolizer marker => new EvaluatedMarkerSymbolizer(
                    EvaluateValue(marker.Size, context, 14, "size", request, sheet, rule, symbolizer) ?? 14,
                    EvaluateValue(marker.Uri, context, null, "uri", request, sheet, rule, symbolizer),
                    EvaluateValue(marker.Opacity, context, 1, "opacity", request, sheet, rule, symbolizer) ?? 1,
                    EvaluateValue(marker.Rotation, context, 0, "rotation", request, sheet, rule, symbolizer) ??
                    0),
                RasterSymbolizer raster => EvaluateRaster(raster, context, request, sheet, rule),
                _ => throw new NotSupportedException(
                    "The symbolizer type is not supported by the evaluated render contract.")
            };
        }
        catch (UnsupportedRenderingEffectException)
        {
            throw new StyleRenderDiagnosticException(request.SnapshotVersion, sheet.Id, rule.Id,
                symbolizer.GetType().Name, "effect", "UnsupportedEffect");
        }
    }

    /// <summary>求值栅格符号器。</summary>
    /// <param name="symbolizer">栅格符号器。</param>
    /// <param name="context">表达式上下文。</param>
    /// <param name="request">原始渲染请求。</param>
    /// <param name="sheet">样式表。</param>
    /// <param name="rule">所属规则。</param>
    /// <returns>已求值栅格符号器。</returns>
    public static EvaluatedRasterSymbolizer EvaluateRaster(RasterSymbolizer symbolizer,
        ExpressionContext context, RenderRequest request, StyleSheet sheet, StyleRule rule)
    {
        return new EvaluatedRasterSymbolizer(
            EvaluateValue(symbolizer.Opacity, context, 1, "opacity", request, sheet, rule, symbolizer) ?? 1,
            EvaluateValue(symbolizer.HueRotate, context, 0, "hueRotate", request, sheet, rule, symbolizer) ?? 0,
            EvaluateValue(symbolizer.BrightnessMin, context, 0, "brightnessMin", request, sheet, rule,
                symbolizer) ?? 0,
            EvaluateValue(symbolizer.BrightnessMax, context, 1, "brightnessMax", request, sheet, rule,
                symbolizer) ?? 1,
            EvaluateValue(symbolizer.Saturation, context, 0, "saturation", request, sheet, rule, symbolizer) ??
            0,
            EvaluateValue(symbolizer.Contrast, context, 0, "contrast", request, sheet, rule, symbolizer) ?? 0);
    }

    private static T EvaluateValue<T>(StyleValue<T> value, ExpressionContext context, T defaultValue,
        string property, RenderRequest request, StyleSheet sheet, StyleRule rule, Symbolizer symbolizer)
    {
        if (value == null)
            return defaultValue;

        try
        {
            return value.Evaluate(context, defaultValue);
        }
        catch (StyleEvaluationException exception)
        {
            throw new StyleRenderDiagnosticException(request.SnapshotVersion, sheet.Id, rule.Id,
                symbolizer.GetType().Name, property, "ExpressionFailure", exception.Code);
        }
    }
}
