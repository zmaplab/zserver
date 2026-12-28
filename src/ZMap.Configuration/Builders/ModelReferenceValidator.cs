using System;
using System.Collections.Immutable;
using System.Linq;
using ZMap.Model;
using ZMap.Style;

namespace ZMap.Configuration.Builders;

/// <summary>验证候选配置图中的资源组、样式和 SLD 图层引用。</summary>
internal static class ModelReferenceValidator
{
    internal static void Validate(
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
