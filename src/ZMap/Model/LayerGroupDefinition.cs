using System.Collections.Immutable;

namespace ZMap.Model;

/// <summary>
/// 图层组定义：按配置顺序组合图层并保存组级协议元数据。
/// </summary>
/// <remarks>
/// 首版不递归包含图层组；成员 id 必须引用存在的图层定义，启用状态与权限在候选快照和请求选择阶段评估。
/// </remarks>
public sealed record LayerGroupDefinition
{
    /// <summary>
    /// 图层组标识；在全部配置文档中必须唯一且非空。
    /// </summary>
    public string Id { get; init; }

    /// <summary>
    /// 图层组名称；用于能力文档与请求名称，必须非空。
    /// </summary>
    public string Name { get; init; }

    /// <summary>
    /// 所属资源分组标识；必须非空。
    /// </summary>
    public string ResourceGroupId { get; init; }

    /// <summary>
    /// V2 图层组独立授权身份；为空时使用图层组定义 ID。
    /// </summary>
    public string AuthorizationResourceId { get; init; }

    /// <summary>
    /// 成员图层标识列表；非空、无空项；允许重复，请求期按图层名称首次出现去重。
    /// </summary>
    public ImmutableArray<string> LayerIds { get; init; } = ImmutableArray<string>.Empty;

    /// <summary>
    /// 允许发布的协议集合；空集合表示不限制，显式非空才是白名单。
    /// </summary>
    public ImmutableHashSet<ServiceType> Services { get; init; } = ImmutableHashSet<ServiceType>.Empty;

    /// <summary>
    /// 组覆盖范围；为 null 表示由成员范围推导。
    /// </summary>
    public ModelExtent? Envelope { get; init; }

    /// <summary>
    /// 组声明支持的坐标系统标识列表；必须为正整数且不重复。
    /// </summary>
    public ImmutableArray<int> CoordinateSystems { get; init; } = ImmutableArray<int>.Empty;

    /// <summary>
    /// 是否不透明；为 null 表示按成员能力推导，无法证明时按 false 处理。
    /// </summary>
    public bool? Opaque { get; init; }

    /// <summary>
    /// 组可见范围；为 null 表示不额外限制。
    /// </summary>
    public VisibleLimit? VisibleLimit { get; init; }

    /// <summary>
    /// 是否启用；停用的图层组不参与选择与能力文档。
    /// </summary>
    public bool Enabled { get; init; }

    /// <summary>按图层顺序和协议集合内容比较图层组配置。</summary>
    /// <param name="other">待比较的图层组；可为 null。</param>
    /// <returns>全部配置值相等时返回 true。</returns>
    public bool Equals(LayerGroupDefinition other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null) return false;

        return string.Equals(Id, other.Id, StringComparison.Ordinal) &&
               string.Equals(Name, other.Name, StringComparison.Ordinal) &&
               string.Equals(ResourceGroupId, other.ResourceGroupId, StringComparison.Ordinal) &&
               string.Equals(AuthorizationResourceId, other.AuthorizationResourceId, StringComparison.Ordinal) &&
               LayerIds.IsDefault == other.LayerIds.IsDefault &&
               LayerIds.AsSpan().SequenceEqual(other.LayerIds.AsSpan()) &&
               (Services is null ? other.Services is null :
                   other.Services is not null && Services.ToHashSet().SetEquals(other.Services)) &&
               EqualityComparer<ModelExtent?>.Default.Equals(Envelope, other.Envelope) &&
               CoordinateSystems.IsDefault == other.CoordinateSystems.IsDefault &&
               CoordinateSystems.AsSpan().SequenceEqual(other.CoordinateSystems.AsSpan()) &&
               Opaque == other.Opaque &&
               EqualityComparer<VisibleLimit?>.Default.Equals(VisibleLimit, other.VisibleLimit) &&
               Enabled == other.Enabled;
    }

    /// <summary>按图层组配置计算哈希；协议集合的枚举顺序不影响结果。</summary>
    /// <returns>与值相等比较一致的哈希值。</returns>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Id, StringComparer.Ordinal);
        hash.Add(Name, StringComparer.Ordinal);
        hash.Add(ResourceGroupId, StringComparer.Ordinal);
        hash.Add(AuthorizationResourceId, StringComparer.Ordinal);
        hash.Add(LayerIds.IsDefault);
        if (!LayerIds.IsDefault)
            foreach (var layerId in LayerIds) hash.Add(layerId, StringComparer.Ordinal);
        hash.Add(Services is null);
        if (Services is not null)
            foreach (var service in Services.OrderBy(service => service)) hash.Add(service);
        hash.Add(Envelope);
        hash.Add(CoordinateSystems.IsDefault);
        if (!CoordinateSystems.IsDefault)
            foreach (var crs in CoordinateSystems) hash.Add(crs);
        hash.Add(Opaque);
        hash.Add(VisibleLimit);
        hash.Add(Enabled);
        return hash.ToHashCode();
    }
}
