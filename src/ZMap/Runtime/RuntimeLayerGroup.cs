using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using ZMap.Model;

namespace ZMap.Runtime;

/// <summary>
/// V2 不可变运行时图层组。
/// </summary>
public sealed class RuntimeLayerGroup
{
    /// <summary>从 Engine-facing 运行时图层组定义创建图层组。</summary>
    /// <param name="definition">运行时图层组定义；不得为 null。</param>
    /// <param name="layers">按配置顺序排列的成员图层。</param>
    public RuntimeLayerGroup(RuntimeLayerGroupDefinition definition, ImmutableArray<RuntimeLayer> layers)
    {
        ArgumentNullException.ThrowIfNull(definition);
        Layers = layers;
        Id = definition.Id;
        Name = definition.Name;
        ResourceGroup = definition.ResourceGroup;
        Services = definition.Services ?? ImmutableHashSet<ServiceType>.Empty;
        Enabled = definition.Enabled;
        Envelope = definition.Envelope ?? DeriveEnvelope(layers);
        CoordinateSystems = DeriveCoordinateSystems(layers);
        Opaque = definition.Opaque ?? false;
        VisibleLimit = definition.VisibleLimit;
        RequestName = string.IsNullOrWhiteSpace(ResourceGroup?.Name)
            ? Name
            : ResourceGroup.Name + ":" + Name;
        LayerGroupAuthorizationResourceId = string.IsNullOrWhiteSpace(definition.AuthorizationResourceId)
            ? RequestName : definition.AuthorizationResourceId;
    }

    /// <summary>兼容候选配置对象创建运行时图层组。</summary>
    /// <param name="definition">候选图层组定义。</param>
    /// <param name="resourceGroup">候选资源分组定义。</param>
    /// <param name="layers">成员图层。</param>
    public RuntimeLayerGroup(
        LayerGroupDefinition definition,
        ResourceGroupDefinition resourceGroup,
        ImmutableArray<RuntimeLayer> layers)
        : this(CreateDefinition(definition, resourceGroup), layers)
    {
    }

    /// <summary>组标识。</summary>
    public string Id { get; }

    /// <summary>组名称。</summary>
    public string Name { get; }

    /// <summary>运行时资源分组。</summary>
    public RuntimeResourceGroup ResourceGroup { get; }

    /// <summary>图层组独立授权身份。</summary>
    public string LayerGroupAuthorizationResourceId { get; }

    /// <summary>所属资源组的父级授权身份；无资源组时为空。</summary>
    public string ResourceGroupAuthorizationResourceId =>
        ResourceGroup == null ? null :
        (string.IsNullOrWhiteSpace(ResourceGroup.AuthorizationResourceId)
            ? ResourceGroup.Id : ResourceGroup.AuthorizationResourceId);

    /// <summary>按配置顺序排列的成员图层。</summary>
    public ImmutableArray<RuntimeLayer> Layers { get; }

    /// <summary>服务白名单。</summary>
    public ImmutableHashSet<ServiceType> Services { get; }

    /// <summary>组范围。</summary>
    public ModelExtent? Envelope { get; }

    /// <summary>成员坐标系交集。</summary>
    public ImmutableArray<int> CoordinateSystems { get; }

    /// <summary>是否声明不透明。</summary>
    public bool Opaque { get; }

    /// <summary>组可见范围。</summary>
    public VisibleLimit? VisibleLimit { get; }

    /// <summary>是否启用。</summary>
    public bool Enabled { get; }

    /// <summary>协议请求名称。</summary>
    public string RequestName { get; }

    /// <summary>协议是否允许发布该组。</summary>
    public bool IsPublishedFor(ServiceType service)
    {
        return Services.IsEmpty || Services.Contains(service);
    }

    private static RuntimeLayerGroupDefinition CreateDefinition(LayerGroupDefinition definition,
        ResourceGroupDefinition resourceGroup)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return new RuntimeLayerGroupDefinition(
            definition.Id,
            definition.Name,
            resourceGroup == null
                ? null
                : new RuntimeResourceGroup(resourceGroup.Id, resourceGroup.Name,
                    resourceGroup.AuthorizationResourceId, resourceGroup.Description),
            definition.AuthorizationResourceId,
            definition.LayerIds,
            definition.Services,
            definition.Envelope,
            definition.CoordinateSystems,
            definition.Opaque,
            definition.VisibleLimit,
            definition.Enabled);
    }

    private static ModelExtent? DeriveEnvelope(IEnumerable<RuntimeLayer> layers)
    {
        var extents = layers.Select(x => x.Envelope).Where(x => x.HasValue).Select(x => x.Value).ToList();
        if (extents.Count == 0)
        {
            return null;
        }

        return new ModelExtent(
            extents.Min(x => x.MinX),
            extents.Min(x => x.MinY),
            extents.Max(x => x.MaxX),
            extents.Max(x => x.MaxY));
    }

    private static ImmutableArray<int> DeriveCoordinateSystems(IEnumerable<RuntimeLayer> layers)
    {
        var values = layers.Where(x => x.SourceInfo.Srid.HasValue)
            .Select(x => x.SourceInfo.Srid.Value)
            .Distinct()
            .ToImmutableArray();
        return values;
    }
}
