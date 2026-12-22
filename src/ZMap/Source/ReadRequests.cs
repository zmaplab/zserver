using System;
using System.Collections.Immutable;
using ZMap.Model;

namespace ZMap.Source;

/// <summary>
/// 矢量读取请求。
/// </summary>
/// <param name="Extent">读取范围；必须有效。</param>
/// <param name="Filter">请求过滤表达式；必须已通过 Provider 的语法/字段校验，可为空。</param>
/// <param name="Fields">字段投影；为空表示不限制；首版渲染路径不依赖该投影。</param>
/// <param name="MaxFeatures">最大要素数；为 null 表示不限制。</param>
/// <param name="OrderBy">排序表达式；Provider 不支持时发布期已拒绝。</param>
/// <param name="Timeout">读取超时；为 null 表示使用 Provider 默认值。</param>
/// <param name="LegacyFixedFilter">已在候选阶段由 Provider 验证的旧固定过滤；不得被请求覆盖。</param>
/// <remarks>
/// 请求对象不可变；Reader 只能在自身状态中保存参数，不得写回数据源定义或共享对象。
/// </remarks>
public sealed record VectorReadRequest(
    ModelExtent Extent,
    string Filter,
    ImmutableArray<string> Fields,
    int? MaxFeatures,
    string OrderBy,
    TimeSpan? Timeout,
    string LegacyFixedFilter = null)
{
    /// <summary>
    /// 创建带默认字段/数量/排序的读取请求。
    /// </summary>
    /// <param name="extent">读取范围。</param>
    /// <param name="filter">请求过滤。</param>
    /// <param name="maxFeatures">最大要素数。</param>
    /// <param name="timeout">读取超时。</param>
    /// <returns>字段与排序为空的请求。</returns>
    public static VectorReadRequest Create(ModelExtent extent, string filter = null, int? maxFeatures = null,
        TimeSpan? timeout = null)
    {
        return new VectorReadRequest(extent, filter, ImmutableArray<string>.Empty, maxFeatures, null, timeout);
    }
}

/// <summary>
/// 栅格读取请求。
/// </summary>
/// <param name="Extent">读取范围；必须有效。</param>
/// <param name="Width">目标像素宽度；必须大于零。</param>
/// <param name="Height">目标像素高度；必须大于零。</param>
/// <param name="Bands">所需波段；为空表示全部波段。</param>
/// <param name="Resampling">重采样算法名；可为空表示 Provider 默认值。</param>
public sealed record RasterReadRequest(
    ModelExtent Extent,
    int Width,
    int Height,
    ImmutableArray<int> Bands,
    string Resampling);

/// <summary>
/// 瓦片读取请求。
/// </summary>
/// <param name="GridSet">矩阵集标识；必须非空。</param>
/// <param name="Matrix">矩阵标识；必须非空。</param>
/// <param name="Column">列号；必须大于等于零。</param>
/// <param name="Row">行号；必须大于等于零。</param>
/// <param name="Format">期望格式；必须非空。</param>
public sealed record TileReadRequest(
    string GridSet,
    string Matrix,
    long Column,
    long Row,
    string Format);
