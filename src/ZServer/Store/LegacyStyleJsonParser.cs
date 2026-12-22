using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json.Linq;
using SkiaSharp;
using ZMap;
using ZMap.Extensions;
using ZMap.Infrastructure;
using ZMap.Style;
using ZServer.Extensions;

namespace ZServer.Store;

/// <summary>将旧 JSON 样式配置校验并解析为 V2 规则，供新旧配置适配使用。</summary>
internal sealed class LegacyStyleJsonParser
{
    private readonly ILogger _logger = Log.CreateLogger<LegacyStyleJsonParser>();

    /// <summary>按文档顺序解析旧样式规则，遇到错误时不返回部分结果。</summary>
    /// <param name="configurations">非空配置文档列表，元素不得为 null。</param>
    /// <returns>按照配置顺序排列的 V2 规则。</returns>
    /// <exception cref="ArgumentNullException">配置文档列表或其中的文档为 null。</exception>
    /// <exception cref="ArgumentException">样式段格式错误。</exception>
    /// <exception cref="InvalidOperationException">样式规则解析或验证失败。</exception>
    internal Task<List<StyleRule>> ParseAsync(List<JObject> configurations)
    {
        ArgumentNullException.ThrowIfNull(configurations);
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
                    var minZoomToken = obj["minZoom"];
                    var maxZoomToken = obj["maxZoom"];
                    var zoomUnitValue = obj["zoomUnit"]?.ToString();
                    var filter = obj.GetFilterExpressionV2();
                    var zoomUnit = ParseZoomUnit(zoomUnitValue);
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
                        MinZoom = minZoomToken?.Value<float>() ?? 0,
                        MaxZoom = maxZoomToken?.Value<float>() ?? 20,
                        ZoomUnit = zoomUnit,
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
            ValidateConstantProperties(styleSection, style);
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

            var minZoomToken = styleSection["minZoom"];
            var maxZoomToken = styleSection["maxZoom"];
            var zoomUnitValue = styleSection["zoomUnit"]?.ToString();

            // 范围及过滤附着在各个符号器上，不能合并到规则级条件。
            result.Filter = styleSection.GetFilterExpressionV2();
            result.MinZoom = minZoomToken?.Value<float>() ?? 0;
            result.MaxZoom = maxZoomToken?.Value<float>() ?? 0;
            result.ZoomUnit = ParseZoomUnit(zoomUnitValue);
            styles.Add(result);
        }

        return styles;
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
    internal static void ValidateConstantProperties(JObject section, string type)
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
                !StyleValueFactory.IsTemplate(text) && !SKColor.TryParse(text, out _))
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
                        ? Enum.TryParse<SKStrokeCap>(text, true, out var cap) && Enum.IsDefined(cap)
                        : Enum.TryParse<SKStrokeJoin>(text, true, out var join) && Enum.IsDefined(join)))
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
                (!Enum.TryParse<SKTextAlign>(align, true, out var parsedAlign) || !Enum.IsDefined(parsedAlign)))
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
        if (!string.IsNullOrWhiteSpace(resource) && !StyleValueFactory.IsTemplate(resource))
        {
            if (!Uri.TryCreate(resource, UriKind.Absolute, out var uri))
                throw new ArgumentException($"Invalid resource URI '{resource}'.");
            if (uri.Scheme == Uri.UriSchemeFile)
            {
                var path = uri.GetPath();
                if (!File.Exists(path))
                    throw new FileNotFoundException("Style image not found.", path);
                using var bitmap = SKBitmap.Decode(path);
                if (bitmap == null)
                    throw new ArgumentException($"Cannot decode style image '{resource}'.");
            }
            else if (type != "fill" || uri.Scheme != "shape" || uri.Host != "times")
                throw new NotSupportedException($"Unsupported resource URI '{resource}'.");
        }
    }

    private static void ValidateStyleProperties(JObject section, string type)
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
            ("type minZoom maxZoom zoomUnit filter " + specific).Split(' ', StringSplitOptions.RemoveEmptyEntries),
            StringComparer.Ordinal);
        var unsupported = section.Properties().FirstOrDefault(property => !allowed.Contains(property.Name));
        if (unsupported != null)
            throw new NotSupportedException($"Unsupported property '{unsupported.Name}' for style type '{type}'.");
    }

    private Symbolizer GetSymbolStyle(JObject section)
    {
        return new MarkerSymbolizer
        {
            Size = section.GetExpressionV2<int?>("size"),
            Uri = section.GetExpressionV2<string>("uri")
        };
    }

    private Symbolizer GetRasterStyle(JObject section)
    {
        return new RasterSymbolizer
        {
            Opacity = section.GetExpressionV2<float?>("opacity"),
            HueRotate = section.GetExpressionV2<float?>("hueRotate"),
            BrightnessMin = section.GetExpressionV2<float?>("brightnessMin"),
            BrightnessMax = section.GetExpressionV2<float?>("brightnessMax"),
            Saturation = section.GetExpressionV2<float?>("saturation"),
            Contrast = section.GetExpressionV2<float?>("contrast")
        };
    }

    private Symbolizer GetLineStyle(JObject section)
    {
        var opacityFunc = section.GetExpressionV2<float?>("opacity");
        var widthFunc = section.GetExpressionV2<int?>("width");
        var style = new LineSymbolizer
        {
            Opacity = opacityFunc,
            Width = widthFunc,
            Color = section.GetExpressionV2<string>("color"),
            DashArray = section.GetExpressionV2<float[]>("dashArray"),
            DashOffset = section.GetExpressionV2<float?>("dashOffset"),
            LineJoin = section.GetExpressionV2<string>("lineJoin"),
            LineCap = section.GetExpressionV2<string>("lineCap"),
            Translate = section.GetExpressionV2<double[]>("translate"),
            TranslateAnchor = section.GetExpressionV2<TranslateAnchor>("translateAnchor"),
            GapWidth = section.GetExpressionV2<int?>("gapWidth"),
            Offset = section.GetExpressionV2<int?>("offset"),
            Blur = section.GetExpressionV2<int?>("blur"),
            Gradient = section.GetExpressionV2<int?>("gradient"),
            Pattern = section.GetExpressionV2<string>("pattern")
        };
        return style;
    }

    private Symbolizer GetSpriteFillStyle(JObject section)
    {
        return new SpriteFillSymbolizer
        {
            Opacity = section.GetExpressionV2<float?>("opacity"),
            Color = section.GetExpressionV2<string>("color"),
            Translate = section.GetExpressionV2<double[]>("translate"),
            TranslateAnchor = section.GetExpressionV2<TranslateAnchor?>("translateAnchor"),
            Pattern = section.GetExpressionV2<string>("pattern"),
            Uri = section.GetExpressionV2<string>("uri")
        };
    }

    private Symbolizer GetSpriteLineStyle(JObject section)
    {
        return new SpriteLineSymbolizer
        {
            Opacity = section.GetExpressionV2<float?>("opacity"),
            Width = section.GetExpressionV2<int?>("width"),
            Color = section.GetExpressionV2<string>("color"),
            DashArray = section.GetExpressionV2<float[]>("dashArray"),
            DashOffset = section.GetExpressionV2<float?>("dashOffset"),
            LineJoin = section.GetExpressionV2<string>("lineJoin"),
            LineCap = section.GetExpressionV2<string>("lineCap"),
            Translate = section.GetExpressionV2<double[]>("translate"),
            TranslateAnchor = section.GetExpressionV2<TranslateAnchor>("translateAnchor"),
            GapWidth = section.GetExpressionV2<int?>("gapWidth"),
            Offset = section.GetExpressionV2<int?>("offset"),
            Blur = section.GetExpressionV2<int?>("blur"),
            Gradient = section.GetExpressionV2<int?>("gradient"),
            Pattern = section.GetExpressionV2<string>("pattern"),
            Uri = section.GetExpressionV2<string>("uri")
        };
    }

    private Symbolizer GetTextStyle(JObject section)
    {
        var label = section["property"] != null
            ? section.GetExpressionV2<string>("property")
            : section.GetExpressionV2<string>("label");

        var transform = section.GetExpressionV2<TextTransform>("transform");
        return new TextSymbolizer
        {
            Label = label,
            Align = section.GetExpressionV2<string>("align"),
            Color = section.GetExpressionV2<string>("color"),
            Opacity = section.GetExpressionV2<float?>("opacity"),
            BackgroundColor = section.GetExpressionV2<string>("backgroundColor"),
            BackgroundOpacity = section.GetExpressionV2<float?>("backgroundOpacity"),
            Radius = section.GetExpressionV2<float?>("radius"),
            RadiusColor = section.GetExpressionV2<string>("radiusColor"),
            RadiusOpacity = section.GetExpressionV2<float?>("radiusOpacity"),
            Style = section.GetExpressionV2<string>("style"),
            Font = section.GetExpressionV2<List<string>>("font"),
            Size = section.GetExpressionV2<int?>("size"),
            Weight = section.GetExpressionV2<string>("weight"),
            Rotate = section.GetExpressionV2<float?>("rotate"),
            Transform = transform,
            Offset = section.GetExpressionV2<float[]>("offset"),
            OutlineSize = section.GetExpressionV2<int?>("outlineSize")
        };
    }

    private Symbolizer GetFillStyle(JObject section)
    {
        FillSymbolizer fillStyle;
        var pattern = section["pattern"]?.ToObject<string>();
        var patternExpression = section.GetExpressionV2<string>("pattern");

        var resource = section["resource"]?.ToObject<string>();
        var resourceExpression = section.GetExpressionV2<string>("resource");

        if (!string.IsNullOrWhiteSpace(pattern))
        {
            fillStyle = new SpriteFillSymbolizer
            {
                Pattern = patternExpression,
                Uri = section.GetExpressionV2<string>("uri")
            };
        }
        else if (!string.IsNullOrWhiteSpace(resource))
        {
            fillStyle = new ResourceFillSymbolizer
            {
                Uri = resourceExpression
            };
        }
        else
        {
            fillStyle = new FillSymbolizer();
        }

        var o = section.GetExpressionV2<float?>("opacity");
        fillStyle.Opacity = o;
        fillStyle.Pattern = section.GetExpressionV2<string>("pattern");
        fillStyle.Antialias = section["antialias"]?.ToObject<bool>() ?? true;
        fillStyle.Color = section.GetExpressionV2<string>("color");
        // symbol.OutlineColor = section.GetExpression<string>("outlineColor");
        fillStyle.Translate = section.GetExpressionV2<double[]>("translate");
        fillStyle.TranslateAnchor = section.GetExpressionV2<TranslateAnchor?>("translateAnchor");
        return fillStyle;
    }
}
