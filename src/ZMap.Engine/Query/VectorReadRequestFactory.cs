using System;
using System.Collections.Immutable;
using ZMap.Engine.Runtime;
using ZMap.Model;
using ZMap.Source;

namespace ZMap.Engine.Query;

/// <summary>从运行时图层选择统一构造矢量读取请求。</summary>
public static class VectorReadRequestFactory
{
    /// <summary>为渲染读取构建矢量请求。</summary>
    /// <param name="extent">源坐标系下的读取范围。</param>
    /// <param name="selection">运行时图层选择；不得为 null。</param>
    /// <returns>应用图层绑定和过滤配置的矢量读取请求。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="selection"/> 为 null。</exception>
    public static VectorReadRequest ForRender(ModelExtent extent, RuntimeLayerSelection selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        var binding = selection.Layer.DataBinding;
        return Create(extent, selection.RequestFilter, binding, binding.QueryOptions.MaxFeatures);
    }

    /// <summary>为空间要素查询构建受剩余数量和图层配置共同限制的矢量请求。</summary>
    /// <param name="extent">源坐标系下的查询范围。</param>
    /// <param name="selection">运行时图层选择；不得为 null。</param>
    /// <param name="remainingFeatures">当前查询还可返回的最大要素数；必须大于 0。</param>
    /// <returns>带请求过滤、固定过滤、排序、超时、字段和数量限制的矢量读取请求。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="selection"/> 为 null。</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="remainingFeatures"/> 不是正数。</exception>
    public static VectorReadRequest ForFeatureQuery(ModelExtent extent, RuntimeLayerSelection selection,
        int remainingFeatures)
    {
        ArgumentNullException.ThrowIfNull(selection);
        if (remainingFeatures <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(remainingFeatures));
        }

        var binding = selection.Layer.DataBinding;
        var limit = binding.QueryOptions.MaxFeatures;
        var maxFeatures = limit.HasValue ? Math.Min(limit.Value, remainingFeatures) : remainingFeatures;
        return Create(extent, selection.RequestFilter, binding, maxFeatures);
    }

    /// <summary>按图层绑定构造通用矢量读取请求。</summary>
    /// <param name="extent">源坐标系下的读取范围。</param>
    /// <param name="requestFilter">已在选择阶段验证的请求过滤。</param>
    /// <param name="binding">图层数据绑定；不得为 null。</param>
    /// <param name="maxFeatures">最大要素数；为空表示不限制。</param>
    /// <returns>矢量读取请求。</returns>
    public static VectorReadRequest Create(ModelExtent extent, string requestFilter, LayerDataBinding binding,
        int? maxFeatures)
    {
        ArgumentNullException.ThrowIfNull(binding);
        return new VectorReadRequest(
            extent,
            requestFilter,
            ImmutableArray<string>.Empty,
            maxFeatures,
            binding.QueryOptions.OrderBy,
            binding.QueryOptions.Timeout,
            binding.FixedFilter,
            binding.Fields);
    }
}
