using System.Collections.Immutable;
using NetTopologySuite.Geometries;
using ZMap.Model;

namespace ZMap.Source.Postgre;

/// <summary>
/// PostgreSQL/PostGIS 数据集在候选快照阶段发现的元数据。
/// </summary>
/// <param name="Srid">发现的源 SRID；无法发现时为 null。</param>
/// <param name="Extent">估算的源覆盖范围；没有统计信息时为 null。</param>
/// <param name="GeometryType">几何类型；无法发现时为 null。</param>
/// <param name="Fields">全部可读取字段，包含不可读字段的标记。</param>
internal sealed record PostgreSourceMetadata(
    int? Srid,
    Envelope Extent,
    SourceGeometryType? GeometryType,
    ImmutableArray<SourceField> Fields);
