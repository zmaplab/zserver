using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ZMap;
using ZMap.Engine.Query;
using ZMap.Engine.Runtime;
using ZMap.Ogc.Wms;
using ZMap.Permission;
using ZServer.Protocol;

namespace ZServer.Runtime;

/// <summary>
/// RuntimeSnapshot 版本上的 WMS GetFeatureInfo 查询入口。
/// </summary>
public sealed class RuntimeWmsFeatureInfoService
{
    private readonly IRuntimeSnapshotManager _snapshots;
    private readonly RuntimeLayerSelectionExecutor _selectionExecutor;
    private readonly FeatureQueryService _featureQueryService = new();

    /// <summary>创建 Runtime GetFeatureInfo 服务。</summary>
    public RuntimeWmsFeatureInfoService(IRuntimeSnapshotManager snapshots, IPermissionService permissionService)
    {
        _snapshots = snapshots ?? throw new ArgumentNullException(nameof(snapshots));
        ArgumentNullException.ThrowIfNull(permissionService);
        _selectionExecutor = new RuntimeLayerSelectionExecutor(new RuntimePermissionQuery(permissionService));
    }

    /// <summary>RuntimeSnapshot 是否已经发布。</summary>
    public bool IsReady => _snapshots.IsReady;

    /// <summary>按点击像素查询已授权 Runtime 图层要素。</summary>
    public Task<GetFeatureInfoResult> GetFeatureInfoAsync(string layers, string srs, string bbox,
        int width, int height, string infoFormat, int featureCount, double x, double y,
        string styles, string filter, CancellationToken cancellationToken = default,
        string version = WmsVersion.V111)
    {
        return GetFeatureInfoAsync(new WmsFeatureInfoRequest
        {
            Layers = layers,
            Srs = srs,
            BoundingBox = bbox,
            Width = width,
            Height = height,
            InfoFormat = infoFormat,
            FeatureCount = featureCount,
            X = x,
            Y = y,
            Styles = styles,
            Filter = filter,
            Version = version
        }, cancellationToken);
    }

    /// <summary>按强类型请求查询已授权 Runtime 图层要素。</summary>
    /// <param name="request">强类型 GetFeatureInfo 请求。</param>
    /// <param name="cancellationToken">请求取消信号。</param>
    /// <returns>命中要素或协议错误。</returns>
    public async Task<GetFeatureInfoResult> GetFeatureInfoAsync(WmsFeatureInfoRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var validation = ParameterValidator.VerifyAndBuildWmsGetFeatureInfoArguments(
            request.Layers, request.Srs, request.BoundingBox, request.Width, request.Height,
            request.X, request.Y, request.FeatureCount, request.Styles, request.Filter,
            request.InfoFormat, request.Version);
        if (!string.IsNullOrEmpty(validation.Code))
        {
            return new GetFeatureInfoResult(null, validation.Code, validation.Message);
        }

        using var lease = _snapshots.Acquire();
        var targets = validation.Parameters.Layers.Select(target =>
            string.IsNullOrWhiteSpace(target.ResourceGroup)
                ? target.Layer
                : target.ResourceGroup + ":" + target.Layer).ToList();
        var selected = await _selectionExecutor.ExecuteAsync(lease.Snapshot, targets,
            validation.Parameters.Styles, validation.Parameters.Filters, ServiceType.WMS,
            queryableLayersOnly: true, cancellationToken: cancellationToken);
        if (!selected.IsSuccess)
        {
            return new GetFeatureInfoResult(null, selected.ErrorCode, selected.ErrorMessage);
        }

        var queryEnvelope = SpatialQuery.CreatePixelEnvelope(validation.Parameters.Envelope,
            request.Width, request.Height, request.X, request.Y);
        var output = await _featureQueryService.QueryAsync(new FeatureQueryRequest(
            selected.Selections,
            queryEnvelope,
            validation.Parameters.SRID,
            request.FeatureCount,
            "___layer"), cancellationToken);
        return new GetFeatureInfoResult(output, null, null);
    }
}
