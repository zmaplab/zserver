using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using ZMap.Model;
using ZMap.Rendering;
using ZMap.Runtime;
using ZMap.TileGrid;

namespace ZMap.Engine.Runtime;

/// <summary>
/// 从 Engine-facing 不可变运行时定义构建 RuntimeSnapshot 图层图。
/// </summary>
public sealed class RuntimeSnapshotBuilder
{
    /// <summary>
    /// 构建不可变运行时快照。
    /// </summary>
    /// <param name="definition">运行时快照定义；不得为 null。</param>
    /// <param name="version">快照版本。</param>
    /// <param name="gridSets">可选的网格集合覆盖；为空时使用定义携带的网格，未携带时使用默认网格。</param>
    /// <param name="backend">所选渲染后端；提供时在发布前检查样式兼容性。</param>
    /// <param name="unavailableSources">候选构建期间隔离的数据源标识；为空表示完整快照。</param>
    /// <returns>运行时快照。</returns>
    /// <exception cref="ModelValidationException">样式与数据源或所选后端不兼容。</exception>
    public RuntimeSnapshot Build(RuntimeSnapshotDefinition definition, long version,
        IEnumerable<GridSet> gridSets = null, IImageRenderBackend backend = null,
        IEnumerable<string> unavailableSources = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var layers = ImmutableDictionary.CreateBuilder<string, RuntimeLayer>(StringComparer.Ordinal);
        foreach (RuntimeLayerDefinition layerDefinition in definition.Layers.Values)
        {
            ArgumentNullException.ThrowIfNull(layerDefinition);
            if (layerDefinition.Source?.Provider == null)
            {
                throw new ArgumentException("Runtime layer source binding is required.", nameof(definition));
            }

            var dataKind = layerDefinition.Source.DataKind;
            var defaultStyleApplicable = RuntimeStyleCompatibility.IsApplicable(dataKind,
                layerDefinition.DefaultStyle?.Sheet);
            var layer = new RuntimeLayer(layerDefinition, defaultStyleApplicable);
            if (backend != null)
            {
                foreach (var sheet in layerDefinition.AvailableStyles
                             .Select(style => style?.Sheet)
                             .Concat(layerDefinition.DefaultStyle?.Sheet == null
                                 ? Enumerable.Empty<ZMap.Style.StyleSheet>()
                                 : [layerDefinition.DefaultStyle.Sheet])
                             .Where(sheet => sheet != null)
                             .Distinct())
                {
                    if (!RuntimeStyleCompatibility.IsApplicable(layer, sheet))
                    {
                        throw new ModelValidationException($"layers.{layerDefinition.Id}.availableStyles",
                            "unsupported", "a style is incompatible with the source data kind.");
                    }

                    foreach (var symbolizer in sheet.Rules.SelectMany(rule => rule.Symbolizers))
                    {
                        if (!backend.SupportsSymbolizer(symbolizer))
                        {
                            throw new ModelValidationException($"layers.{layerDefinition.Id}.availableStyles",
                                "unsupported",
                                "a style contains a symbolizer unsupported by the selected backend.");
                        }

                        if (!backend.ValidateSymbolizer(symbolizer, definition.ResourcePolicy?.FilePolicy, out _))
                        {
                            throw new ModelValidationException($"layers.{layerDefinition.Id}.availableStyles",
                                "unsupported",
                                "a style contains a static effect unsupported by the selected backend.");
                        }
                    }
                }
            }

            layers.Add(layerDefinition.Id, layer);
        }

        var groups = ImmutableDictionary.CreateBuilder<string, RuntimeLayerGroup>(StringComparer.Ordinal);
        foreach (RuntimeLayerGroupDefinition groupDefinition in definition.Groups.Values)
        {
            ArgumentNullException.ThrowIfNull(groupDefinition);
            var members = groupDefinition.LayerIds.Select(id => layers[id]).ToImmutableArray();
            groups.Add(groupDefinition.Id, new RuntimeLayerGroup(groupDefinition, members));
        }

        var effectiveGridSets = gridSets ??
                                (definition.GridSets is { Count: > 0 } ? definition.GridSets : null);
        return new RuntimeSnapshot(version, definition, layers.ToImmutable(), groups.ToImmutable(),
            effectiveGridSets, unavailableSources);
    }
}
