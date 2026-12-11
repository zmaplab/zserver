using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using ZMap;
using ZMap.Model;
using ZMap.Source;
using ZMap.Style;
using ZServer.Secrets;
using ZServer.Store;

namespace ZServer.Model;

/// <summary>
/// 从新旧混合 JSON 配置构建候选配置模型。
/// </summary>
public sealed class ConfigurationModelStore
{
    private readonly SourceCatalogStore _sourceStore;
    private readonly IStyleRuleStore _styleStore;

    /// <summary>创建配置模型 Store。</summary>
    /// <param name="providers">显式注册的数据源 Provider。</param>
    /// <param name="secretResolver">连接密钥解析器。</param>
    public ConfigurationModelStore(IEnumerable<ISourceProvider> providers, ISecretResolver secretResolver)
    {
        _sourceStore = new SourceCatalogStore(providers, secretResolver);
        _styleStore = new StyleRuleStore();
    }

    /// <summary>
    /// 解析配置并构建候选模型。
    /// </summary>
    /// <param name="configurations">按优先顺序排列的 JSON 文档。</param>
    /// <param name="cancellationToken">候选构建取消信号。</param>
    /// <returns>完整候选模型；调用方负责释放其中的数据源目录。</returns>
    public async Task<ConfigurationModel> BuildAsync(IEnumerable<JObject> configurations,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configurations);
        var documents = NormalizeLegacyLayerSources(configurations.Where(x => x != null).ToList());
        var resources = ParseResourceGroups(documents);
        if (!resources.ContainsKey("default"))
        {
            resources = resources.Add("default", new ResourceGroupDefinition
            {
                Id = "default",
                Name = "default"
            });
        }
        var sources = await _sourceStore.BuildAsync(documents, cancellationToken);
        await _styleStore.RefreshAsync(documents);
        var rules = await _styleStore.GetAllAsync();
        var sheets = BuildStyleSheets(documents, rules);
        var layers = ParseLayers(documents, resources, sources, sheets);
        var groups = ParseGroups(documents, resources, layers);
        ValidateReferences(resources, sheets, layers, groups);
        return new ConfigurationModel(resources, sources, sheets, layers, groups);
    }

    private static List<JObject> NormalizeLegacyLayerSources(List<JObject> input)
    {
        var documents = input.Select(x => (JObject)x.DeepClone()).ToList();
        var referenced = new HashSet<string>(StringComparer.Ordinal);

        foreach (var document in documents)
        {
            if (document["layers"] is not JObject layers ||
                document["sources"] is not JObject sources)
            {
                continue;
            }

            foreach (var layer in layers.Properties())
            {
                if (layer.Value is not JObject definition)
                {
                    continue;
                }

                var sourceId = definition.Value<string>("source");
                if (string.IsNullOrWhiteSpace(sourceId))
                {
                    continue;
                }

                var sourceTable = definition.Value<string>("sourceTable");
                var sourceSrid = definition["sourceSRID"]?.Value<int?>();
                var sourceGeometry = definition.Value<string>("sourceGeometry");
                if (string.IsNullOrWhiteSpace(sourceTable) && !sourceSrid.HasValue &&
                    string.IsNullOrWhiteSpace(sourceGeometry))
                {
                    referenced.Add(sourceId);
                    continue;
                }

                if (sources[sourceId] is not JObject sourceDefinition)
                {
                    continue;
                }

                var overrideId = $"{layer.Name}__source";
                var overrideDefinition = (JObject)sourceDefinition.DeepClone();
                if (!string.IsNullOrWhiteSpace(sourceTable))
                {
                    overrideDefinition["tableOrView"] = sourceTable;
                }

                if (sourceSrid.HasValue)
                {
                    overrideDefinition["sourceSrid"] = sourceSrid.Value;
                }

                if (!string.IsNullOrWhiteSpace(sourceGeometry))
                {
                    overrideDefinition["geometryColumn"] = sourceGeometry;
                }

                sources[overrideId] = overrideDefinition;
                definition["source"] = overrideId;
                referenced.Add(overrideId);
            }
        }

        foreach (var document in documents)
        {
            if (document["sources"] is not JObject sources)
            {
                continue;
            }

            foreach (var source in sources.Properties().ToList())
            {
                if (!referenced.Contains(source.Name))
                {
                    source.Remove();
                }
            }
        }

        return documents;
    }

    private static ImmutableDictionary<string, ResourceGroupDefinition> ParseResourceGroups(
        IEnumerable<JObject> documents)
    {
        var result = ImmutableDictionary.CreateBuilder<string, ResourceGroupDefinition>(StringComparer.Ordinal);
        foreach (var document in documents)
        {
            if (document["resourceGroups"] is not JObject sections)
            {
                continue;
            }

            foreach (var property in sections.Properties())
            {
                if (property.Value is not JObject value || !result.TryAdd(property.Name,
                        new ResourceGroupDefinition
                        {
                            Id = property.Name,
                            Name = value.Value<string>("name") ?? property.Name,
                            Description = value.Value<string>("description")
                        }))
                {
                    throw new ModelValidationException($"resourceGroups.{property.Name}", "duplicate",
                        "resource group ids must be unique.");
                }
            }
        }

        return result.ToImmutable();
    }

    private static ImmutableDictionary<string, StyleSheet> BuildStyleSheets(
        IEnumerable<JObject> documents, IReadOnlyList<StyleRule> rules)
    {
        var ruleMap = rules.ToDictionary(x => x.Name, StringComparer.Ordinal);
        var result = ImmutableDictionary.CreateBuilder<string, StyleSheet>(StringComparer.Ordinal);
        foreach (var document in documents)
        {
            if (document["styleSheets"] is not JObject definitions)
            {
                continue;
            }

            foreach (var property in definitions.Properties())
            {
                if (property.Value is not JObject definition || definition["rules"] is not JArray ruleIds)
                {
                    throw new ModelValidationException($"styleSheets.{property.Name}.rules", "invalid",
                        "style sheet rules must be an array.");
                }

                var selected = new List<StyleRule>();
                foreach (var token in ruleIds)
                {
                    var id = token.Value<string>();
                    if (id == null || !ruleMap.TryGetValue(id, out var rule))
                    {
                        throw new ModelValidationException($"styleSheets.{property.Name}.rules", "reference",
                            $"style rule '{id}' does not exist.");
                    }

                    selected.Add(rule);
                }

                if (!result.TryAdd(property.Name, new StyleSheet(selected, property.Name,
                        definition.Value<string>("name"), definition.Value<string>("description"))))
                {
                    throw new ModelValidationException($"styleSheets.{property.Name}", "duplicate",
                        "style sheet ids must be unique.");
                }
            }
        }

        foreach (var document in documents)
        {
            if (document["layers"] is not JObject layers)
            {
                continue;
            }

            foreach (var layer in layers.Properties())
            {
                if (layer.Value is not JObject section || section["styleGroups"] is not JArray groupIds)
                {
                    continue;
                }

                var selected = new List<StyleRule>();
                foreach (var token in groupIds)
                {
                    var id = token.Value<string>();
                    if (id == null || !ruleMap.TryGetValue(id, out var rule))
                    {
                        throw new ModelValidationException($"layers.{layer.Name}.styleGroups", "reference",
                            $"style rule '{id}' does not exist.");
                    }

                    selected.Add(rule);
                }

                var sheetId = $"{layer.Name}-default";
                if (!result.TryAdd(sheetId, new StyleSheet(selected, sheetId, layer.Name, null)))
                {
                    throw new ModelValidationException($"layers.{layer.Name}.styleGroups", "duplicate",
                        $"style sheet '{sheetId}' is already defined.");
                }
            }
        }

        return result.ToImmutable();
    }

    private static ImmutableDictionary<string, LayerDefinition> ParseLayers(
        IEnumerable<JObject> documents,
        ImmutableDictionary<string, ResourceGroupDefinition> resources,
        SourceCatalog sources,
        ImmutableDictionary<string, StyleSheet> sheets)
    {
        var result = ImmutableDictionary.CreateBuilder<string, LayerDefinition>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var document in documents)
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

                var resourceGroupId = section.Value<string>("resourceGroup") ?? "default";
                var services = ParseServices(section["services"], $"layers.{property.Name}.services");
                var styleIds = ParseStyleIds(section, property.Name, sheets);
                var binding = ParseBinding(section, sourceId, property.Name);
                var definition = new LayerDefinition
                {
                    Id = property.Name,
                    Name = name,
                    ResourceGroupId = resourceGroupId,
                    DataBinding = binding,
                    AvailableStyles = styleIds,
                    DefaultStyleSheetId = styleIds.Length == 0 ? null :
                        section.Value<string>("defaultStyle") ?? styleIds[0],
                    Envelope = ParseExtent(section["extent"], $"layers.{property.Name}.extent"),
                    Services = services,
                    Enabled = section.Value<bool?>("enabled") ?? true
                };
                ModelValidation.ValidateLayer(definition);
                result.Add(property.Name, definition);
            }
        }

        return result.ToImmutable();
    }

    private static ImmutableDictionary<string, LayerGroupDefinition> ParseGroups(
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

                var ids = members.Select(x => x.Value<string>()).ToImmutableArray();
                if (ids.Any(x => x == null || !layers.ContainsKey(x)))
                {
                    throw new ModelValidationException($"layerGroups.{property.Name}.layers", "reference",
                        "layer group references an unknown layer.");
                }

                result.Add(property.Name, new LayerGroupDefinition
                {
                    Id = property.Name,
                    Name = section.Value<string>("name") ?? property.Name,
                    ResourceGroupId = section.Value<string>("resourceGroup"),
                    LayerIds = ids,
                    Services = ParseServices(section["services"], $"layerGroups.{property.Name}.services"),
                    Enabled = section.Value<bool?>("enabled") ?? true
                });
            }
        }

        return result.ToImmutable();
    }

    private static LayerDataBinding ParseBinding(JObject section, string sourceId, string path)
    {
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
        return new LayerDataBinding
        {
            SourceId = sourceId,
            DefinitionFilter = section.Value<string>("filter"),
            Fields = section["fields"]?.ToObject<string[]>()?.ToImmutableArray() ?? [],
            Buffers = buffers.ToImmutable(),
            QueryOptions = options
        };
    }

    private static ImmutableArray<string> ParseStyleIds(JObject section, string layerId,
        ImmutableDictionary<string, StyleSheet> sheets)
    {
        if (section["availableStyles"] is JArray available)
        {
            var ids = available.Select(x => x.Value<string>()).ToImmutableArray();
            if (ids.Any(x => x == null || !sheets.ContainsKey(x)))
            {
                throw new ModelValidationException($"layers.{layerId}.availableStyles", "reference",
                    "layer references an unknown style sheet.");
            }

            return ids;
        }

        if (section["styleGroups"] is JArray)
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
        var values = token?.ToObject<double[]>();
        if (values == null)
        {
            return null;
        }

        if (values.Length != 4)
        {
            throw new ModelValidationException(path, "invalid", "extent must contain four numbers.");
        }

        var extent = new ModelExtent(values[0], values[1], values[2], values[3]);
        if (!extent.IsValid)
        {
            throw new ModelValidationException(path, "invalid", "extent is invalid.");
        }

        return extent;
    }

    private static VisibleLimitUnits ParseVisibleUnits(string value)
    {
        return string.Equals(value, "matrix", StringComparison.OrdinalIgnoreCase)
            ? VisibleLimitUnits.Matrix
            : VisibleLimitUnits.Scale;
    }

    private static void ValidateReferences(
        ImmutableDictionary<string, ResourceGroupDefinition> resources,
        ImmutableDictionary<string, StyleSheet> sheets,
        ImmutableDictionary<string, LayerDefinition> layers,
        ImmutableDictionary<string, LayerGroupDefinition> groups)
    {
        foreach (var layer in layers.Values)
        {
            if (layer.ResourceGroupId != null && !resources.ContainsKey(layer.ResourceGroupId))
            {
                throw new ModelValidationException($"layers.{layer.Id}.resourceGroup", "reference",
                    "resource group does not exist.");
            }
        }

        foreach (var group in groups.Values)
        {
            if (group.ResourceGroupId != null && !resources.ContainsKey(group.ResourceGroupId))
            {
                throw new ModelValidationException($"layerGroups.{group.Id}.resourceGroup", "reference",
                    "resource group does not exist.");
            }
        }
    }
}
