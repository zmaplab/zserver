using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ZMap.Model;
using ZMap.Source;
using ZMap.Style;

namespace ZMap.Configuration.Builders;

/// <summary>解析图层、图层组、绑定、过滤、范围与可见范围配置。</summary>
internal static class LayerGraphModelBuilder
{
    internal static ImmutableDictionary<string, LayerDefinition> ParseLayers(
        IEnumerable<JObject> documents,
        ImmutableDictionary<string, ResourceGroupDefinition> resources,
        SourceCatalog sources,
        ImmutableDictionary<string, StyleSheet> sheets)
    {
        var result = ImmutableDictionary.CreateBuilder<string, LayerDefinition>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.Ordinal);
        var documentList = documents.ToList();
        var explicitSheetIds = documentList
            .SelectMany(document => (document["styleSheets"] as JObject)?.Properties() ?? [])
            .Select(property => property.Name)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var document in documentList)
        {
            if (document["layers"] is not JObject sections)
            {
                continue;
            }

            foreach (var property in sections.Properties())
            {
                if (property.Value is not JObject section)
                {
                    throw new ModelValidationException($"layers.{property.Name}", "invalid",
                        "layer must be an object.");
                }

                var name = section.Value<string>("name") ?? property.Name;
                if (!string.Equals(name, property.Name, StringComparison.Ordinal))
                    throw new ModelValidationException($"layers.{property.Name}.name", "unsupported",
                        "legacy layer name must match its configuration key.");
                if (!names.Add(name))
                {
                    throw new ModelValidationException($"layers.{property.Name}.name", "duplicate",
                        "layer names must be globally unique.");
                }

                var sourceId = section.Value<string>("source");
                if (string.IsNullOrWhiteSpace(sourceId) || !sources.Sources.ContainsKey(sourceId))
                {
                    throw new ModelValidationException($"layers.{property.Name}.source", "reference",
                        "source does not exist.");
                }

                var configuredResourceGroup = section.Value<string>("resourceGroup");
                var resourceGroupId = configuredResourceGroup ?? "default";
                var layerAuthorizationResourceId = section.Value<string>("authorizationResourceId") ??
                    section.Value<string>("authorizationId");
                layerAuthorizationResourceId ??= property.Name;
                var services = ParseServices(section["services"], $"layers.{property.Name}.services");
                var styleIds = ParseStyleIds(section, property.Name, sheets, explicitSheetIds);
                var binding = ParseBinding(section, sourceId, property.Name);
                var definition = new LayerDefinition
                {
                    Id = property.Name,
                    Name = name,
                    ResourceGroupId = resourceGroupId,
                    UsesSyntheticResourceGroup = configuredResourceGroup == null,
                    AuthorizationResourceId = layerAuthorizationResourceId,
                    DataBinding = binding,
                    AvailableStyles = styleIds,
                    DefaultStyleSheetId = styleIds.Length == 0 ? null :
                        section.Value<string>("defaultStyle") ?? styleIds[0],
                    Envelope = ParseExtent(section["extent"], $"layers.{property.Name}.extent"),
                    VisibleLimit = ParseVisibleLimit(section["visibleLimit"], $"layers.{property.Name}.visibleLimit"),
                    Services = services,
                    Enabled = section.Value<bool?>("enabled") ?? true
                };
                ModelValidation.ValidateLayer(definition);
                result.Add(property.Name, definition);
            }
        }

        return result.ToImmutable();
    }

    internal static ImmutableDictionary<string, LayerGroupDefinition> ParseGroups(
        IEnumerable<JObject> documents,
        ImmutableDictionary<string, ResourceGroupDefinition> resources,
        ImmutableDictionary<string, LayerDefinition> layers)
    {
        var result = ImmutableDictionary.CreateBuilder<string, LayerGroupDefinition>(StringComparer.Ordinal);
        foreach (var document in documents)
        {
            if (document["layerGroups"] is not JObject sections)
            {
                continue;
            }

            foreach (var property in sections.Properties())
            {
                if (property.Value is not JObject section || section["layers"] is not JArray members)
                {
                    throw new ModelValidationException($"layerGroups.{property.Name}.layers", "invalid",
                        "layer group members must be an array.");
                }

                var ids = ImmutableArray.CreateBuilder<string>();
                foreach (var member in members)
                {
                    var reference = member.Value<string>();
                    var parts = reference?.Split(':');
                    if (parts == null || parts.Length > 2 ||
                        !layers.TryGetValue(parts[^1], out var layer) ||
                        (parts.Length == 2 &&
                         (layer.UsesSyntheticResourceGroup ||
                          !resources.TryGetValue(layer.ResourceGroupId ?? "", out var resource) ||
                          !string.Equals(resource.Name, parts[0], StringComparison.Ordinal))))
                    {
                        throw new ModelValidationException($"layerGroups.{property.Name}.layers", "reference",
                            "layer group references an unknown layer.");
                    }
                    ids.Add(layer.Id);
                }

                result.Add(property.Name, new LayerGroupDefinition
                {
                    Id = property.Name,
                    Name = section.Value<string>("name") ?? property.Name,
                    ResourceGroupId = section.Value<string>("resourceGroup"),
                    AuthorizationResourceId = section.Value<string>("authorizationResourceId") ??
                        section.Value<string>("authorizationId") ?? property.Name,
                    LayerIds = ids.ToImmutable(),
                    Services = ParseServices(section["services"], $"layerGroups.{property.Name}.services"),
                    VisibleLimit = ParseVisibleLimit(section["visibleLimit"], $"layerGroups.{property.Name}.visibleLimit"),
                    Enabled = section.Value<bool?>("enabled") ?? true
                });
            }
        }

        return result.ToImmutable();
    }

    private static LayerDataBinding ParseBinding(JObject section, string sourceId, string path)
    {
        foreach (var field in new[] { "filter", "definitionFilter" })
        {
            if (section.Property(field, StringComparison.Ordinal) != null)
                throw new ModelValidationException($"layers.{path}.{field}", "unsupported",
                    "request filters must be supplied by the request interface.");
        }

        var buffers = ImmutableArray.CreateBuilder<BufferRule>();
        if (section["buffers"] is JArray bufferArray)
        {
            foreach (var token in bufferArray)
            {
                if (token is not JObject value)
                {
                    throw new ModelValidationException($"{path}.buffers", "invalid", "buffer must be an object.");
                }

                var units = ParseVisibleUnits(value.Value<string>("zoomUnit"));
                var limit = new VisibleLimit(units, value.Value<double?>("minZoom"),
                    value.Value<double?>("maxZoom"));
                buffers.Add(new BufferRule { VisibleLimit = limit, Size = value.Value<double?>("size") ?? 0 });
            }
        }

        var options = new QueryOptions
        {
            MaxFeatures = section["maxFeatures"]?.Value<int?>(),
            OrderBy = section.Value<string>("orderBy"),
            Timeout = section["timeout"]?.Value<double?>() is { } seconds
                ? TimeSpan.FromSeconds(seconds)
                : null
        };
        var sourceWhere = ReadLegacyString(section, "sourceWhere", $"layers.{path}.sourceWhere", true);
        return new LayerDataBinding
        {
            SourceId = sourceId,
            FixedFilter = sourceWhere,
            Fields = section["fields"]?.ToObject<string[]>()?.ToImmutableArray() ?? [],
            Buffers = buffers.ToImmutable(),
            QueryOptions = options
        };
    }

    private static string ReadLegacyString(JObject section, string field, string path, bool nullIsAbsent)
    {
        var property = section.Property(field, StringComparison.OrdinalIgnoreCase);
        var value = property?.Value;
        if (value == null || nullIsAbsent && value.Type == JTokenType.Null) return null;
        if (value.Type != JTokenType.String || string.IsNullOrWhiteSpace(value.Value<string>()))
            throw new ModelValidationException(path[..(path.LastIndexOf('.') + 1)] + property.Name,
                "invalid", "field must be a nonempty string.");
        return value.Value<string>();
    }

    private static ImmutableArray<string> ParseStyleIds(JObject section, string layerId,
        ImmutableDictionary<string, StyleSheet> sheets, IReadOnlySet<string> explicitSheetIds)
    {
        if (section["availableStyles"] is { } stylesToken && stylesToken is not JArray)
            throw new ModelValidationException($"layers.{layerId}.availableStyles", "invalid",
                "available styles must be an array.");
        if (section["defaultStyle"] != null && section["availableStyles"] == null)
            throw new ModelValidationException($"layers.{layerId}.defaultStyle", "invalid",
                "default style requires available styles.");
        if (section["availableStyles"] is JArray available)
        {
            if (section["styleGroups"] is JArray { Count: > 0 })
                throw new ModelValidationException($"layers.{layerId}.styleGroups", "invalid",
                    "legacy style groups cannot be combined with available styles.");
            if (available.Any(x => x.Type != JTokenType.String))
                throw new ModelValidationException($"layers.{layerId}.availableStyles", "invalid",
                    "available styles must contain string identifiers.");
            if (available.Count == 0)
                throw new ModelValidationException($"layers.{layerId}.availableStyles", "invalid",
                    "available styles must not be empty.");
            if (string.IsNullOrWhiteSpace(section.Value<string>("defaultStyle")))
                throw new ModelValidationException($"layers.{layerId}.defaultStyle", "invalid",
                    "an explicit default style is required.");
            var ids = available.Select(x => x.Value<string>()).ToImmutableArray();
            if (ids.Any(x => x == null || !explicitSheetIds.Contains(x) || !sheets.ContainsKey(x)))
            {
                throw new ModelValidationException($"layers.{layerId}.availableStyles", "reference",
                    "layer references an unknown style sheet.");
            }

            return ids;
        }

        if (section["styleGroups"] is JArray ||
            ((section["styleGroups"] == null || section["styleGroups"].Type == JTokenType.Null) &&
             section["availableStyles"] == null && section["defaultStyle"] == null))
        {
            return sheets.Keys.Where(x => x == $"{layerId}-default").ToImmutableArray();
        }

        return [];
    }

    private static ImmutableHashSet<ServiceType> ParseServices(JToken token, string path)
    {
        if (token == null || token.Type == JTokenType.Null)
        {
            return ImmutableHashSet<ServiceType>.Empty;
        }

        var values = token.ToObject<string[]>() ?? [];
        var builder = ImmutableHashSet.CreateBuilder<ServiceType>();
        foreach (var value in values)
        {
            if (!Enum.TryParse<ServiceType>(value, true, out var service) || !Enum.IsDefined(service))
            {
                throw new ModelValidationException(path, "invalid", $"service '{value}' is not supported.");
            }

            builder.Add(service);
        }

        return builder.ToImmutable();
    }

    private static ModelExtent? ParseExtent(JToken token, string path)
    {
        if (token == null || token.Type == JTokenType.Null)
        {
            return null;
        }
        if (token is JArray { Count: 0 })
        {
            // main 版本将空数组视为未指定范围，保持旧配置语义。
            return null;
        }

        double[] values;
        try
        {
            values = token.ToObject<double[]>();
        }
        catch (Exception exception) when (exception is JsonException or FormatException or OverflowException)
        {
            throw new ModelValidationException(path, "invalid", "extent must contain four numbers.");
        }

        if (values is not { Length: 4 })
        {
            throw new ModelValidationException(path, "invalid", "extent must contain four numbers.");
        }

        // 旧图层 JSON 沿用 NTS Envelope 的 minX、maxX、minY、maxY 顺序。
        var extent = new ModelExtent(values[0], values[2], values[1], values[3]);
        if (!extent.IsValid)
        {
            throw new ModelValidationException(path, "invalid", "extent is invalid.");
        }

        return extent;
    }

    // 缩放范围使用明确单位和半开区间；未知字段或非数字边界不能被静默忽略。
    private static VisibleLimit? ParseVisibleLimit(JToken token, string path)
    {
        if (token == null || token.Type == JTokenType.Null) return null;
        if (token is not JObject value)
            throw new ModelValidationException(path, "invalid", "visible limit must be an object.");
        foreach (var property in value.Properties())
        {
            if (property.Name is not ("units" or "min" or "max"))
                throw new ModelValidationException($"{path}.{property.Name}", "unsupported",
                    "visible limit field is not supported.");
        }
        if (value["units"] is { Type: not (JTokenType.String or JTokenType.Null) })
            throw new ModelValidationException($"{path}.units", "invalid", "visible limit units must be a string.");
        var unitsText = value.Value<string>("units") ?? "scale";
        var units = unitsText.ToLowerInvariant() switch
        {
            "scale" => VisibleLimitUnits.Scale,
            "matrix" => VisibleLimitUnits.Matrix,
            _ => throw new ModelValidationException($"{path}.units", "invalid", "visible limit units are not supported.")
        };
        foreach (var field in new[] { "min", "max" })
        {
            var bound = value[field];
            if (bound != null && bound.Type is not (JTokenType.Null or JTokenType.Integer or JTokenType.Float))
                throw new ModelValidationException($"{path}.{field}", "invalid", "visible limit bound must be numeric.");
        }
        var limit = new VisibleLimit(units, value["min"]?.Value<double?>(), value["max"]?.Value<double?>());
        ModelValidation.ValidateVisibleLimit(limit, path);
        return limit;
    }

    private static VisibleLimitUnits ParseVisibleUnits(string value)
    {
        return string.Equals(value, "matrix", StringComparison.OrdinalIgnoreCase)
            ? VisibleLimitUnits.Matrix
            : VisibleLimitUnits.Scale;
    }
}
