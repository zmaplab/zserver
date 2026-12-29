using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ZMap.Configuration.Migration;

/// <summary>不访问外部资源地将旧 JSON 配置转换为可编辑的 V2 配置。</summary>
public static class LegacyConfigurationConverter
{
    private static readonly string[] OverrideFields =
        ["sourceTable", "sourceSRID", "sourceGeometry", "sourceId", "sourceProperties"];

    /// <summary>转换一份配置文档，不修改输入或访问外部资源。</summary>
    /// <param name="input">配置根对象；不得为 null。</param>
    /// <returns>独立的 V2 配置对象。</returns>
    /// <exception cref="LegacyConfigurationConversionException">配置不合法或无法安全转换。</exception>
    public static JObject Convert(JObject input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var sources = ReadObject(input, "sources");
        var layers = ReadObject(input, "layers");
        var styles = ReadObject(input, "styleGroups");
        var sheets = ReadObject(input, "styleSheets");
        var groups = ReadObject(input, "layerGroups");
        ValidateStyles(styles);
        ValidateSheets(sheets);
        ValidateGroups(groups, layers);
        ValidateLayers(layers, sources, sheets, ReadObject(input, "connectionProfiles"));

        JObject result;
        try
        {
            result = LegacyLayerSourceNormalizer.Normalize([input], out _)[0];
        }
        catch (ZMap.Model.ModelValidationException exception)
        {
            var message = exception.Path.EndsWith(".sourceSRID", StringComparison.OrdinalIgnoreCase)
                ? "sourceSRID 必须是整数。"
                : "旧数据源覆盖无效或不受支持，请检查该字段及迁移目标。";
            throw new LegacyConfigurationConversionException(SafePath(exception.Path), message);
        }
        catch (Exception exception) when (exception is ArgumentException or JsonException or InvalidOperationException)
        {
            throw new LegacyConfigurationConversionException("layers", "旧数据源覆盖格式无效。");
        }

        // 运行时规范化会裁剪未引用源；导出时保留所有源，避免丢失用户资产。
        var outputSources = result["sources"] as JObject;
        if (sources != null && outputSources != null)
        {
            foreach (var source in sources.Properties())
                if (outputSources.Property(source.Name) == null)
                    outputSources.Add(source.Name, source.Value.DeepClone());
        }

        var outputLayers = result["layers"] as JObject;
        if (outputLayers == null) return result;
        var outputSheets = result["styleSheets"] as JObject;
        foreach (var property in outputLayers.Properties())
        {
            var layer = (JObject)property.Value;
            foreach (var field in OverrideFields)
                layer.Property(field, StringComparison.OrdinalIgnoreCase)?.Remove();

            if (layer["styleGroups"] is not JArray { Count: > 0 } ruleIds) continue;
            var sheetId = property.Name + "-default";
            outputSheets ??= new JObject();
            if (outputSheets.Property(sheetId, StringComparison.Ordinal) != null)
                throw Error($"layers.{property.Name}.styleGroups", "生成的默认样式 ID 已存在，请重命名冲突的样式表。");
            outputSheets.Add(sheetId, new JObject { ["rules"] = ruleIds.DeepClone() });
            layer["availableStyles"] = new JArray(sheetId);
            layer["defaultStyle"] = sheetId;
            layer.Remove("styleGroups");
        }

        if (outputSheets != null && !ReferenceEquals(result["styleSheets"], outputSheets))
            result["styleSheets"] = outputSheets;
        return result;
    }

    private static void ValidateLayers(JObject layers, JObject sources, JObject sheets, JObject profiles)
    {
        if (layers == null) return;
        foreach (var property in layers.Properties())
        {
            var path = $"layers.{property.Name}";
            if (property.Value is not JObject layer)
                throw Error(path, "图层必须是 JSON 对象。");
            var sourceId = layer["source"]?.Type == JTokenType.String ? layer.Value<string>("source") : null;
            if (string.IsNullOrWhiteSpace(sourceId) || sources?[sourceId] is not JObject source)
                throw Error(path + ".source", "数据源不存在，请检查 sources 中的引用。");
            if (sourceId == property.Name + "__source" &&
                OverrideFields.Any(field => layer.Property(field, StringComparison.OrdinalIgnoreCase)?.Value.Type
                    is not (null or JTokenType.Null)))
                throw Error(path + ".source", "图层引用的已生成数据源与旧覆盖字段冲突，请先将覆盖应用到数据源。");
            foreach (var field in new[] { "filter", "definitionFilter" })
                if (layer.Property(field, StringComparison.Ordinal) != null)
                    throw Error(path + "." + field, "图层配置不支持该字段；固定过滤使用 sourceWhere，请求过滤使用 Z_FILTER。");

            var fixedFilter = layer.GetValue("sourceWhere", StringComparison.OrdinalIgnoreCase);
            if (fixedFilter != null && fixedFilter.Type != JTokenType.Null &&
                (fixedFilter.Type != JTokenType.String || string.IsNullOrWhiteSpace(fixedFilter.Value<string>())))
                throw Error(path + ".sourceWhere", "固定过滤必须是非空字符串或 null。");
            var providerToken = source["provider"] ?? source["type"];
            if (providerToken != null && providerToken.Type is not (JTokenType.String or JTokenType.Null))
                throw Error("sources." + sourceId + ".provider", "数据源 provider 必须是字符串。");
            var provider = LegacyProviderNameNormalizer.Normalize(providerToken?.Value<string>());
            var profile = source["profile"] ?? source["connectionProfileId"];
            var hasDatabaseProfile = profile?.Type == JTokenType.String &&
                                     profiles?[profile.Value<string>()] is JObject;
            var isDatabase = provider == "postgis" || provider == null &&
                (source["connectionString"] != null || hasDatabaseProfile);
            var databaseOverride = OverrideFields.Where(x => x != "sourceSRID").FirstOrDefault(field =>
                layer.Property(field, StringComparison.OrdinalIgnoreCase)?.Value.Type is not (null or JTokenType.Null));
            if (databaseOverride != null && !isDatabase)
                throw Error(path + "." + databaseOverride, "该数据源不支持数据库表、几何列或字段覆盖，请删除此字段。");
            if (fixedFilter is { Type: not JTokenType.Null } &&
                provider is "shapefile" or "cog" or "gdal" or "wmts")
                throw Error(path + ".sourceWhere", "该数据源不支持固定过滤，请移除此字段或使用支持固定过滤的数据源。");
            if (layer.Property("sourceOverlapOperator", StringComparison.OrdinalIgnoreCase) != null)
                throw Error(path + ".sourceOverlapOperator",
                    "请删除此字段，并在对应数据源上配置 overlapOperator（&& 或 ST_Intersects）；不同算子需使用独立数据源。");
            if (layer["styleGroups"] is { Type: not JTokenType.Null } and not JArray)
                throw Error(path + ".styleGroups", "样式组必须是数组。");
            if (layer["styleGroups"] is JArray ids)
            {
                if (ids.Any(id => id.Type != JTokenType.String || string.IsNullOrWhiteSpace(id.Value<string>())))
                    throw Error(path + ".styleGroups", "样式组必须为非空字符串。");
                if (ids.Count > 0 && (layer["availableStyles"] != null || layer["defaultStyle"] != null))
                    throw Error(path + ".styleGroups", "旧样式组不能与 availableStyles 或 defaultStyle 同时配置。");
                if (ids.Count > 0 && sheets?.Property(property.Name + "-default") != null)
                    throw Error(path + ".styleGroups", "生成的默认样式 ID 已存在，请重命名冲突的样式表。");
            }
            if (layer["availableStyles"] is { } available)
            {
                if (available is not JArray { Count: > 0 } published ||
                    published.Any(id => id.Type != JTokenType.String ||
                                        string.IsNullOrWhiteSpace(id.Value<string>()) ||
                                        sheets?[id.Value<string>()] == null))
                    throw Error(path + ".availableStyles", "样式列表必须引用已存在的 styleSheets。");
                var defaultStyle = layer["defaultStyle"]?.Type == JTokenType.String
                    ? layer.Value<string>("defaultStyle") : null;
                if (string.IsNullOrWhiteSpace(defaultStyle) ||
                    !published.Any(id => id.Value<string>() == defaultStyle))
                    throw Error(path + ".defaultStyle", "默认样式必须属于 availableStyles。");
            }
            else if (layer["defaultStyle"] != null)
                throw Error(path + ".defaultStyle", "defaultStyle 必须与 availableStyles 一起配置。");
        }
    }

    private static void ValidateSheets(JObject sheets)
    {
        if (sheets == null) return;
        foreach (var property in sheets.Properties())
        {
            if (property.Value is not JObject sheet || sheet["rules"] is not JArray rules ||
                rules.Any(rule => rule.Type != JTokenType.String || string.IsNullOrWhiteSpace(rule.Value<string>())))
                throw Error($"styleSheets.{property.Name}.rules", "rules 必须是非空字符串组成的数组。");
        }
    }

    private static void ValidateStyles(JObject styles)
    {
        if (styles == null) return;
        foreach (var group in styles.Properties())
        {
            var path = $"styleGroups.{group.Name}";
            if (group.Value is not JObject value)
                throw Error(path, "样式组必须是 JSON 对象。");
            if (value["styles"] is { Type: not JTokenType.Null } and not JArray)
                throw Error(path + ".styles", "styles 必须是数组。");
            if (value["styles"] is not JArray list) continue;
            for (var index = 0; index < list.Count; index++)
            {
                if (list[index] is not JObject style || style["type"]?.Type != JTokenType.String)
                    throw Error($"{path}.styles[{index}].type", "必须指定受支持的样式类型。");
                var type = style.Value<string>("type");
                if (type is not ("fill" or "line" or "text" or "symbol" or "Raster"))
                    throw Error($"{path}.styles[{index}].type", "样式类型不受支持，请改用受支持的 V2 样式。");
                var unsupported = LegacyStyleJsonParser.FindUnsupportedStyleProperty(style, type);
                if (unsupported != null)
                    throw Error($"{path}.styles[{index}].{unsupported.Name}",
                        "该样式类型不支持此字段，请删除或按 V2 样式文档调整。");
                try
                {
                    LegacyStyleJsonParser.ValidateConstantProperties(style, type, validateResource: false);
                }
                catch (Exception exception) when (exception is ArgumentException or NotSupportedException or
                                                   FormatException or InvalidOperationException or OverflowException)
                {
                    var field = (exception as ArgumentException)?.ParamName;
                    throw Error($"{path}.styles[{index}]" + (string.IsNullOrEmpty(field) ? "" : "." + field),
                        "样式常量无效或效果不受支持，请检查该样式的 V2 配置。");
                }
            }
        }
    }

    private static void ValidateGroups(JObject groups, JObject layers)
    {
        if (groups == null) return;
        foreach (var property in groups.Properties())
        {
            var path = $"layerGroups.{property.Name}.layers";
            if (property.Value is not JObject group || group["layers"] is not JArray members)
                throw Error(path, "图层组成员必须是数组。");
            foreach (var member in members)
            {
                if (member.Type != JTokenType.String || string.IsNullOrWhiteSpace(member.Value<string>()))
                    throw Error(path, "图层组成员必须为非空字符串。");
                var parts = member.Value<string>().Split(':');
                if (parts.Length > 2 || layers?[parts[^1]] is not JObject)
                    throw Error(path, "图层组引用了不存在的图层，请检查成员名称。");
            }
        }
    }

    private static JObject ReadObject(JObject input, string name)
    {
        var token = input[name];
        if (token == null || token.Type == JTokenType.Null) return null;
        return token as JObject ?? throw Error(name, "该字段必须是 JSON 对象。");
    }

    private static LegacyConfigurationConversionException Error(string path, string message) =>
        new(SafePath(path), message);

    private static string SafePath(string path)
    {
        if (string.IsNullOrEmpty(path) || path.Length > 180 ||
            path.Any(c => !(char.IsLetterOrDigit(c) || c is '.' or '_' or '-' or '[' or ']')))
            return "配置字段";
        return path;
    }
}

/// <summary>表示旧配置静态转换时可安全返回给调用者的错误。</summary>
public sealed class LegacyConfigurationConversionException(string path, string message) : Exception(message)
{
    /// <summary>发生错误的配置字段路径。</summary>
    public string Path { get; } = path;
}
