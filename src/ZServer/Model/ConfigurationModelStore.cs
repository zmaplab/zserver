using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ZMap;
using ZMap.Infrastructure;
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
    private readonly ImmutableArray<ISourceProvider> _providers;
    private int _buildStarted;

    /// <summary>创建配置模型 Store。</summary>
    /// <param name="providers">候选专用的数据源 Provider；构建开始后由候选或失败清理负责释放。</param>
    /// <param name="secretResolver">连接密钥解析器。</param>
    /// <param name="httpClientFactory">远端数据源使用的 HTTP 客户端工厂；本地数据源可为 null。</param>
    public ConfigurationModelStore(IEnumerable<ISourceProvider> providers, ISecretResolver secretResolver,
        IHttpClientFactory httpClientFactory = null)
    {
        ArgumentNullException.ThrowIfNull(providers);
        _providers = providers.ToImmutableArray();
        _sourceStore = new SourceCatalogStore(_providers, secretResolver, httpClientFactory);
        _styleStore = new StyleRuleStore();
    }

    /// <summary>
    /// 解析配置并构建候选模型。
    /// </summary>
    /// <param name="configurations">按优先顺序排列的 JSON 文档。</param>
    /// <param name="cancellationToken">候选构建取消信号。</param>
    /// <param name="sldFiles">与配置指纹对应的已捕获 SLD 文件；为 null 时不加载 SLD。</param>
    /// <returns>完整候选模型；调用方负责释放其中的数据源目录。</returns>
    /// <exception cref="ArgumentNullException">配置文档集合为 null。</exception>
    /// <exception cref="InvalidOperationException">同一构建器已开始构建候选。</exception>
    public async Task<ConfigurationModel> BuildAsync(IEnumerable<JObject> configurations,
        CancellationToken cancellationToken = default, IReadOnlyDictionary<string, byte[]> sldFiles = null)
    {
        ArgumentNullException.ThrowIfNull(configurations);
        if (Interlocked.Exchange(ref _buildStarted, 1) != 0)
        {
            throw new InvalidOperationException("A configuration model store can build only one candidate.");
        }
        SourceCatalog sources = null;
        try
        {
            var documents = NormalizeLegacyLayerSources(configurations.Where(x => x != null).ToList(),
                out var overridePaths);
            var resources = ParseResourceGroups(documents);
            if (!resources.ContainsKey("default"))
            {
                resources = resources.Add("default", new ResourceGroupDefinition
                {
                    Id = "default",
                    Name = "default"
                });
            }
            try { sources = await _sourceStore.BuildAsync(documents, cancellationToken); }
            catch (ModelValidationException exception) when (TryMapOverrideError(exception.Path, overridePaths, out var fieldPath))
            {
                throw new ModelValidationException(fieldPath, exception.Code,
                    "the source override is invalid, unsupported, or could not be validated.");
            }
            await _styleStore.RefreshAsync(documents);
            var rules = await _styleStore.GetAllAsync();
            cancellationToken.ThrowIfCancellationRequested();
            var sldRules = LegacySldParser.Parse(sldFiles ?? new Dictionary<string, byte[]>());
            var sheets = BuildStyleSheets(documents, rules, sources, sldRules, cancellationToken);
            var layers = ParseLayers(documents, resources, sources, sheets);
            var groups = ParseGroups(documents, resources, layers);
            ValidateReferences(resources, sheets, layers, groups);
            foreach (var layer in layers.Values)
            {
                var sourceProvider = sources.GetProvider(layer.DataBinding.SourceId);
                if (!sources.SourceInfos[layer.DataBinding.SourceId].Srid.HasValue)
                    throw new ModelValidationException($"sources.{layer.DataBinding.SourceId}.sourceSrid", "required",
                        "the source coordinate reference system is required for rendering.");
                if (!string.IsNullOrWhiteSpace(layer.DataBinding.QueryOptions.OrderBy) &&
                    !sourceProvider.SupportsOrderBy)
                    throw new ModelValidationException($"layers.{layer.Id}.orderBy", "unsupported",
                        "the source provider does not support ordered reads.");
                if (!string.IsNullOrWhiteSpace(layer.DataBinding.DefinitionFilter))
                {
                    if (!sourceProvider.SupportsRequestFilter)
                        throw new ModelValidationException($"layers.{layer.Id}.filter", "unsupported",
                            "the source provider does not support filtering.");
                    try { sourceProvider.ValidateRequestFilter(layer.DataBinding.DefinitionFilter); }
                    catch (Exception exception) when (exception is Newtonsoft.Json.JsonException or ArgumentException or NotSupportedException)
                    {
                        throw new ModelValidationException($"layers.{layer.Id}.filter", "invalid",
                            "the configured filter is invalid or unsupported.");
                    }
                }
            }
            ValidateLegacyFixedFilters(documents, sources, layers, cancellationToken);
            await ValidateTileReadersAsync(sources, layers.Values, cancellationToken);
            return new ConfigurationModel(resources, sources, sheets, layers, groups);
        }
        catch
        {
            if (sources != null)
            {
                ResourceDisposal.DisposeSafely(sources);
            }
            else
            {
                foreach (var provider in _providers.Distinct())
                {
                    ResourceDisposal.DisposeSafely(provider as IDisposable);
                }
            }
            throw;
        }
    }

    // 逐字段验证旧固定过滤，并再次验证组合结果；错误只返回字段路径和稳定原因。
    private static void ValidateLegacyFixedFilters(IEnumerable<JObject> documents, SourceCatalog sources,
        ImmutableDictionary<string, LayerDefinition> layers, CancellationToken cancellationToken)
    {
        foreach (var document in documents)
        {
            if (document["layers"] is not JObject sections) continue;
            foreach (var property in sections.Properties())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (property.Value is not JObject definition || !layers.TryGetValue(property.Name, out var layer) ||
                    string.IsNullOrWhiteSpace(layer.DataBinding.LegacyFixedFilter)) continue;
                var provider = sources.GetProvider(layer.DataBinding.SourceId);
                var info = sources.SourceInfos[layer.DataBinding.SourceId];
                string lastPath = $"layers.{property.Name}.definitionFilter";
                foreach (var field in new[] { "sourceWhere", "definitionFilter" })
                {
                    var sourceField = definition.Property(field, StringComparison.OrdinalIgnoreCase);
                    var token = sourceField?.Value;
                    if (token == null || token.Type == JTokenType.Null) continue;
                    lastPath = $"layers.{property.Name}.{sourceField.Name}";
                    if (!provider.SupportsLegacyFixedFilter)
                        throw new ModelValidationException(lastPath, "unsupported",
                            "the source provider cannot safely execute legacy fixed filtering.");
                    try { provider.ValidateLegacyFixedFilter(token.Value<string>(), info); }
                    catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
                    {
                        throw new ModelValidationException(lastPath, "invalid",
                            "the fixed filter is invalid, unsupported, or refers to unreadable fields.");
                    }
                }
                try { provider.ValidateLegacyFixedFilter(layer.DataBinding.LegacyFixedFilter, info); }
                catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
                {
                    throw new ModelValidationException(lastPath, "invalid",
                        "the combined fixed filters are invalid or unsupported.");
                }
            }
        }
    }

    // 提前验证请求渲染必需的网格与坐标系，避免候选发布后才发现无法定位源瓦片。
    private static async Task ValidateTileReadersAsync(SourceCatalog sources, IEnumerable<LayerDefinition> layers,
        CancellationToken cancellationToken)
    {
        foreach (var sourceId in layers.Select(layer => layer.DataBinding.SourceId).Distinct(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var provider = sources.GetProvider(sourceId);
            if (provider.DataKind != SourceDataKind.Tile) continue;
            var path = $"sources.{sourceId}";
            ISourceReader reader = null;
            try
            {
                var info = sources.SourceInfos[sourceId];
                reader = await provider.OpenAsync(sources.Sources[sourceId], info,
                    sources.CreateOpenContext(sourceId), cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (reader is not ISpatialTileReader spatial || spatial.GridSet == null)
                    throw new ModelValidationException($"{path}.provider", "unsupported",
                        "tile source must expose its source grid.");
                var grid = spatial.GridSet;
                var declaredCrs = info.Srid is { } srid ? CoordinateReferenceSystem.Get(srid) : null;
                if (declaredCrs == null ||
                    (spatial.CoordinateSystem != null && !spatial.CoordinateSystem.EqualParams(declaredCrs)))
                    throw new ModelValidationException($"{path}.sourceSrid", "invalid",
                        "tile source coordinate system must match a supported EPSG identifier.");
                if (grid.Extent == null || grid.Extent.IsNull ||
                    !double.IsFinite(grid.Extent.MinX) || !double.IsFinite(grid.Extent.MaxX) ||
                    !double.IsFinite(grid.Extent.MinY) || !double.IsFinite(grid.Extent.MaxY) ||
                    grid.Extent.Width <= 0 || grid.Extent.Height <= 0 ||
                    grid.TileWidth <= 0 || grid.TileHeight <= 0 || grid.SRID != info.Srid ||
                    grid.GridLevels.Count == 0 || grid.ScaleDenominators.Count != grid.GridLevels.Count ||
                    grid.GridLevels.Any(entry => entry.Value == null ||
                        !string.Equals(entry.Key, entry.Value.Name, StringComparison.Ordinal) ||
                        entry.Value.NumTilesWidth <= 0 || entry.Value.NumTilesHeight <= 0 ||
                        !double.IsFinite(entry.Value.Resolution) || entry.Value.Resolution <= 0 ||
                        !double.IsFinite(entry.Value.ScaleDenominator) || entry.Value.ScaleDenominator <= 0 ||
                        !grid.ScaleDenominators.TryGetValue(entry.Value.ScaleDenominator, out var indexed) ||
                        !ReferenceEquals(indexed, entry.Value)))
                    throw new ModelValidationException($"{path}.gridSet", "invalid",
                        "tile source grid must contain an extent and usable matrix levels.");
            }
            catch (OperationCanceledException) { throw; }
            catch (ModelValidationException) { throw; }
            catch (Exception exception)
            {
                throw new ModelValidationException($"{path}.provider", "invalid",
                    $"tile source reader validation failed ({exception.GetType().Name}).");
            }
            finally
            {
                await ResourceDisposal.DisposeSafelyAsync(reader);
            }
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    private static List<JObject> NormalizeLegacyLayerSources(List<JObject> input,
        out Dictionary<string, (string Layer, string Source, Dictionary<string, string> Fields, JObject Original)> overridePaths)
    {
        overridePaths = new Dictionary<string, (string Layer, string Source, Dictionary<string, string> Fields, JObject Original)>(StringComparer.Ordinal);
        var documents = input.Select(x => (JObject)x.DeepClone()).ToList();
        var referenced = new HashSet<string>(StringComparer.Ordinal);
        var sourceSections = new Dictionary<string, JObject>(StringComparer.Ordinal);

        // 在任何文档应用图层覆盖前建立完整索引，确保跨文档引用和覆盖使用同一份定义。
        foreach (var document in documents)
        {
            if (document["sources"] is not JObject sources) continue;
            foreach (var source in sources.Properties())
            {
                if (!sourceSections.TryAdd(source.Name, sources))
                    throw new ModelValidationException($"sources.{source.Name}", "duplicate",
                        "source ids must be unique.");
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
                if (layer.Value is not JObject definition)
                {
                    continue;
                }
                // 旧 source 覆盖可能包含固定过滤或身份字段，不能在 V2 中静默丢弃。
                var sourceFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var field in definition.Properties())
                {
                    if (field.Name.StartsWith("source", StringComparison.OrdinalIgnoreCase) &&
                        !sourceFields.Add(field.Name))
                        throw new ModelValidationException($"layers.{layer.Name}.{field.Name}", "duplicate",
                            "source override names must not differ only by case.");
                    if (field.Name.StartsWith("source", StringComparison.OrdinalIgnoreCase) &&
                        !field.Name.Equals("source", StringComparison.OrdinalIgnoreCase) &&
                        !field.Name.Equals("sourceTable", StringComparison.OrdinalIgnoreCase) &&
                        !field.Name.Equals("sourceSRID", StringComparison.OrdinalIgnoreCase) &&
                        !field.Name.Equals("sourceGeometry", StringComparison.OrdinalIgnoreCase) &&
                        !field.Name.Equals("sourceId", StringComparison.OrdinalIgnoreCase) &&
                        !field.Name.Equals("sourceProperties", StringComparison.OrdinalIgnoreCase) &&
                        !field.Name.Equals("sourceWhere", StringComparison.OrdinalIgnoreCase))
                        throw new ModelValidationException($"layers.{layer.Name}.{field.Name}", "unsupported",
                            "this legacy field cannot yet be converted safely.");
                }

                var sourceId = definition.Value<string>("source");
                if (string.IsNullOrWhiteSpace(sourceId))
                {
                    continue;
                }

                var sourceTable = ReadLegacyString(definition, "sourceTable", $"layers.{layer.Name}.sourceTable", true);
                var sridProperty = definition.Property("sourceSRID", StringComparison.OrdinalIgnoreCase);
                int? sourceSrid = null;
                if (sridProperty?.Value.Type != null && sridProperty.Value.Type != JTokenType.Null)
                {
                    if (sridProperty.Value.Type != JTokenType.Integer ||
                        !int.TryParse(sridProperty.Value.ToString(), out var parsedSrid))
                        throw new ModelValidationException($"layers.{layer.Name}.{sridProperty.Name}", "invalid",
                            "source SRID must be an integer.");
                    sourceSrid = parsedSrid;
                }
                var sourceGeometry = ReadLegacyString(definition, "sourceGeometry", $"layers.{layer.Name}.sourceGeometry", true);
                var sourceIdColumn = ReadLegacyString(definition, "sourceId", $"layers.{layer.Name}.sourceId", true);
                var propertiesToken = definition.GetValue("sourceProperties", StringComparison.OrdinalIgnoreCase);
                if (propertiesToken != null && propertiesToken.Type != JTokenType.Null &&
                    (propertiesToken is not JArray properties || properties.Any(value => value.Type != JTokenType.String)))
                    throw new ModelValidationException($"layers.{layer.Name}.sourceProperties", "invalid",
                        "source properties must be a string array.");
                if (string.IsNullOrWhiteSpace(sourceTable) && !sourceSrid.HasValue &&
                    string.IsNullOrWhiteSpace(sourceGeometry) && sourceIdColumn == null &&
                    (propertiesToken == null || propertiesToken.Type == JTokenType.Null))
                {
                    referenced.Add(sourceId);
                    continue;
                }

                if (!sourceSections.TryGetValue(sourceId, out var sources) ||
                    sources[sourceId] is not JObject sourceDefinition)
                {
                    continue;
                }

                var overrideId = $"{layer.Name}__source";
                if (sourceSections.ContainsKey(overrideId))
                    throw new ModelValidationException($"layers.{layer.Name}.source", "duplicate",
                        "generated source override conflicts with an existing source.");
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
                if (sourceIdColumn != null) overrideDefinition["idColumn"] = sourceIdColumn;
                if (propertiesToken is JArray) overrideDefinition["properties"] = propertiesToken.DeepClone();

                sources[overrideId] = overrideDefinition;
                sourceSections.Add(overrideId, sources);
                var mappedFields = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var (sourceField, layerField) in new[]
                {
                    ("tableOrView", "sourceTable"), ("sourceSrid", "sourceSRID"),
                    ("geometryColumn", "sourceGeometry"), ("idColumn", "sourceId"),
                    ("properties", "sourceProperties")
                })
                {
                    var original = definition.Property(layerField, StringComparison.OrdinalIgnoreCase);
                    if (original != null) mappedFields[sourceField] = original.Name;
                }
                if (!mappedFields.ContainsKey("properties") && mappedFields.TryGetValue("idColumn", out var idField))
                    mappedFields["properties"] = idField;
                if (!mappedFields.ContainsKey("idColumn") && mappedFields.TryGetValue("properties", out var propertiesField))
                    mappedFields["idColumn"] = propertiesField;
                overridePaths.Add(overrideId, (layer.Name, sourceId, mappedFields, sourceDefinition));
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

    private static bool TryMapOverrideError(string path,
        Dictionary<string, (string Layer, string Source, Dictionary<string, string> Fields, JObject Original)> overrides,
        out string fieldPath)
    {
        foreach (var (id, info) in overrides.OrderByDescending(entry => entry.Key.Length))
        {
            var prefix = $"sources.{id}";
            if (!string.Equals(path, prefix, StringComparison.Ordinal) &&
                !path.StartsWith(prefix + ".", StringComparison.Ordinal)) continue;
            var suffix = path.Length == prefix.Length ? "" : path[(prefix.Length + 1)..];
            if (info.Fields.TryGetValue(suffix, out var original))
                fieldPath = $"layers.{info.Layer}.{original}";
            else if (suffix.Length != 0)
            {
                var alias = suffix switch
                {
                    "tableOrView" => "table",
                    "sourceSrid" => "srid",
                    "geometryColumn" => "geometry",
                    "idColumn" => "id",
                    _ => suffix
                };
                var originalField = info.Original.Property(suffix, StringComparison.OrdinalIgnoreCase) ??
                                    info.Original.Property(alias, StringComparison.OrdinalIgnoreCase);
                fieldPath = originalField == null ? $"layers.{info.Layer}.source" :
                    $"sources.{info.Source}.{originalField.Name}";
            }
            else fieldPath = $"layers.{info.Layer}.source";
            return true;
        }
        fieldPath = null;
        return false;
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
                            Name = property.Name,
                            UsesLegacyAuthorizationId = true,
                            LegacyAuthorizationId = value.Value<string>("id"),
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
        IEnumerable<JObject> documents, IReadOnlyList<StyleRule> rules, SourceCatalog sources,
        IReadOnlyDictionary<string, ParsedSld> sldRulesByName, CancellationToken cancellationToken)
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
                    if (token.Type != JTokenType.String || string.IsNullOrWhiteSpace(token.Value<string>()))
                        throw new ModelValidationException($"styleSheets.{property.Name}.rules", "invalid",
                            "style rule ids must be non-empty strings.");
                    var id = token.Value<string>();
                    cancellationToken.ThrowIfCancellationRequested();
                    var rule = id != null && ruleMap.TryGetValue(id, out var matched) ? matched : null;
                    var sldRules = id != null && sldRulesByName.TryGetValue(id, out var sld) ? sld : null;
                    if (rule == null && sldRules == null)
                    {
                        throw new ModelValidationException($"styleSheets.{property.Name}.rules", "reference",
                            $"style rule '{id}' does not exist.");
                    }
                    if (rule != null && sldRules != null)
                        throw new ModelValidationException($"styleSheets.{property.Name}.rules", "duplicate",
                            "style reference is ambiguous.");
                    if (rule != null) selected.Add(rule);
                    if (sldRules is { LayerName: not null } && sldRules.Rules.IsEmpty)
                        throw new ModelValidationException($"styleSheets.{property.Name}.rules", "unsupported",
                            "an empty SLD rule set cannot preserve its target layer.");
                    if (sldRules != null) selected.AddRange(sldRules.Rules);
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
                if (layer.Value is not JObject section)
                {
                    continue;
                }
                var groupsToken = section["styleGroups"];
                var explicitStyles = section["availableStyles"] != null || section["defaultStyle"] != null;
                if (groupsToken != null && groupsToken.Type != JTokenType.Null && groupsToken is not JArray)
                    throw new ModelValidationException($"layers.{layer.Name}.styleGroups", "invalid",
                        "legacy style groups must be an array or null.");
                if (explicitStyles)
                {
                    if (section["availableStyles"] != null && groupsToken is JArray { Count: > 0 })
                        throw new ModelValidationException($"layers.{layer.Name}.styleGroups", "invalid",
                            "legacy style groups cannot be combined with available styles.");
                    continue;
                }
                var groupIds = groupsToken as JArray ?? [];

                var selected = new List<StyleRule>();
                foreach (var token in groupIds)
                {
                    var id = token.Value<string>();
                    cancellationToken.ThrowIfCancellationRequested();
                    var rule = id != null && ruleMap.TryGetValue(id, out var matched) ? matched : null;
                    var sldRules = id != null && sldRulesByName.TryGetValue(id, out var sld) ? sld : null;
                    if (rule == null && sldRules == null)
                    {
                        throw new ModelValidationException($"layers.{layer.Name}.styleGroups", "reference",
                            $"style rule '{id}' does not exist.");
                    }
                    if (rule != null && sldRules != null)
                        throw new ModelValidationException($"layers.{layer.Name}.styleGroups", "duplicate",
                            "style reference is ambiguous.");
                    if (rule != null) selected.Add(rule);
                    if (sldRules is { LayerName: { } target } &&
                        !string.Equals(target, layer.Name, StringComparison.Ordinal) ||
                        sldRules != null && sldRules.Rules.Any(item => item.SldLayerName != null &&
                            !string.Equals(item.SldLayerName, layer.Name, StringComparison.Ordinal)))
                        throw new ModelValidationException($"layers.{layer.Name}.styleGroups", "invalid",
                            "SLD does not target the configured layer.");
                    if (sldRules != null) selected.AddRange(sldRules.Rules);
                }

                var sheetId = $"{layer.Name}-default";
                var sourceId = section.Value<string>("source");
                if (groupIds.Count == 0 && !explicitStyles && !string.IsNullOrWhiteSpace(sourceId) &&
                    sources.Sources.ContainsKey(sourceId) && sources.GetProvider(sourceId).DataKind == SourceDataKind.Tile)
                {
                    // 旧瓦片图层无样式时直接绘制影像；矢量和栅格图层则保持空样式。
                    selected.Add(new StyleRule
                    {
                        Id = $"{sheetId}-passthrough",
                        Name = $"{sheetId}-passthrough",
                        Symbolizers = [new RasterSymbolizer()]
                    });
                }
                if (!result.TryAdd(sheetId, new StyleSheet(selected, sheetId, layer.Name, null)))
                {
                    throw new ModelValidationException($"layers.{layer.Name}", "unsupported",
                        $"legacy default style '{sheetId}' conflicts with a separately defined style sheet.");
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
        var explicitSheetIds = documents
            .SelectMany(document => (document["styleSheets"] as JObject)?.Properties() ?? [])
            .Select(property => property.Name)
            .ToHashSet(StringComparer.Ordinal);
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
                var services = ParseServices(section["services"], $"layers.{property.Name}.services");
                var styleIds = ParseStyleIds(section, property.Name, sheets, explicitSheetIds);
                var binding = ParseBinding(section, sourceId, property.Name);
                var definition = new LayerDefinition
                {
                    Id = property.Name,
                    Name = name,
                    ResourceGroupId = resourceGroupId,
                    UsesSyntheticResourceGroup = configuredResourceGroup == null,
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
        var definitionFilter = ReadLegacyString(section, "definitionFilter",
            $"layers.{path}.definitionFilter", false);
        var legacyFixedFilter = sourceWhere == null ? definitionFilter : definitionFilter == null
            ? sourceWhere
            : sourceWhere + " AND " + definitionFilter;
        return new LayerDataBinding
        {
            SourceId = sourceId,
            DefinitionFilter = section.Value<string>("filter"),
            LegacyFixedFilter = legacyFixedFilter,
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
            foreach (var styleId in layer.AvailableStyles)
            {
                if (sheets[styleId].Rules.Any(rule => rule.SldLayerName != null &&
                        !string.Equals(rule.SldLayerName, layer.Name, StringComparison.Ordinal)))
                    throw new ModelValidationException($"layers.{layer.Id}.availableStyles", "invalid",
                        "SLD does not target the configured layer.");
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
