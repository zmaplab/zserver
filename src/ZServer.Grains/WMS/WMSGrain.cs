using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Orleans;
using Orleans.Concurrency;
using ZMap.Extensions;
using ZServer.Interfaces;
using ZServer.Interfaces.WMS;
using ZServer.Protocol;
using ZServer.Runtime;

namespace ZServer.Grains.WMS;

/// <summary>WMS Orleans Grain 适配器，将请求转交给运行时协议服务。</summary>
[Reentrant]
[StatelessWorker]
public class WmsGrain(
    RuntimeWmsRenderService runtimeWms,
    RuntimeWmsFeatureInfoService runtimeFeatureInfo) : Grain, IWMSGrain
{
    public async ValueTask<ZServerResponse> GetCapabilitiesAsync(string version, string format,
        IDictionary<string, object> arguments, CancellationToken cancellationToken = default)
    {
        if (!runtimeWms.IsReady)
            return ZServerResponseFactory.Failed("Configuration is not ready.", "ServiceUnavailable");
        var request = WmsGrainCompatibility.ToCapabilitiesRequest(version, format, arguments);
        using var result = await runtimeWms.GetCapabilitiesAsync(request, cancellationToken);
        if (!result.IsSuccess())
        {
            return ZServerResponseFactory.Failed(result.Message, result.Code, result.Locator);
        }

        var bytes = await result.Stream.ToArrayAsync(cancellationToken);
        return ZServerResponseFactory.Ok(bytes, "application/vnd.ogc.wms_xml");
    }

    public async ValueTask<ZServerResponse> GetMapAsync(string layers, string styles, string srs, string bbox,
        int width, int height, string format, bool transparent, string bgColor, int time,
        string formatOptions, string cqlFilter, IDictionary<string, object> arguments,
        CancellationToken cancellationToken = default)
    {
        if (!runtimeWms.IsReady)
        {
            return ZServerResponseFactory.Failed("Configuration is not ready.", "ServiceUnavailable");
        }

        var request = WmsGrainCompatibility.ToGetMapRequest(layers, styles, srs, bbox, width, height,
            format, transparent, bgColor, time, formatOptions, cqlFilter, arguments);
        using var result = await runtimeWms.GetMapAsync(request, cancellationToken);

        if (!result.IsSuccess())
        {
            return ZServerResponseFactory.Failed(result.Message, result.Code, result.Locator);
        }

        var bytes = await result.Stream.ToArrayAsync(cancellationToken);
        return ZServerResponseFactory.Ok(bytes, result.ContentType ?? format);
    }

    public async ValueTask<ZServerResponse> GetFeatureInfoAsync(string layers, string srs, string bbox, int width,
        int height, string infoFormat, int featureCount, double x, double y,
        IDictionary<string, object> arguments, string styles = null, string cqlFilter = null,
        CancellationToken cancellationToken = default)
    {
        if (!runtimeFeatureInfo.IsReady)
            return ZServerResponseFactory.Failed("Configuration is not ready.", "ServiceUnavailable");
        var request = WmsGrainCompatibility.ToFeatureInfoRequest(layers, srs, bbox, width, height,
            infoFormat, featureCount, x, y, styles, cqlFilter, arguments);
        var modeState = await runtimeFeatureInfo.GetFeatureInfoAsync(request, cancellationToken);

        if (!string.IsNullOrEmpty(modeState.Code) || modeState.Features == null)
        {
            return ZServerResponseFactory.Failed(
                string.IsNullOrEmpty(modeState.Code)
                    ? "The feature info request could not be completed."
                    : modeState.Message,
                string.IsNullOrEmpty(modeState.Code) ? "InternalError" : modeState.Code);
        }

        var json = GeoJsonSerializer.Serialize(modeState.Features);
        return ZServerResponseFactory.Ok(Encoding.UTF8.GetBytes(json), "application/json");
    }
}
