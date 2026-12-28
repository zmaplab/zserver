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

    /// <summary>图层固定过滤表达式；请求不能覆盖该限制。</summary>
    public string FixedFilter { get; init; }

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

    /// <summary>
    /// 按绑定值和数组元素比较两个数据绑定。
    /// </summary>
    /// <param name="other">待比较的数据绑定。</param>
    /// <returns>所有标量、字段和缓冲规则均相等时为 true。</returns>
    public bool Equals(LayerDataBinding other)
    {
        if (ReferenceEquals(this, other))
            return true;
        if (other is null)
            return false;

        return string.Equals(SourceId, other.SourceId, StringComparison.Ordinal) &&
               string.Equals(FixedFilter, other.FixedFilter, StringComparison.Ordinal) &&
               Fields.AsSpan().SequenceEqual(other.Fields.AsSpan()) &&
               Buffers.AsSpan().SequenceEqual(other.Buffers.AsSpan()) &&
               EqualityComparer<QueryOptions>.Default.Equals(QueryOptions, other.QueryOptions);
    }

    /// <summary>
    /// 根据绑定值和数组元素计算哈希值，与 <see cref="Equals(LayerDataBinding)"/> 保持一致。
    /// </summary>
    /// <returns>绑定值哈希。</returns>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(SourceId, StringComparer.Ordinal);
        hash.Add(FixedFilter, StringComparer.Ordinal);
        foreach (var field in Fields)
            hash.Add(field, StringComparer.Ordinal);
        foreach (var buffer in Buffers)
            hash.Add(buffer);
        hash.Add(QueryOptions);
        return hash.ToHashCode();
    }
}
