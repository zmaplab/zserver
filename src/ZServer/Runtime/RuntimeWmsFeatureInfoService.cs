using System;
using System.Linq;
using System.Collections.Immutable;
using System.Threading;
using System.Threading.Tasks;
using NetTopologySuite.Features;
using NetTopologySuite.Geometries;
using ZMap;
using ZMap.Infrastructure;
using ZMap.Ogc.Wms;
using ZMap.Permission;
using ZMap.Source;

namespace ZServer.Runtime;

/// <summary>
/// RuntimeSnapshot 版本上的 WMS GetFeatureInfo 查询入口。
/// </summary>
public sealed class RuntimeWmsFeatureInfoService
{
    private readonly RuntimeSnapshots _snapshots;
    private readonly IPermissionService _permissionService;

    /// <summary>创建 Runtime GetFeatureInfo 服务。</summary>
    public RuntimeWmsFeatureInfoService(RuntimeSnapshots snapshots, IPermissionService permissionService)
    {
        _snapshots = snapshots ?? throw new ArgumentNullException(nameof(snapshots));
        _permissionService = permissionService ?? throw new ArgumentNullException(nameof(permissionService));
    }

    /// <summary>RuntimeSnapshot 是否已经发布。</summary>
    public bool IsReady => _snapshots.IsReady;

    /// <summary>按点击像素查询已授权 Runtime 图层要素。</summary>
    public async Task<GetFeatureInfoResult> GetFeatureInfoAsync(string layers, string srs, string bbox,
        int width, int height, string infoFormat, int featureCount, double x, double y,
        string styles, string filter, CancellationToken cancellationToken = default)
    {
        var validation = ParameterValidator.VerifyAndBuildWmsGetFeatureInfoArguments(
            layers, srs, bbox, width, height, x, y, featureCount, styles, filter, infoFormat);
        if (!string.IsNullOrEmpty(validation.Code))
        {
            return new GetFeatureInfoResult(null, validation.Code, validation.Message);
        }

        using var lease = _snapshots.Acquire();
        var targets = validation.Parameters.Layers.ToList();
        var query = new RuntimeLayerQueryService(lease.Snapshot,
            async (kind, resource) => await _permissionService.EnforceAsync(
                "read", resource, PolicyEffect.Allow));
        RuntimeLayerSelectionResult selected;
        try
        {
            var requests = targets.Select((target, index) => new RuntimeLayerTarget(
                string.IsNullOrWhiteSpace(target.ResourceGroup) ? target.Layer : target.ResourceGroup + ":" + target.Layer,
                validation.Parameters.Styles.ElementAtOrDefault(index),
                validation.Parameters.Filters.ElementAtOrDefault(index))).ToArray();
            selected = await query.SelectTargetsAsync(requests, ServiceType.WMS);
        }
        catch (RuntimeSelectionException exception)
        {
            return new GetFeatureInfoResult(null, exception.Code, exception.Message);
        }

        var output = new FeatureCollection();
        if (selected.Selections.Length == 0)
        {
            return new GetFeatureInfoResult(output, null, null);
        }

        var sourceEnvelope = validation.Parameters.Envelope;
        var pixelWidth = sourceEnvelope.Width / width;
        var pixelHeight = sourceEnvelope.Height / height;
        var queryX = sourceEnvelope.MinX + x * pixelWidth;
        var queryY = sourceEnvelope.MaxY - y * pixelHeight;
        var tolerance = 10;
        var queryEnvelope = new Envelope(
            queryX - tolerance * pixelWidth,
            queryX + tolerance * pixelWidth,
            queryY - tolerance * pixelHeight,
            queryY + tolerance * pixelHeight);

        foreach (var selection in selected.Selections)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!selection.Layer.Queryable || selection.Layer.SourceInfo.Srid is not { } sourceSrid)
            {
                continue;
            }

            var sourceQueryEnvelope = queryEnvelope;
            if (sourceSrid != validation.Parameters.SRID)
            {
                sourceQueryEnvelope = queryEnvelope.Transform(validation.Parameters.SRID, sourceSrid);
            }

            var reader = await selection.Layer.SourceProvider.OpenAsync(
                selection.Layer.SourceDefinition,
                selection.Layer.SourceInfo,
                selection.Layer.SourceOpenContext,
                cancellationToken);
            try
            {
                if (reader is not IVectorReader vectorReader)
                {
                    continue;
                }

                var limit = selection.Layer.DataBinding.QueryOptions.MaxFeatures;
                var request = new VectorReadRequest(
                    sourceQueryEnvelope.ToModelExtent(),
                    RuntimeFilters.Merge(selection.Layer.DataBinding.DefinitionFilter, selection.RequestFilter),
                    ImmutableArray<string>.Empty,
                    limit.HasValue ? Math.Min(limit.Value, featureCount - output.Count) : featureCount - output.Count,
                    selection.Layer.DataBinding.QueryOptions.OrderBy,
                    selection.Layer.DataBinding.QueryOptions.Timeout,
                    selection.Layer.DataBinding.LegacyFixedFilter);
                await foreach (var feature in vectorReader.QueryAsync(request, cancellationToken))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    using var featureScope = feature;
                    if (feature == null || feature.IsEmpty)
                    {
                        continue;
                    }

                    var attributes = new AttributesTable();
                    var fields = selection.Layer.DataBinding.Fields;
                    if (feature.GetAttributes() is { } featureAttributes)
                    {
                        foreach (var pair in featureAttributes)
                        {
                            if (fields.IsDefaultOrEmpty || fields.Contains(pair.Key, StringComparer.Ordinal))
                                attributes.Add(pair.Key, pair.Value);
                        }
                    }

                    attributes.Add("___layer", selection.Layer.Name);
                    output.Add(new NetTopologySuite.Features.Feature(feature.Geometry, attributes));
                    if (output.Count >= featureCount)
                    {
                        return new GetFeatureInfoResult(output, null, null);
                    }
                }
            }
            finally
            {
                await ResourceDisposal.DisposeSafelyAsync(reader);
            }
        }

        return new GetFeatureInfoResult(output, null, null);
    }

}
