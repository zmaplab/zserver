using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Orleans;
using ZServer.Interfaces;
using ZServer.Interfaces.WMS;
using ZServer.Protocol;

namespace ZServer.API.Execution;

/// <summary>通过 Orleans WMS Grain 执行请求的远程请求执行器。</summary>
public sealed class OrleansMapRequestExecutor : IMapRequestExecutor
{
    private const string WmsCapabilitiesContentType = "application/vnd.ogc.wms_xml";
    private readonly IClusterClient _clusterClient;

    /// <summary>创建 Orleans WMS 请求执行器。</summary>
    /// <param name="clusterClient">Orleans 集群客户端；不得为 null。</param>
    /// <exception cref="ArgumentNullException">集群客户端为 null。</exception>
    public OrleansMapRequestExecutor(IClusterClient clusterClient)
    {
        _clusterClient = clusterClient ?? throw new ArgumentNullException(nameof(clusterClient));
    }

    private IWMSGrain Grain => _clusterClient.GetGrain<IWMSGrain>(0);

    /// <inheritdoc />
    public async Task<MapRequestResult> GetMapAsync(WmsGetMapRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var response = await Grain.GetMapAsync(request.Layers, request.Styles, request.Srs,
            request.BoundingBox, request.Width, request.Height, request.Format, request.Transparent,
            request.BackgroundColor, request.Time, request.FormatOptions, request.Filter,
            WmsGrainCompatibility.ToArguments(request), cancellationToken);
        return FromResponse(response, request.Format);
    }

    /// <inheritdoc />
    public async Task<MapRequestResult> GetFeatureInfoAsync(WmsFeatureInfoRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var response = await Grain.GetFeatureInfoAsync(request.Layers, request.Srs, request.BoundingBox,
            request.Width, request.Height, request.InfoFormat, request.FeatureCount, request.X, request.Y,
            WmsGrainCompatibility.ToArguments(request), request.Styles, request.Filter, cancellationToken);
        if (response?.Exception == null && response?.Body is not { Length: > 0 })
        {
            return MapRequestResult.Failure("InternalError",
                "The feature info request could not be completed.");
        }

        return FromResponse(response, "application/json");
    }

    /// <inheritdoc />
    public async Task<MapRequestResult> GetCapabilitiesAsync(CapabilitiesRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var response = await Grain.GetCapabilitiesAsync(request.Version, request.Format,
            WmsGrainCompatibility.ToArguments(request), cancellationToken);
        return FromResponse(response, WmsCapabilitiesContentType);
    }

    private static MapRequestResult FromResponse(ZServerResponse response, string defaultContentType)
    {
        if (response == null)
        {
            return MapRequestResult.Failure("InternalError", "The request could not be completed.");
        }

        if (response.Exception != null)
        {
            return MapRequestResult.Failure(response.Exception.Code, response.Exception.Text,
                response.Exception.Locator);
        }

        var body = response.Body ?? Array.Empty<byte>();
        return MapRequestResult.Success(new MemoryStream(body, writable: false),
            string.IsNullOrEmpty(response.ContentType) ? defaultContentType : response.ContentType);
    }
}
