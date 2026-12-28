using System.Collections.Immutable;

namespace ZMap.Model;

/// <summary>
/// 图层定义：数据绑定、发布样式与协议元数据的不可变配置。
/// </summary>
/// <remarks>
/// 定义不持有数据源、Reader、HTTP 客户端或请求样式；
/// 运行时图层由快照构建器根据该定义与数据源能力生成。
/// </remarks>
public sealed record LayerDefinition
{
    /// <summary>
    /// 图层标识；在全部配置文档中必须唯一且非空。
    /// </summary>
    public string Id { get; init; }

    /// <summary>
    /// 图层名称；全局唯一且非空，用于协议请求去重与能力文档。
    /// </summary>
    public string Name { get; init; }

    /// <summary>
    /// 所属资源分组标识；必须非空。
    /// </summary>
    public string ResourceGroupId { get; init; }

    /// <summary>旧配置未指定资源组时，模型使用默认组占位，运行时不将其作为实际归属。</summary>
    public bool UsesSyntheticResourceGroup { get; init; }

    /// <summary>
    /// V2 图层独立授权身份；为空时使用图层定义 ID。
    /// </summary>
    public string AuthorizationResourceId { get; init; }

    /// <summary>
    /// 数据绑定；不得为 null。
    /// </summary>
    public LayerDataBinding DataBinding { get; init; }

    /// <summary>
    /// 可用样式表标识列表；非空、无空项、无重复。
    /// </summary>
    public ImmutableArray<string> AvailableStyles { get; init; } = ImmutableArray<string>.Empty;

    /// <summary>
    /// 默认样式表标识；必须属于 <see cref="AvailableStyles"/>。
    /// </summary>
    public string DefaultStyleSheetId { get; init; }

    /// <summary>
    /// 图层覆盖范围；为 null 表示使用数据源发现范围。
    /// </summary>
    public ModelExtent? Envelope { get; init; }

    /// <summary>
    /// 图层可见范围；为 null 表示在所有缩放级别可见。
    /// </summary>
    public VisibleLimit? VisibleLimit { get; init; }

    /// <summary>
    /// 允许发布的协议集合；空集合表示不限制，显式非空才是白名单。
    /// </summary>
    public ImmutableHashSet<ServiceType> Services { get; init; } = ImmutableHashSet<ServiceType>.Empty;

    /// <summary>
    /// 是否启用；停用的图层不参与选择与能力文档。
    /// </summary>
    public bool Enabled { get; init; }

    /// <summary>按图层配置值比较两个图层定义，集合成员按内容比较。</summary>
    /// <param name="other">待比较的图层定义；可为 null。</param>
    /// <returns>全部配置值相等时返回 true。</returns>
    public bool Equals(LayerDefinition other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null) return false;

        return string.Equals(Id, other.Id, StringComparison.Ordinal) &&
               string.Equals(Name, other.Name, StringComparison.Ordinal) &&
               string.Equals(ResourceGroupId, other.ResourceGroupId, StringComparison.Ordinal) &&
               UsesSyntheticResourceGroup == other.UsesSyntheticResourceGroup &&
               string.Equals(AuthorizationResourceId, other.AuthorizationResourceId, StringComparison.Ordinal) &&
               EqualityComparer<LayerDataBinding>.Default.Equals(DataBinding, other.DataBinding) &&
               AvailableStyles.IsDefault == other.AvailableStyles.IsDefault &&
               AvailableStyles.AsSpan().SequenceEqual(other.AvailableStyles.AsSpan()) &&
               string.Equals(DefaultStyleSheetId, other.DefaultStyleSheetId, StringComparison.Ordinal) &&
               EqualityComparer<ModelExtent?>.Default.Equals(Envelope, other.Envelope) &&
               EqualityComparer<VisibleLimit?>.Default.Equals(VisibleLimit, other.VisibleLimit) &&
               (Services is null ? other.Services is null :
                   other.Services is not null && Services.SetEquals(other.Services)) &&
               Enabled == other.Enabled;
    }

    /// <summary>按图层配置计算哈希；协议集合的枚举顺序不影响结果。</summary>
    /// <returns>与值相等比较一致的哈希值。</returns>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Id, StringComparer.Ordinal);
        hash.Add(Name, StringComparer.Ordinal);
        hash.Add(ResourceGroupId, StringComparer.Ordinal);
        hash.Add(UsesSyntheticResourceGroup);
        hash.Add(AuthorizationResourceId, StringComparer.Ordinal);
        hash.Add(DataBinding);
        hash.Add(AvailableStyles.IsDefault);
        if (!AvailableStyles.IsDefault)
            foreach (var styleSheetId in AvailableStyles) hash.Add(styleSheetId, StringComparer.Ordinal);
        hash.Add(DefaultStyleSheetId, StringComparer.Ordinal);
        hash.Add(Envelope);
        hash.Add(VisibleLimit);
        hash.Add(Services is null);
        if (Services is not null)
            foreach (var service in Services.OrderBy(service => service)) hash.Add(service);
        hash.Add(Enabled);
        return hash.ToHashCode();
    }
}
