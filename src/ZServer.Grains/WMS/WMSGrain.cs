using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System;
using Microsoft.Extensions.DependencyInjection;
using Orleans;
using Orleans.Concurrency;
using ZMap.Extensions;
using ZServer.Interfaces;
using ZServer.Interfaces.WMS;
using ZServer.Runtime;
using ZServer;

namespace ZServer.Grains.WMS;

/// <summary>
/// 
/// </summary>
[Reentrant]
[StatelessWorker]
public class WmsGrain(IServiceProvider services) : Grain, IWMSGrain
{
    public async ValueTask<ZServerResponse> GetCapabilitiesAsync(string version, string format,
        IDictionary<string, object> arguments, CancellationToken cancellationToken = default)
    {
        var runtimeWms = services.GetService<RuntimeWmsRenderService>();
        if (runtimeWms?.IsReady != true)
            throw new InvalidOperationException("Runtime configuration snapshot is not ready.");
        using var result = await runtimeWms.GetCapabilitiesAsync(version, arguments, cancellationToken);
        if (!result.IsSuccess())
        {
            return ZServerResponseFactory.Failed(result.Message, result.Code, result.Locator);
        }

        var bytes = await result.Stream.ToArrayAsync(cancellationToken);
        return ZServerResponseFactory.Ok(bytes, "application/vnd.ogc.wms_xml");
    }

    /// <summary>
    /// 20, 500
    /// 19, 1000
    /// 18, 2000
    /// 17, 4000
    /// 16, 8000
    /// 15, 16000
    /// 14, 32000
    /// 13, 64000
    /// 12, 128000
    /// 11, 256000
    /// 10, 512000
    /// 9, 1024000
    /// 8, 2048000
    /// 7, 4096000
    /// 6, 8192000
    /// 5, 16384000
    /// 4, 32768000
    /// 3, 65536000
    /// 2, 131072000
    /// </summary>
    public async ValueTask<ZServerResponse> GetMapAsync(string layers, string styles, string srs, string bbox,
        int width, int height, string format, bool transparent, string bgColor, int time,
        string formatOptions, string cqlFilter, IDictionary<string, object> arguments,
        CancellationToken cancellationToken = default)
    {
        var runtimeWms = services.GetService<RuntimeWmsRenderService>();
        if (runtimeWms?.IsReady != true)
            throw new InvalidOperationException("Runtime configuration snapshot is not ready.");
        using var result = await runtimeWms.GetMapAsync(layers, styles, srs, bbox, width, height, format,
            transparent, bgColor, formatOptions, cqlFilter, arguments, cancellationToken);

        if (!result.IsSuccess())
        {
            return ZServerResponseFactory.Failed(result.Message, result.Code, result.Locator);
        }

        var stream = result.Stream;
        var bytes = await stream.ToArrayAsync(cancellationToken);
        // 使用服务返回的规范化媒体类型，保证 Content-Type 与实际编码一致。
        return ZServerResponseFactory.Ok(bytes, result.ContentType ?? format);
    }

    public async ValueTask<ZServerResponse> GetFeatureInfoAsync(string layers, string srs, string bbox, int width,
        int height,
        string infoFormat, int featureCount,
        double x, double y, IDictionary<string, object> arguments, string styles = null, string cqlFilter = null,
        CancellationToken cancellationToken = default)
    {
        var runtimeFeatureInfo = services.GetService<RuntimeWmsFeatureInfoService>();
        if (runtimeFeatureInfo?.IsReady != true)
            throw new InvalidOperationException("Runtime configuration snapshot is not ready.");
        var modeState = await runtimeFeatureInfo.GetFeatureInfoAsync(layers, srs, bbox, width, height,
            infoFormat, featureCount, x, y, styles, cqlFilter, cancellationToken);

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

    // public override async Task OnActivateAsync(CancellationToken cancellationToken)
    // {
    //     // await RegisterOrUpdateReminder(GetType().Name, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2));
    // }

    // public Task ReceiveReminder(string reminderName, TickStatus status)
    // {
    //     return Task.CompletedTask;
    // }
}
