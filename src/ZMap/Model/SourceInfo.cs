using System.Collections.Immutable;

namespace ZMap.Model;

/// <summary>
/// 数据源几何类型，用于约束规则匹配与能力文档，不替代 NTS 几何类。
/// </summary>
public enum SourceGeometryType
{
    /// <summary>Provider 无法确定几何类型。</summary>
    Unknown = 0,

    /// <summary>点。</summary>
    Point = 1,

    /// <summary>线。</summary>
    LineString = 2,

    /// <summary>面。</summary>
    Polygon = 3,

    /// <summary>多点集合。</summary>
    MultiPoint = 4,

    /// <summary>多线集合。</summary>
    MultiLineString = 5,

    /// <summary>多面集合。</summary>
    MultiPolygon = 6,

    /// <summary>混合几何集合。</summary>
    GeometryCollection = 7
}

/// <summary>
/// 数据源字段元数据。
/// </summary>
public sealed record SourceField
{
    /// <summary>
    /// 字段名；在同一数据源内必须唯一且非空。
    /// </summary>
    public string Name { get; init; }

    /// <summary>
    /// 字段类型描述，例如数据库类型名；必须非空。
    /// </summary>
    public string Type { get; init; }

    /// <summary>
    /// 是否允许在请求过滤与输出中使用；默认允许。
    /// </summary>
    public bool Readable { get; init; } = true;
}

/// <summary>
/// 数据源发现结果，记录 Provider 在候选快照阶段确定的元数据。
/// </summary>
/// <remarks>
/// <see cref="Srid"/>、<see cref="Extent"/>、<see cref="GeometryType"/> 为 null 表示
/// Provider 无法发现；调用方不得把缺失值当作 0 或空范围使用，必须按不支持该优化处理。
/// </remarks>
public sealed record SourceInfo
{
    /// <summary>
    /// 源坐标系标识；为 null 表示无法发现，非 null 时必须大于零。
    /// </summary>
    public int? Srid { get; init; }

    /// <summary>
    /// 源覆盖范围；为 null 表示无法发现，非 null 时必须有效。
    /// </summary>
    public ModelExtent? Extent { get; init; }

    /// <summary>
    /// 几何类型；为 null 表示无法发现或非矢量数据源。
    /// </summary>
    public SourceGeometryType? GeometryType { get; init; }

    /// <summary>
    /// 字段列表；字段名必须唯一且非空，可为空集合。
    /// </summary>
    public ImmutableArray<SourceField> Fields { get; init; } = ImmutableArray<SourceField>.Empty;

    /// <summary>
    /// 数据格式标识；必须非空，例如 <c>postgis</c>、<c>shapefile</c>、<c>cog</c>。
    /// </summary>
    public string Format { get; init; }

    /// <summary>
    /// 栅格数据所属瓦片矩阵集；非栅格或未知时可为空。
    /// </summary>
    public string GridSet { get; init; }

    /// <summary>
    /// 栅格波段数；非栅格可为空，非 null 时必须大于零。
    /// </summary>
    public int? Bands { get; init; }
}
