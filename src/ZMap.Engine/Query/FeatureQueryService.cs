using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NetTopologySuite.Features;
using ZMap.Infrastructure;
using ZMap.Source;

namespace ZMap.Engine.Query;

/// <summary>执行通用空间要素查询：转换查询范围、打开矢量 Reader、裁剪字段并限制总数。</summary>
public sealed class FeatureQueryService
{
    /// <summary>按请求顺序查询全部选择，直到达到最大要素数或没有更多命中。</summary>
    /// <param name="request">通用要素查询请求；不得为 null。</param>
    /// <param name="cancellationToken">查询取消信号。</param>
    /// <returns>带来源图层属性的要素集合；为空时返回空集合。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> 为 null。</exception>
    public async Task<FeatureCollection> QueryAsync(FeatureQueryRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var output = new FeatureCollection();
        if (request.MaxFeatures <= 0 || request.Selections.IsDefaultOrEmpty)
        {
            return output;
        }

        foreach (var selection in request.Selections)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var layer = selection.Layer;
            var source = layer.SourceBinding;
            if (source.DataKind != SourceDataKind.Vector || source.Info.Srid is not { } sourceSrid)
            {
                continue;
            }

            var remaining = request.MaxFeatures - output.Count;
            if (remaining <= 0)
            {
                break;
            }

            var sourceEnvelope = SpatialQuery.TransformEnvelope(request.QueryEnvelope,
                request.QuerySrid, sourceSrid);
            var reader = await source.Provider.OpenAsync(
                source.Definition,
                source.Info,
                source.OpenContext,
                cancellationToken);
            try
            {
                if (reader is not IVectorReader vectorReader)
                {
                    continue;
                }

                var vectorRequest = VectorReadRequestFactory.ForFeatureQuery(sourceEnvelope.ToModelExtent(),
                    selection, remaining);
                await foreach (var feature in vectorReader.QueryAsync(vectorRequest, cancellationToken))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    using var featureScope = feature;
                    if (feature == null || feature.IsEmpty)
                    {
                        continue;
                    }

                    var attributes = CopyAttributes(feature, layer.DataBinding.Fields);
                    if (!string.IsNullOrEmpty(request.LayerAttributeName))
                    {
                        attributes.Add(request.LayerAttributeName, layer.Name);
                    }

                    output.Add(new NetTopologySuite.Features.Feature(feature.Geometry, attributes));
                    if (output.Count >= request.MaxFeatures)
                    {
                        return output;
                    }
                }
            }
            finally
            {
                await ResourceDisposal.DisposeSafelyAsync(reader);
            }
        }

        return output;
    }

    private static AttributesTable CopyAttributes(Feature feature, IReadOnlyList<string> fields)
    {
        var attributes = new AttributesTable();
        if (feature.GetAttributes() is not { } featureAttributes)
        {
            return attributes;
        }

        foreach (var pair in featureAttributes)
        {
            if (fields == null || fields.Count == 0 || Contains(fields, pair.Key))
            {
                attributes.Add(pair.Key, pair.Value);
            }
        }

        return attributes;
    }

    private static bool Contains(IReadOnlyList<string> fields, string name)
    {
        for (var index = 0; index < fields.Count; index++)
        {
            if (string.Equals(fields[index], name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
