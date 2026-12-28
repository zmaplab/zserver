using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using ZMap.Model;

namespace ZMap.Configuration.Migration;

/// <summary>将旧图层数据源覆盖规范化为独立逻辑数据集。</summary>
internal static class LegacyLayerSourceNormalizer
{
    internal static List<JObject> Normalize(List<JObject> input,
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
                    if (field.Name.Equals("sourceOverlapOperator", StringComparison.OrdinalIgnoreCase))
                    {
                        var legacySourceId = definition.Value<string>("source");
                        var targetSource = string.IsNullOrWhiteSpace(legacySourceId)
                            ? "sources.<sourceId>.overlapOperator"
                            : $"sources.{legacySourceId}.overlapOperator";
                        throw new ModelValidationException($"layers.{layer.Name}.{field.Name}", "migration",
                            $"legacy layer field '{field.Name}' is no longer supported. Remove it and configure " +
                            $"'{targetSource}' with '&&' or 'ST_Intersects'. If layers sharing one source need " +
                            "different operators, define a separate source with the desired overlapOperator.");
                    }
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

                // 规范化文档在再次规范化时保持幂等，避免测试替身或嵌套构建重复生成覆盖源。
                var existingOverrideId = $"{layer.Name}__source";
                if (string.Equals(sourceId, existingOverrideId, StringComparison.Ordinal) &&
                    sourceSections.TryGetValue(existingOverrideId, out var existingOverrideSection) &&
                    existingOverrideSection[existingOverrideId] is JObject)
                {
                    referenced.Add(sourceId);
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

    internal static bool TryMapOverrideError(string path,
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
}
