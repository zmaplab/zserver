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
}
