using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using ZMap.Configuration;
using ZMap.Engine.Runtime;
using ZMap.Rendering;
using ZMap.Runtime;
using ZMap.TileGrid;

namespace ZServer;

/// <summary>
/// 候选构建层适配器：把配置模型转换为 Engine-facing 不可变运行时契约。
/// </summary>
public static class RuntimeSnapshotDefinitionFactory
{
    /// <summary>从候选配置模型构建运行时快照定义。</summary>
    /// <param name="model">已校验候选配置模型；不得为 null。</param>
    /// <returns>不依赖配置字典和数据源目录的运行时定义。</returns>
    public static RuntimeSnapshotDefinition Create(ConfigurationModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var resourceGroups = model.ResourceGroups.ToImmutableDictionary(
            pair => pair.Key,
            pair => new RuntimeResourceGroup(pair.Value.Id, pair.Value.Name,
                pair.Value.AuthorizationResourceId, pair.Value.Description),
            StringComparer.Ordinal);
        var layers = ImmutableDictionary.CreateBuilder<string, RuntimeLayerDefinition>(StringComparer.Ordinal);
        foreach (var definition in model.Layers.Values)
        {
            var sourceId = definition.DataBinding.SourceId;
            if (!model.Sources.Sources.TryGetValue(sourceId, out var sourceDefinition) ||
                !model.Sources.SourceInfos.TryGetValue(sourceId, out var sourceInfo))
            {
                throw new KeyNotFoundException($"Source '{sourceId}' is missing from the candidate catalog.");
            }

            var provider = model.Sources.GetProvider(sourceId);
            var source = new RuntimeSourceBinding(sourceId, sourceDefinition,
                model.Sources.CreateOpenContext(sourceId), sourceInfo, provider);
            RuntimeResourceGroup resourceGroup = null;
            if (!definition.UsesSyntheticResourceGroup && definition.ResourceGroupId != null &&
                !resourceGroups.TryGetValue(definition.ResourceGroupId, out resourceGroup))
            {
                throw new KeyNotFoundException(
                    $"Resource group '{definition.ResourceGroupId}' does not exist.");
            }

            var availableStyles = definition.AvailableStyles.IsDefaultOrEmpty
                ? ImmutableArray<RuntimeStyle>.Empty
                : definition.AvailableStyles
                    .Select(id => new RuntimeStyle(model.StyleSheets[id]))
                    .ToImmutableArray();
            var defaultStyle = string.IsNullOrWhiteSpace(definition.DefaultStyleSheetId)
                ? availableStyles.FirstOrDefault()
                : new RuntimeStyle(model.StyleSheets[definition.DefaultStyleSheetId]);
            layers.Add(definition.Id, new RuntimeLayerDefinition(
                definition.Id,
                definition.Name,
                resourceGroup,
                definition.AuthorizationResourceId,
                definition.DataBinding,
                availableStyles,
                defaultStyle,
                definition.Envelope,
                definition.VisibleLimit,
                definition.Services,
                definition.Enabled,
                source));
        }

        var groups = ImmutableDictionary.CreateBuilder<string, RuntimeLayerGroupDefinition>(StringComparer.Ordinal);
        foreach (var definition in model.Groups.Values)
        {
            RuntimeResourceGroup resourceGroup = null;
            if (definition.ResourceGroupId != null &&
                !resourceGroups.TryGetValue(definition.ResourceGroupId, out resourceGroup))
            {
                throw new KeyNotFoundException(
                    $"Resource group '{definition.ResourceGroupId}' does not exist.");
            }

            groups.Add(definition.Id, new RuntimeLayerGroupDefinition(
                definition.Id,
                definition.Name,
                resourceGroup,
                definition.AuthorizationResourceId,
                definition.LayerIds,
                definition.Services,
                definition.Envelope,
                definition.CoordinateSystems,
                definition.Opaque,
                definition.VisibleLimit,
                definition.Enabled));
        }

        return new RuntimeSnapshotDefinition(
            layers.ToImmutable(),
            groups.ToImmutable(),
            new RuntimeResourcePolicy(model.StyleResourcePolicy),
            model.GridSets,
            [model.Sources]);
    }
}

/// <summary>为兼容既有候选模型调用提供 RuntimeSnapshotBuilder 转换入口。</summary>
public static class RuntimeSnapshotBuilderExtensions
{
    /// <summary>从候选配置模型构建运行时快照。</summary>
    /// <param name="builder">运行时快照构建器；不得为 null。</param>
    /// <param name="model">候选配置模型；不得为 null。</param>
    /// <param name="version">快照版本。</param>
    /// <param name="gridSets">可选网格集合覆盖。</param>
    /// <param name="backend">可选渲染后端能力校验器。</param>
    /// <param name="unavailableSources">候选期间隔离的数据源标识。</param>
    /// <returns>运行时快照。</returns>
    public static RuntimeSnapshot Build(this RuntimeSnapshotBuilder builder, ConfigurationModel model, long version,
        IEnumerable<GridSet> gridSets = null, IImageRenderBackend backend = null,
        IEnumerable<string> unavailableSources = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.Build(RuntimeSnapshotDefinitionFactory.Create(model), version, gridSets, backend,
            unavailableSources);
    }
}
