using System.Collections.Immutable;
using ZMap.Model;
using ZMap;

namespace ZMap.Runtime;

/// <summary>
/// V2 不可变运行时图层组。
/// </summary>
public sealed class RuntimeLayerGroup
{
    /// <summary>创建运行时图层组。</summary>
    public RuntimeLayerGroup(
        LayerGroupDefinition definition,
        ResourceGroupDefinition resourceGroup,
        ImmutableArray<RuntimeLayer> layers)
    {
        ArgumentNullException.ThrowIfNull(definition);
        Layers = layers;
        Id = definition.Id;
        Name = definition.Name;
        ResourceGroup = resourceGroup;
        Services = definition.Services;
        Enabled = definition.Enabled;
        Envelope = definition.Envelope ?? DeriveEnvelope(layers);
        CoordinateSystems = DeriveCoordinateSystems(layers);
        Queryable = definition.Queryable ?? layers.Any(x => x.Enabled && x.Queryable);
        Opaque = definition.Opaque ?? false;
        VisibleLimit = definition.VisibleLimit;
        RequestName = string.IsNullOrWhiteSpace(resourceGroup?.Name)
            ? Name
            : resourceGroup.Name + ":" + Name;
    }

    /// <summary>组标识。</summary>
    public string Id { get; }

    /// <summary>组名称。</summary>
    public string Name { get; }

    /// <summary>资源组定义。</summary>
    public ResourceGroupDefinition ResourceGroup { get; }

    /// <summary>按配置顺序排列的成员图层。</summary>
    public ImmutableArray<RuntimeLayer> Layers { get; }

    /// <summary>服务白名单。</summary>
    public ImmutableHashSet<ServiceType> Services { get; }

    /// <summary>组范围。</summary>
    public ModelExtent? Envelope { get; }

    /// <summary>成员坐标系交集。</summary>
    public ImmutableArray<int> CoordinateSystems { get; }

    /// <summary>是否可查询。</summary>
    public bool Queryable { get; }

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
