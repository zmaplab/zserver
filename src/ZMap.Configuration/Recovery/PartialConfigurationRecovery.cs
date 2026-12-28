using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace ZMap.Configuration;

/// <summary>根据配置语义错误路径隔离可明确归属的失败数据源及依赖图层。</summary>
public static class PartialConfigurationRecovery
{
    /// <summary>从规范化配置的副本中移除失败源及依赖该源的完整图层组。</summary>
    /// <param name="configuration">当前规范化配置；不得为 null。</param>
    /// <param name="errorPath">配置校验错误路径。</param>
    /// <param name="sourceId">被隔离的源或图层覆盖标识。</param>
    /// <param name="reduced">移除失败源后重新规范化的配置视图；未识别错误时为 null。</param>
    /// <returns>成功识别并移除源级错误时为 true。</returns>
    public static bool TryExclude(NormalizedConfiguration configuration, string errorPath,
        out string sourceId, out NormalizedConfiguration reduced)
    {
        sourceId = null;
        reduced = null;
        if (configuration == null || string.IsNullOrWhiteSpace(errorPath)) return false;
        var documents = configuration.Documents.Select(document => (JObject)document.DeepClone()).ToList();
        var sources = documents.SelectMany(document =>
                (document["sources"] as JObject)?.Properties() ?? [])
            .Select(property => property.Name).Distinct(StringComparer.Ordinal)
            .OrderByDescending(name => name.Length).ToArray();
        var layers = documents.SelectMany(document =>
                (document["layers"] as JObject)?.Properties() ?? [])
            .Where(property => property.Value is JObject).ToArray();
        var source = sources.FirstOrDefault(name => Matches(errorPath, "sources", name));
        var layer = layers.OrderByDescending(property => property.Name.Length).FirstOrDefault(property =>
            Matches(errorPath, "layers", property.Name) &&
            IsSourceField(errorPath[($"layers.{property.Name}").Length..]));

        var removedLayers = new HashSet<string>(StringComparer.Ordinal);
        if (source != null)
        {
            sourceId = source;
            foreach (var document in documents)
                (document["sources"] as JObject)?.Property(source, StringComparison.Ordinal)?.Remove();
            foreach (var item in layers)
                if (string.Equals(((JObject)item.Value).Value<string>("source"), source, StringComparison.Ordinal))
                    removedLayers.Add(item.Name);
        }
        else if (layer != null)
        {
            sourceId = layer.Name + "__source";
            removedLayers.Add(layer.Name);
        }
        else
        {
            return false;
        }

        foreach (var document in documents)
        {
            if (document["layers"] is JObject layerSections)
                foreach (var name in removedLayers)
                    layerSections.Property(name, StringComparison.Ordinal)?.Remove();

            // 图层组要求所有成员可用；不发布缺少成员的组，避免返回残缺地图。
            if (document["layerGroups"] is JObject groups)
                foreach (var group in groups.Properties().ToArray())
                    if (group.Value is JObject groupDefinition && groupDefinition["layers"] is JArray members &&
                        members.Any(member => member.Type == JTokenType.String &&
                            removedLayers.Contains(member.Value<string>()?.Split(':')[^1] ?? "")))
                        group.Remove();
        }

        // 部分恢复后清理因图层移除而变成孤立的源，保持与完整规范化相同的数据源语义。
        var referencedSources = new HashSet<string>(StringComparer.Ordinal);
        foreach (var document in documents)
        {
            if (document["layers"] is not JObject layerSections) continue;
            foreach (var layerSection in layerSections.Properties())
            {
                if (layerSection.Value is not JObject definition) continue;
                var referenced = definition.Value<string>("source");
                if (!string.IsNullOrWhiteSpace(referenced)) referencedSources.Add(referenced);
            }
        }

        var remainingSources = new HashSet<string>(StringComparer.Ordinal);
        foreach (var document in documents)
        {
            if (document["sources"] is not JObject sourceSections) continue;
            foreach (var sourceSection in sourceSections.Properties().ToList())
            {
                if (!referencedSources.Contains(sourceSection.Name))
                {
                    sourceSection.Remove();
                    continue;
                }

                remainingSources.Add(sourceSection.Name);
            }
        }

        var reducedSources = configuration.Sources
            .Where(pair => remainingSources.Contains(pair.Key))
            .ToImmutableDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        reduced = configuration.WithReducedDocuments(documents, reducedSources);
        return true;
    }

    private static bool Matches(string path, string section, string id)
    {
        var prefix = $"{section}.{id}";
        return string.Equals(path, prefix, StringComparison.Ordinal) ||
               path.StartsWith(prefix + ".", StringComparison.Ordinal);
    }

    private static bool IsSourceField(string suffix) =>
        suffix.Length == 0 || suffix.StartsWith(".source", StringComparison.OrdinalIgnoreCase);
}
