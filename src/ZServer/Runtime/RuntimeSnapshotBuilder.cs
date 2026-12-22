using System;
using System.Collections.Immutable;
using System.Linq;
using ZMap;
using ZMap.Runtime;
using ZMap.Store;
using ZServer.Model;

namespace ZServer.Runtime;

/// <summary>
/// 从候选配置模型构建运行时 Layer/LayerGroup 图。
/// </summary>
public sealed class RuntimeSnapshotBuilder
{
    /// <summary>
    /// 构建不可变运行时快照。
    /// </summary>
    /// <param name="model">候选配置模型；不得为 null。</param>
    /// <param name="version">快照版本。</param>
    /// <param name="gridSets">与模型同一候选配置的网格集合；为空时使用默认网格。</param>
    /// <returns>运行时快照。</returns>
    public RuntimeSnapshot Build(ConfigurationModel model, long version, IGridSetStore gridSets = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        var layers = ImmutableDictionary.CreateBuilder<string, RuntimeLayer>(StringComparer.Ordinal);
        foreach (var definition in model.Layers.Values)
        {
            var sourceInfo = model.Sources.SourceInfos[definition.DataBinding.SourceId];
            var provider = model.Sources.GetProvider(definition.DataBinding.SourceId);
            var available = definition.AvailableStyles
                .Select(id => model.StyleSheets[id])
                .ToImmutableArray();
            var defaultStyle = string.IsNullOrWhiteSpace(definition.DefaultStyleSheetId)
                ? available.FirstOrDefault()
                : model.StyleSheets[definition.DefaultStyleSheetId];
            var resourceGroup = definition.UsesSyntheticResourceGroup || definition.ResourceGroupId == null
                ? null
                : model.ResourceGroups[definition.ResourceGroupId];
            layers.Add(definition.Id, new RuntimeLayer(definition, resourceGroup, definition.DataBinding,
                available, defaultStyle, model.Sources.Sources[definition.DataBinding.SourceId],
                model.Sources.CreateOpenContext(definition.DataBinding.SourceId), sourceInfo, provider));
        }

        var groups = ImmutableDictionary.CreateBuilder<string, RuntimeLayerGroup>(StringComparer.Ordinal);
        foreach (var definition in model.Groups.Values)
        {
            var members = definition.LayerIds.Select(id => layers[id]).ToImmutableArray();
            var resourceGroup = definition.ResourceGroupId == null
                ? null
                : model.ResourceGroups[definition.ResourceGroupId];
            groups.Add(definition.Id, new RuntimeLayerGroup(definition, resourceGroup, members));
        }

        return new RuntimeSnapshot(version, model, layers.ToImmutable(), groups.ToImmutable(), gridSets);
    }
}
