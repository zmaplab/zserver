using System;
using System.Threading;
using System.Threading.Tasks;
using ZServer.Protocol;
using ZServer.Runtime;

namespace ZServer.API.Execution;

/// <summary>在 API 进程内直接执行 WMS 运行时服务的请求执行器。</summary>
public sealed class LocalMapRequestExecutor : IMapRequestExecutor
{
    private const string WmsCapabilitiesContentType = "application/vnd.ogc.wms_xml";
    private readonly RuntimeWmsRenderService _runtimeWms;
    private readonly RuntimeWmsFeatureInfoService _runtimeFeatureInfo;

    /// <summary>创建本地 WMS 请求执行器。</summary>
    /// <param name="runtimeWms">WMS 渲染服务；不得为 null。</param>
    /// <param name="runtimeFeatureInfo">WMS 要素查询服务；不得为 null。</param>
    /// <exception cref="ArgumentNullException">依赖为 null。</exception>
    public LocalMapRequestExecutor(RuntimeWmsRenderService runtimeWms,
        RuntimeWmsFeatureInfoService runtimeFeatureInfo)
    {
        _runtimeWms = runtimeWms ?? throw new ArgumentNullException(nameof(runtimeWms));
        _runtimeFeatureInfo = runtimeFeatureInfo ?? throw new ArgumentNullException(nameof(runtimeFeatureInfo));
    }

    /// <inheritdoc />
    public async Task<MapRequestResult> GetMapAsync(WmsGetMapRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!_runtimeWms.IsReady)
        {
            return MapRequestResult.Failure("ServiceUnavailable", "Configuration is not ready.");
        }

        var result = await _runtimeWms.GetMapAsync(request, cancellationToken);
        if (!result.IsSuccess())
        {
            result.Dispose();
            return MapRequestResult.Failure(result.Code, result.Message, result.Locator);
        }

        return MapRequestResult.Success(result.Stream, result.ContentType ?? request.Format);
    }

    /// <inheritdoc />
    public async Task<MapRequestResult> GetFeatureInfoAsync(WmsFeatureInfoRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!_runtimeFeatureInfo.IsReady)
        {
            return MapRequestResult.Failure("ServiceUnavailable", "Configuration is not ready.");
        }

        var result = await _runtimeFeatureInfo.GetFeatureInfoAsync(request, cancellationToken);
        if (!string.IsNullOrEmpty(result.Code) || result.Features == null)
        {
            var code = string.IsNullOrEmpty(result.Code) ? "InternalError" : result.Code;
            var message = string.IsNullOrEmpty(result.Code)
                ? "The feature info request could not be completed."
                : result.Message;
            return MapRequestResult.Failure(code, message);
        }

        return MapRequestResult.Json(result.Features);
    }

    /// <inheritdoc />
    public async Task<MapRequestResult> GetCapabilitiesAsync(CapabilitiesRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!_runtimeWms.IsReady)
        {
            return MapRequestResult.Failure("ServiceUnavailable", "Configuration is not ready.");
        }

        var result = await _runtimeWms.GetCapabilitiesAsync(request, cancellationToken);
        if (!result.IsSuccess())
        {
            result.Dispose();
            return MapRequestResult.Failure(result.Code, result.Message, result.Locator);
        }

        return MapRequestResult.Success(result.Stream,
            result.ContentType ?? WmsCapabilitiesContentType);
    }
}
