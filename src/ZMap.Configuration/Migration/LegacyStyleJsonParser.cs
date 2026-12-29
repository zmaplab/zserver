using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json.Linq;
using ZMap.Extensions;
using ZMap.Infrastructure;
using ZMap.Model;
using ZMap.Source;
using ZMap.Style;
using ZMap.Configuration.Extensions;

namespace ZMap.Configuration.Migration;

/// <summary>将旧 JSON 样式配置校验并解析为 V2 规则，供新旧配置适配使用。</summary>
internal sealed class LegacyStyleJsonParser
{
    private readonly ILogger _logger = Log.CreateLogger<LegacyStyleJsonParser>();
    private SourceFilePolicy _resourcePolicy;

    internal LegacyStyleJsonParser(SourceFilePolicy resourcePolicy = null)
    {
        _resourcePolicy = resourcePolicy;
    }

    /// <summary>按文档顺序解析旧样式规则，遇到错误时不返回部分结果。</summary>
    /// <param name="configurations">非空配置文档列表，元素不得为 null。</param>
    /// <returns>按照配置顺序排列的 V2 规则。</returns>
    /// <exception cref="ArgumentNullException">配置文档列表或其中的文档为 null。</exception>
    /// <exception cref="ArgumentException">样式段格式错误。</exception>
    /// <exception cref="InvalidOperationException">样式规则解析或验证失败。</exception>
    internal Task<List<StyleRule>> ParseAsync(List<JObject> configurations)
    {
        ArgumentNullException.ThrowIfNull(configurations);
        _resourcePolicy ??= CreateResourcePolicy(configurations);
        var dict = new Dictionary<string, StyleRule>();
        foreach (var configuration in configurations)
        {
            ArgumentNullException.ThrowIfNull(configuration);
            var sections = configuration.SelectToken("styleGroups");
            if (sections == null)
            {
                continue;
            }
            if (sections is not JObject)
                throw new ArgumentException("styleGroups must be an object.");

            foreach (var section in sections.Children<JProperty>())
            {
                var obj = section.Value as JObject;
                if (obj == null)
                {
                    throw new ArgumentException($"StyleGroup {section.Name} must be an object.");
                }

                try
                {
                    var descriptionToken = obj["description"];
                    var filter = obj.GetFilterExpression();
                    if (obj["styles"] is { Type: not JTokenType.Null } and not JArray)
                        throw new ArgumentException("styles must be an array.");
                    var stylesToken = obj["styles"] as JArray;
                    var styles = GetStyles(stylesToken);
                    var rule = new StyleRule
                    {
                        Id = section.Name,
                        Name = section.Name,
                        Filter = filter,
                        Description = descriptionToken?.Value<string>(),
                        VisibleLimit = ParseLegacyVisibleLimit(obj),
                        Symbolizers = styles.Cast<Symbolizer>().ToImmutableArray()
                    };

                    if (!dict.TryAdd(section.Name, rule))
                        throw new ArgumentException($"Duplicate style group '{section.Name}'.");
                }
                catch (Exception e)
                {
                    _logger.LogError(e, "StyleGroup {StyleGroup} 配置不正确", section.Name);
                    throw new InvalidOperationException($"StyleGroup '{section.Name}' 配置不正确。", e);
                }
            }
        }

        return Task.FromResult(dict.Values.ToList());
    }

    private static SourceFilePolicy CreateResourcePolicy(IEnumerable<JObject> configurations)
    {
        var security = configurations.Select(configuration => configuration["sourceSecurity"])
            .OfType<JObject>().LastOrDefault();
        var roots = security?["allowedFileRoots"]?.ToObject<string[]>();
        return new SourceFilePolicy(roots is { Length: > 0 }
            ? roots : [Directory.GetCurrentDirectory()]);
    }

    private List<Symbolizer> GetStyles(JArray section)
    {
        var styles = new List<Symbolizer>();
        if (section == null)
        {
            return styles;
        }

        // 逐项完成类型和静态属性校验，再按 JSON 顺序构建符号器。
        foreach (var token in section)
        {
            if (token is not JObject styleSection)
            {
                throw new ArgumentException("Style must be an object.");
            }

            var style = styleSection["type"]?.ToObject<string>();
            ValidateStyleProperties(styleSection, style);
            ValidateConstantProperties(styleSection, style, _resourcePolicy);
            var result = style switch
            {
                "fill" => GetFillStyle(styleSection),
                "line" => GetLineStyle(styleSection),
                "spriteLine" => GetSpriteLineStyle(styleSection),
                "spriteFill" => GetSpriteFillStyle(styleSection),
                "text" => GetTextStyle(styleSection),
                "symbol" => GetSymbolStyle(styleSection),
                "Raster" => GetRasterStyle(styleSection),
                _ => null
            };

            if (result == null)
            {
                throw new ArgumentException($"Unsupported style type '{style}'.");
            }

            styles.Add(result);
        }

        return styles;
    }

    private static VisibleLimit? ParseLegacyVisibleLimit(JObject source)
    {
        var min = source["minZoom"]?.Value<double>() ?? 0;
        var max = source["maxZoom"]?.Value<double>() ?? 0;
        var unit = ParseZoomUnit(source["zoomUnit"]?.ToString());
        if (min == 0 && max == 0)
            return null;
        var limit = new VisibleLimit((VisibleLimitUnits)unit, min == 0 ? null : min, max == 0 ? null : max);
        ModelValidation.ValidateVisibleLimit(limit, "visibleLimit");
        return limit;
    }

    private static ZoomUnits ParseZoomUnit(string value)
    {
        if (string.IsNullOrEmpty(value))
            return ZoomUnits.Scale;
        if (!Enum.TryParse<ZoomUnits>(value, true, out var unit) || !Enum.IsDefined(unit))
            throw new ArgumentException($"Unsupported zoom unit '{value}'.");
        return unit;
    }

    /// <summary>验证样式或 SLD 转换后已知的常量，动态表达式留待求值时处理。</summary>
    /// <param name="section">非空样式属性对象。</param>
    /// <param name="type">用于选择约束的样式类型；未知类型由调用方另行拒绝。</param>
    /// <exception cref="ArgumentNullException">样式属性对象为 null。</exception>
    /// <exception cref="ArgumentException">常量值或资源地址不合法。</exception>
    /// <exception cref="NotSupportedException">常量配置无法由当前渲染器表示。</exception>
    /// <exception cref="FileNotFoundException">引用的本地样式资源不存在。</exception>
    internal static void ValidateConstantProperties(JObject section, string type,
        SourceFilePolicy resourcePolicy = null, bool validateResource = true)
    {
        ArgumentNullException.ThrowIfNull(section);
        if (type is "spriteFill" or "spriteLine")
            throw new NotSupportedException("Sprite styles are not supported.");
        var pattern = section["pattern"]?.Value<string>();
        if (type is "fill" or "line" && !string.IsNullOrWhiteSpace(pattern) &&
            !StyleValueFactory.IsTemplate(pattern))
            throw new NotSupportedException($"Pattern for style type '{type}' is not supported.");
        if (type == "fill" && section["uri"] is { Type: not JTokenType.Null } uriToken &&
            !string.IsNullOrWhiteSpace(uriToken.Value<string>()) && string.IsNullOrWhiteSpace(pattern))
            throw new NotSupportedException("A fill URI requires a supported sprite pattern.");
        foreach (var name in new[] { "color", "backgroundColor", "radiusColor" })
        {
            var text = section[name]?.Value<string>();
            if (section[name] != null && section[name].Type != JTokenType.Null &&
                !StyleValueFactory.IsTemplate(text) && !StyleColorValidator.IsValid(text))
                throw new ArgumentException($"Invalid {name} '{text}'.");
        }
        foreach (var name in new[] { "opacity", "backgroundOpacity", "radiusOpacity" })
        {
            var token = section[name];
            if (token == null || token.Type == JTokenType.Null ||
                token.Type == JTokenType.String && StyleValueFactory.IsTemplate(token.Value<string>()))
                continue;
            var value = token.Value<float>();
            if (!float.IsFinite(value) || value < 0 || value > 1)
                throw new ArgumentOutOfRangeException(name, "Opacity must be between 0 and 1.");
        }
        var dimensionName = type == "line" ? "width" : type is "text" or "symbol" ? "size" : null;
        var dimension = dimensionName == null ? null : section[dimensionName];
        if (dimension != null && dimension.Type != JTokenType.Null &&
            !(dimension.Type == JTokenType.String && StyleValueFactory.IsTemplate(dimension.Value<string>())))
        {
            var value = dimension.Value<double>();
            if (!double.IsFinite(value) || (dimensionName == "width" ? value < 0 : value <= 0))
                throw new ArgumentOutOfRangeException(dimensionName,
                    dimensionName == "width" ? "Line width must be non-negative." : "Style size must be positive.");
        }
        if (type is "line" or "spriteLine")
        {
            foreach (var (name, isCap) in new[] { ("lineCap", true), ("lineJoin", false) })
            {
                var text = section[name]?.Value<string>();
                if (!string.IsNullOrEmpty(text) && !StyleValueFactory.IsTemplate(text) &&
                    !(isCap
                        ? StyleResourceValidator.IsValidLineCap(text)
                        : StyleResourceValidator.IsValidLineJoin(text)))
                    throw new NotSupportedException($"Unsupported {name} '{text}'.");
            }
            foreach (var name in new[] { "gapWidth", "offset", "gradient" })
            {
                var token = section[name];
                if (token != null && token.Type != JTokenType.Null &&
                    !(token.Type == JTokenType.String && StyleValueFactory.IsTemplate(token.Value<string>())) &&
                    token.Value<float>() != 0)
                    throw new NotSupportedException($"Line {name} is not supported.");
            }
            if (section["dashArray"] is JArray dash)
            {
                var values = dash.ToObject<float[]>();
                if (values.Length > 0 && (values.Length % 2 != 0 || values.Any(x => !float.IsFinite(x) || x <= 0)))
                    throw new ArgumentException("Line dash array must contain an even number of positive finite values.");
            }
        }
        if (section["translate"] is JArray translation && translation.Any(x => x.Value<double>() != 0))
            throw new NotSupportedException($"Translation for style type '{type}' is not supported.");
        if (type == "text")
        {
            var align = section["align"]?.Value<string>();
            if (!string.IsNullOrEmpty(align) && !StyleValueFactory.IsTemplate(align) &&
                !StyleResourceValidator.IsValidTextAlign(align))
                throw new NotSupportedException($"Unsupported text alignment '{align}'.");
            foreach (var name in new[] { "weight", "style", "radiusColor" })
            {
                var text = section[name]?.Value<string>();
                if (!string.IsNullOrEmpty(text) && !StyleValueFactory.IsTemplate(text))
                    throw new NotSupportedException($"Text {name} is not supported.");
            }
            var radius = section["radius"];
            if (radius != null && radius.Type != JTokenType.Null &&
                !(radius.Type == JTokenType.String && StyleValueFactory.IsTemplate(radius.Value<string>())) &&
                radius.Value<float>() != 0)
                throw new NotSupportedException("Text radius is not supported.");
            if (section["radiusOpacity"] is { Type: not JTokenType.Null } radiusOpacity &&
                !(radiusOpacity.Type == JTokenType.String && StyleValueFactory.IsTemplate(radiusOpacity.Value<string>())))
                throw new NotSupportedException("Text radiusOpacity is not supported.");
        }
        if (type == "Raster")
        {
            foreach (var (name, neutral) in new[] { ("hueRotate", 0f), ("brightnessMin", 0f),
                         ("brightnessMax", 1f), ("saturation", 0f), ("contrast", 0f) })
            {
                var token = section[name];
                if (token != null && token.Type != JTokenType.Null &&
                    !(token.Type == JTokenType.String && StyleValueFactory.IsTemplate(token.Value<string>())) &&
                    token.Value<float>() != neutral)
                    throw new NotSupportedException($"Raster {name} is not supported.");
            }
        }
        var resourceName = type == "fill" ? "resource" : type == "symbol" ? "uri" : null;
        var resource = resourceName == null ? null : section[resourceName]?.Value<string>();
        if (validateResource && !string.IsNullOrWhiteSpace(resource) && !StyleValueFactory.IsTemplate(resource))
        {
            if (!Uri.TryCreate(resource, UriKind.Absolute, out var uri))
                throw new ArgumentException("Invalid resource URI.");
            if (uri.Scheme == Uri.UriSchemeFile)
            {
                var path = uri.GetPath();
                if (resourcePolicy != null)
                    path = resourcePolicy.Validate(path);
                if (!File.Exists(path))
                    throw new FileNotFoundException("Style image not found.");
                if (!StyleResourceValidator.IsValidImageFile(path))
                    throw new ArgumentException("Cannot decode style image.");
            }
            else if (type != "fill" || uri.Scheme != "shape" || uri.Host != "times")
                throw new NotSupportedException("Unsupported resource URI scheme.");
        }
    }

    internal static void ValidateStyleProperties(JObject section, string type)
    {
        var unsupported = FindUnsupportedStyleProperty(section, type);
        if (unsupported != null)
            throw new NotSupportedException($"Unsupported property '{unsupported.Name}' for style type '{type}'.");
    }

    internal static JProperty FindUnsupportedStyleProperty(JObject section, string type)
    {
        var specific = type switch
        {
            "fill" => "opacity color antialias translate translateAnchor pattern resource uri",
            "spriteFill" => "opacity color translate translateAnchor pattern uri",
            "line" => "opacity width color dashArray dashOffset lineJoin lineCap translate translateAnchor gapWidth offset blur gradient pattern",
            "spriteLine" => "opacity width color dashArray dashOffset lineJoin lineCap translate translateAnchor gapWidth offset blur gradient pattern uri",
            "text" => "property label align color opacity backgroundColor backgroundOpacity radius radiusColor radiusOpacity style font size weight rotate transform offset outlineSize",
            "symbol" => "size uri",
            "Raster" => "opacity hueRotate brightnessMin brightnessMax saturation contrast",
            _ => ""
        };
        var allowed = new HashSet<string>(
            ("type minZoom maxZoom zoomUnit filter geometryApplicability " + specific)
                .Split(' ', StringSplitOptions.RemoveEmptyEntries),
            StringComparer.Ordinal);
        return section.Properties().FirstOrDefault(property => !allowed.Contains(property.Name));
    }

    private static GeometryApplicability? ParseGeometryApplicability(JToken token)
    {
        if (token == null || token.Type == JTokenType.Null)
            return null;

        var names = token.Type switch
        {
            JTokenType.String => token.Value<string>()?
                .Split([',', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            JTokenType.Array => token.Values<string>().ToArray(),
            _ => throw new ArgumentException("geometryApplicability must be a string or an array of strings.")
        };
        if (names == null || names.Length == 0)
            throw new ArgumentException("geometryApplicability must contain at least one geometry category.");

        var result = (GeometryApplicability)0;
        foreach (var name in names)
        {
            if (!Enum.TryParse<GeometryApplicability>(name, true, out var value) ||
                !Enum.IsDefined(value))
                throw new ArgumentException($"Unsupported geometry applicability '{name}'.");
            result |= value;
        }

        return result;
    }

    private Symbolizer GetSymbolStyle(JObject section)
    {
        return new MarkerSymbolizer
        {
            GeometryApplicability = ParseGeometryApplicability(section["geometryApplicability"]),
            Filter = section.GetFilterExpression(),
            VisibleLimit = ParseLegacyVisibleLimit(section),
            Size = section.GetExpression<int?>("size"),
            Uri = section.GetExpression<string>("uri")
        };
    }

    private Symbolizer GetRasterStyle(JObject section)
    {
        return new RasterSymbolizer
        {
            GeometryApplicability = ParseGeometryApplicability(section["geometryApplicability"]),
            Filter = section.GetFilterExpression(),
            VisibleLimit = ParseLegacyVisibleLimit(section),
            Opacity = section.GetExpression<float?>("opacity"),
            HueRotate = section.GetExpression<float?>("hueRotate"),
            BrightnessMin = section.GetExpression<float?>("brightnessMin"),
            BrightnessMax = section.GetExpression<float?>("brightnessMax"),
            Saturation = section.GetExpression<float?>("saturation"),
            Contrast = section.GetExpression<float?>("contrast")
        };
    }

    private Symbolizer GetLineStyle(JObject section)
    {
        var opacityFunc = section.GetExpression<float?>("opacity");
        var widthFunc = section.GetExpression<int?>("width");
        var style = new LineSymbolizer
        {
            GeometryApplicability = ParseGeometryApplicability(section["geometryApplicability"]),
            Filter = section.GetFilterExpression(),
            VisibleLimit = ParseLegacyVisibleLimit(section),
            Opacity = opacityFunc,
            Width = widthFunc,
            Color = section.GetExpression<string>("color"),
            DashArray = section.GetExpression<float[]>("dashArray"),
            DashOffset = section.GetExpression<float?>("dashOffset"),
            LineJoin = section.GetExpression<string>("lineJoin"),
            LineCap = section.GetExpression<string>("lineCap"),
            Translate = section.GetExpression<double[]>("translate"),
            TranslateAnchor = section.GetExpression<TranslateAnchor>("translateAnchor"),
            GapWidth = section.GetExpression<int?>("gapWidth"),
            Offset = section.GetExpression<int?>("offset"),
            Blur = section.GetExpression<int?>("blur"),
            Gradient = section.GetExpression<int?>("gradient"),
            Pattern = section.GetExpression<string>("pattern")
        };
        return style;
    }

    private Symbolizer GetSpriteFillStyle(JObject section)
    {
        return new SpriteFillSymbolizer
        {
            GeometryApplicability = ParseGeometryApplicability(section["geometryApplicability"]),
            Filter = section.GetFilterExpression(),
            VisibleLimit = ParseLegacyVisibleLimit(section),
            Opacity = section.GetExpression<float?>("opacity"),
            Color = section.GetExpression<string>("color"),
            Translate = section.GetExpression<double[]>("translate"),
            TranslateAnchor = section.GetExpression<TranslateAnchor?>("translateAnchor"),
            Pattern = section.GetExpression<string>("pattern"),
            Uri = section.GetExpression<string>("uri")
        };
    }

    private Symbolizer GetSpriteLineStyle(JObject section)
    {
        return new SpriteLineSymbolizer
        {
            GeometryApplicability = ParseGeometryApplicability(section["geometryApplicability"]),
            Filter = section.GetFilterExpression(),
            VisibleLimit = ParseLegacyVisibleLimit(section),
            Opacity = section.GetExpression<float?>("opacity"),
            Width = section.GetExpression<int?>("width"),
            Color = section.GetExpression<string>("color"),
            DashArray = section.GetExpression<float[]>("dashArray"),
            DashOffset = section.GetExpression<float?>("dashOffset"),
            LineJoin = section.GetExpression<string>("lineJoin"),
            LineCap = section.GetExpression<string>("lineCap"),
            Translate = section.GetExpression<double[]>("translate"),
            TranslateAnchor = section.GetExpression<TranslateAnchor>("translateAnchor"),
            GapWidth = section.GetExpression<int?>("gapWidth"),
            Offset = section.GetExpression<int?>("offset"),
            Blur = section.GetExpression<int?>("blur"),
            Gradient = section.GetExpression<int?>("gradient"),
            Pattern = section.GetExpression<string>("pattern"),
            Uri = section.GetExpression<string>("uri")
        };
    }

    private Symbolizer GetTextStyle(JObject section)
    {
        var label = section["property"] != null
            ? section.GetExpression<string>("property")
            : section.GetExpression<string>("label");

        var transform = section.GetExpression<TextTransform>("transform");
        return new TextSymbolizer
        {
            GeometryApplicability = ParseGeometryApplicability(section["geometryApplicability"]),
            Filter = section.GetFilterExpression(),
            VisibleLimit = ParseLegacyVisibleLimit(section),
            Label = label,
            Align = section.GetExpression<string>("align"),
            Color = section.GetExpression<string>("color"),
            Opacity = section.GetExpression<float?>("opacity"),
            BackgroundColor = section.GetExpression<string>("backgroundColor"),
            BackgroundOpacity = section.GetExpression<float?>("backgroundOpacity"),
            Radius = section.GetExpression<float?>("radius"),
            RadiusColor = section.GetExpression<string>("radiusColor"),
            RadiusOpacity = section.GetExpression<float?>("radiusOpacity"),
            Style = section.GetExpression<string>("style"),
            Font = section.GetExpression<List<string>>("font"),
            Size = section.GetExpression<int?>("size"),
            Weight = section.GetExpression<string>("weight"),
            Rotate = section.GetExpression<float?>("rotate"),
            Transform = transform,
            Offset = section.GetExpression<float[]>("offset"),
            OutlineSize = section.GetExpression<int?>("outlineSize")
        };
    }

    private Symbolizer GetFillStyle(JObject section)
    {
        var pattern = section["pattern"]?.ToObject<string>();
        var patternExpression = section.GetExpression<string>("pattern");

        var resource = section["resource"]?.ToObject<string>();
        var resourceExpression = section.GetExpression<string>("resource");

        if (!string.IsNullOrWhiteSpace(pattern))
        {
            return new SpriteFillSymbolizer
            {
                GeometryApplicability = ParseGeometryApplicability(section["geometryApplicability"]),
                Filter = section.GetFilterExpression(),
                VisibleLimit = ParseLegacyVisibleLimit(section),
                Opacity = section.GetExpression<float?>("opacity"),
                Antialias = section["antialias"]?.ToObject<bool>() ?? true,
                Color = section.GetExpression<string>("color"),
                Translate = section.GetExpression<double[]>("translate"),
                TranslateAnchor = section.GetExpression<TranslateAnchor?>("translateAnchor"),
                Pattern = patternExpression,
                Uri = section.GetExpression<string>("uri")
            };
        }
        if (!string.IsNullOrWhiteSpace(resource))
        {
            return new ResourceFillSymbolizer
            {
                GeometryApplicability = ParseGeometryApplicability(section["geometryApplicability"]),
                Filter = section.GetFilterExpression(),
                VisibleLimit = ParseLegacyVisibleLimit(section),
                Opacity = section.GetExpression<float?>("opacity"),
                Antialias = section["antialias"]?.ToObject<bool>() ?? true,
                Color = section.GetExpression<string>("color"),
                Translate = section.GetExpression<double[]>("translate"),
                TranslateAnchor = section.GetExpression<TranslateAnchor?>("translateAnchor"),
                Pattern = patternExpression,
                Uri = resourceExpression
            };
        }
        return new FillSymbolizer
        {
            GeometryApplicability = ParseGeometryApplicability(section["geometryApplicability"]),
            Filter = section.GetFilterExpression(),
            VisibleLimit = ParseLegacyVisibleLimit(section),
            Opacity = section.GetExpression<float?>("opacity"),
            Pattern = patternExpression,
            Antialias = section["antialias"]?.ToObject<bool>() ?? true,
            Color = section.GetExpression<string>("color"),
            Translate = section.GetExpression<double[]>("translate"),
            TranslateAnchor = section.GetExpression<TranslateAnchor?>("translateAnchor")
        };
    }
}
