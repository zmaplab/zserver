using System;
using System.Collections.Immutable;

namespace ZMap.Model;

/// <summary>
/// 读取缓冲规则：在指定可见范围内按像素扩大读取范围。
/// </summary>
/// <remarks>
/// 缓冲只扩大读取范围，不改变输出裁剪；重叠规则按列表首个匹配生效。
/// </remarks>
public sealed record BufferRule
{
    /// <summary>
    /// 规则生效的可见范围；不得为 null，边界必须有效。
    /// </summary>
    public VisibleLimit VisibleLimit { get; init; }

    /// <summary>
    /// 缓冲像素数；必须大于等于 0。
    /// </summary>
    public double Size { get; init; }
}

/// <summary>
/// 数据读取选项，限制最大要素数、排序与超时。
/// </summary>
public sealed record QueryOptions
{
    /// <summary>
    /// 单次读取允许的最大要素数；为 null 表示不限制，非 null 时必须大于零。
    /// </summary>
    public int? MaxFeatures { get; init; }

    /// <summary>
    /// 排序表达式；为空表示不排序，非空时只允许受控字段名与 asc/desc。
    /// </summary>
    public string OrderBy { get; init; }

    /// <summary>
    /// 读取超时；为 null 表示使用 Provider 默认值，非 null 时必须大于零。
    /// </summary>
    public TimeSpan? Timeout { get; init; }
}

/// <summary>
/// 图层数据绑定定义，描述图层读取哪个数据源以及固定过滤、字段与缓冲策略。
/// </summary>
/// <remarks>
/// 绑定只保存配置，不持有 Reader；每次请求由 Provider 按绑定打开独立 Reader。
/// </remarks>
public sealed record LayerDataBinding
{
    /// <summary>
    /// 引用的数据源标识；必须非空且引用存在。
    /// </summary>
    public string SourceId { get; init; }

    /// <summary>
    /// 固定过滤表达式；可为空，与请求过滤按 AND 合并后参数化执行。
    /// </summary>
    public string DefinitionFilter { get; init; }

    /// <summary>旧 JSON 中待 Provider 验证并参数化的固定过滤；请求不能覆盖该限制。</summary>
    public string LegacyFixedFilter { get; init; }

    /// <summary>
    /// 字段白名单；无空项、无重复，可为空集合；首版只用于输出裁剪。
    /// </summary>
    public ImmutableArray<string> Fields { get; init; } = ImmutableArray<string>.Empty;

    /// <summary>
    /// 缓冲规则列表；每条规则必须有效，按列表顺序首个匹配生效。
    /// </summary>
    public ImmutableArray<BufferRule> Buffers { get; init; } = ImmutableArray<BufferRule>.Empty;

    /// <summary>
    /// 读取选项；不得为 null。
    /// </summary>
    public QueryOptions QueryOptions { get; init; } = new();
}
