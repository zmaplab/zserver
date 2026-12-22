using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System;
using System.Globalization;
using Newtonsoft.Json.Linq;
using ZMap.SLD;
using ZMap.Style;

namespace ZServer.Store;

/// <summary>同一 SLD 文档的图层绑定及有序规则，供候选构建阶段使用。</summary>
/// <param name="LayerName">SLD 命名图层；无命名图层时为空。</param>
/// <param name="Rules">供运行时候选使用的有序规则。</param>
internal sealed record ParsedSld(
    string LayerName,
    ImmutableArray<StyleRule> Rules);

/// <summary>将已捕获的旧版 SLD 文件解析为运行时规则。</summary>
internal static class LegacySldParser
{
    /// <summary>解析并校验一批捕获的 SLD 文档，不修改已发布状态。</summary>
    /// <param name="files">文件名及对应的非空 SLD 内容。</param>
    /// <returns>以 SLD 名称索引的完整规则集合。</returns>
    /// <exception cref="ArgumentNullException">文件集合为 null。</exception>
    /// <exception cref="ArgumentException">文档中的静态样式参数无效。</exception>
    /// <exception cref="InvalidOperationException">文档格式或名称不合法。</exception>
    /// <exception cref="NotSupportedException">文档使用了不支持的样式功能。</exception>
    internal static Dictionary<string, ParsedSld> Parse(IReadOnlyDictionary<string, byte[]> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        var next = new Dictionary<string, ParsedSld>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            using var stream = new MemoryStream(file.Value, writable: false);
            var sld = StyledLayerDescriptor.Load(stream);
            ValidateStaticParameters(sld);
            var visitor = new SldStyleVisitor();
            sld.Accept(visitor, null);
            string layerName = null;
            if (sld.Layers?.SingleOrDefault() is NamedLayer namedLayer)
            {
                if (string.IsNullOrWhiteSpace(namedLayer.Name))
                    throw new InvalidOperationException($"SLD '{sld.Name}' has an empty NamedLayer name.");
                foreach (var rule in visitor.StyleRules)
                    rule.SldLayerName = namedLayer.Name;
                layerName = namedLayer.Name;
            }

            if (string.IsNullOrWhiteSpace(sld.Name))
            {
                continue;
            }

            var rules = visitor.StyleRules.ToImmutableArray();
            if (!next.TryAdd(sld.Name, new ParsedSld(layerName, rules)))
                throw new InvalidOperationException($"Duplicate SLD name '{sld.Name}'.");
        }
        return next;
    }

    // 仅转换有静态文本的 SLD 参数；无法正确构建的嵌套表达式明确拒绝。
    private static void ValidateStaticParameters(StyledLayerDescriptor descriptor)
    {
        foreach (var layer in descriptor.Layers ?? [])
        {
            if (layer is not NamedLayer namedLayer)
                continue;
            foreach (var style in (namedLayer.Styles ?? []).OfType<UserStyle>())
            foreach (var featureStyle in style.FeatureTypeStyles ?? [])
            foreach (var rule in featureStyle.Rules ?? [])
            foreach (var symbol in rule.Symbolizers ?? [])
            {
                if (symbol is PolygonSymbolizer polygon)
                {
                    ValidateParameters(polygon.Fill?.Parameters, false);
                    ValidateParameters(polygon.Stroke?.Parameters, true);
                }
                else if (symbol is ZMap.SLD.LineSymbolizer line)
                    ValidateParameters(line.Stroke?.Parameters, true);
                else if (symbol is ZMap.SLD.TextSymbolizer text)
                    ValidateTextSize(text.Font);
            }
        }
    }

    private static void ValidateParameters(NamedParameter[] parameters, bool stroke)
    {
        if (parameters == null)
            return;
        var properties = new JObject();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var parameter in parameters)
        {
            if (parameter == null)
                throw new ArgumentException("SLD parameter cannot be null.");
            if (!names.Add(parameter.Name))
                throw new ArgumentException($"Duplicate SLD parameter '{parameter.Name}'.");
            if (parameter.Items is { Length: > 0 } || parameter.Text is not { Length: > 0 })
                throw new NotSupportedException($"SLD parameter '{parameter.Name}' must contain a text value.");
            // XmlSerializer may split text at whitespace; normalize before both validation and conversion.
            var text = (parameter.Name == "stroke-dasharray"
                ? string.Join(" ", parameter.Text)
                : string.Concat(parameter.Text)).Trim();
            parameter.Text = [text];
            var name = parameter.Name switch
            {
                "fill" or "stroke" => "color",
                "fill-opacity" or "stroke-opacity" => "opacity",
                "stroke-linejoin" => "lineJoin",
                "stroke-linecap" => "lineCap",
                "stroke-dasharray" => "dashArray",
                "stroke-width" => "width",
                _ => null
            };
            if (name == null)
                continue;
            if (name == "dashArray")
            {
                if (string.IsNullOrWhiteSpace(text))
                    throw new ArgumentException("SLD dash array cannot be empty.");
                properties[name] = new JArray(text.Split([' ', ',', '\t', '\r', '\n'],
                        StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => float.Parse(x, CultureInfo.InvariantCulture)));
            }
            else
                properties[name] = text;
        }
        LegacyStyleJsonParser.ValidateConstantProperties(properties, stroke ? "line" : "fill");
    }

    private static void ValidateTextSize(NamedParameter[] font)
    {
        foreach (var parameter in font ?? [])
        {
            if (parameter?.Name != "font-size")
                continue;
            if (parameter.Items is { Length: > 0 } || parameter.Text is not { Length: > 0 })
                throw new NotSupportedException("SLD font-size must contain a text value.");
            var text = string.Concat(parameter.Text).Trim();
            parameter.Text = [text];
            LegacyStyleJsonParser.ValidateConstantProperties(new JObject { ["size"] = text }, "text");
        }
    }

}
