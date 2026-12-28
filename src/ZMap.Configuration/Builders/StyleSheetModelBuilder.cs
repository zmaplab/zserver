using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;
using ZMap.Configuration.Migration;
using ZMap.Model;
using ZMap.Source;
using ZMap.Style;

namespace ZMap.Configuration.Builders;

/// <summary>解析 StyleSheet 与旧 styleGroups，并生成样式迁移诊断。</summary>
internal static class StyleSheetModelBuilder
{
    internal static ImmutableDictionary<string, StyleSheet> Build(
        IEnumerable<JObject> documents, IReadOnlyList<StyleRule> rules, SourceCatalog sources,
        IReadOnlyDictionary<string, ParsedSld> sldRulesByName,
        ImmutableArray<StyleMigrationDiagnostic>.Builder diagnostics, CancellationToken cancellationToken)
    {
        var ruleMap = rules.ToDictionary(x => x.Name, StringComparer.Ordinal);
        var documentList = documents.ToList();
        var result = ImmutableDictionary.CreateBuilder<string, StyleSheet>(StringComparer.Ordinal);
        foreach (var document in documentList)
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
                    AddStyleMigrationDiagnostics(diagnostics, property.Name, id, rule, sldRules);
                }

                if (!result.TryAdd(property.Name, new StyleSheet(selected, property.Name,
                        definition.Value<string>("name"), definition.Value<string>("description"))))
                {
                    throw new ModelValidationException($"styleSheets.{property.Name}", "duplicate",
                        "style sheet ids must be unique.");
                }
            }
        }

        foreach (var document in documentList)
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
                var sheetId = $"{layer.Name}-default";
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
                    AddStyleMigrationDiagnostics(diagnostics, sheetId, id, rule, sldRules);
                }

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
                var singleLegacyRule = groupIds.Count == 1 && selected.Count == 1 &&
                    ruleMap.ContainsKey(groupIds[0].Value<string>()) ? selected[0] : null;
                var sheetName = singleLegacyRule?.Name ?? (groupIds.Count > 1 ? $"{layer.Name} merged styles" : layer.Name);
                var sheetDescription = singleLegacyRule?.Description ?? (groupIds.Count > 1
                    ? $"Merged legacy style groups for layer '{layer.Name}'." : null);
                if (!result.TryAdd(sheetId, new StyleSheet(selected, sheetId, sheetName, sheetDescription)))
                {
                    throw new ModelValidationException($"layers.{layer.Name}", "unsupported",
                        $"legacy default style '{sheetId}' conflicts with a separately defined style sheet.");
                }
            }
        }

        return result.ToImmutable();
    }

    // 保留每个引用的来源身份；SLD 的内部样式不应被误认为可独立请求的样式表。
    private static void AddStyleMigrationDiagnostics(
        ImmutableArray<StyleMigrationDiagnostic>.Builder diagnostics, string sheetId, string sourceId,
        StyleRule rule, ParsedSld sld)
    {
        if (rule != null)
            diagnostics.Add(new(sheetId, sourceId, "styleGroup", rule.Name, null, rule.Description));
        if (sld != null)
        {
            foreach (var identity in sld.Identities)
                diagnostics.Add(new(sheetId, sourceId, identity.Kind, identity.Name, identity.Title, identity.Description));
        }
    }
}
