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
    /// 是否可查询；为 null 表示按成员能力推导。
    /// </summary>
    public bool? Queryable { get; init; }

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
}
