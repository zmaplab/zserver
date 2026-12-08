using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System;
using Microsoft.Extensions.DependencyInjection;
using Orleans;
using ZMap.Extensions;
using ZMap.Ogc.Wmts;
using ZServer.Interfaces;
using ZServer.Interfaces.WMTS;

namespace ZServer.Grains.WMTS;

// ReSharper disable once InconsistentNaming
public class WMTSGrain(ConfigurationSnapshots snapshots, IServiceProvider services) : Grain, IWMTSGrain
{
    public async ValueTask<ZServerResponse> GetCapabilitiesAsync(string version, string format,
        IDictionary<string, object> arguments, CancellationToken cancellationToken = default)
    {
        using var lease = snapshots.Acquire();
        var wmtsService = ActivatorUtilities.CreateInstance<WmtsService>(services, lease.LayerQuery, lease.GridSets);
        using var result = await wmtsService.GetCapabilitiesAsync(version, format, arguments, cancellationToken);
        if (!result.IsSuccess())
        {
            return ZServerResponseFactory.Failed(result.Message, result.Code, result.Locator);
        }

        var bytes = await result.Stream.ToArrayAsync(cancellationToken);
        return ZServerResponseFactory.Ok(bytes, "application/xml");
    }

    public async ValueTask<ZServerResponse> GetTileAsync(string layers, string styles, string format,
        string tileMatrixSet,
        string tileMatrix, int tileRow,
        int tileCol, string cqlFilter, IDictionary<string, object> arguments,
        CancellationToken cancellationToken = default)
    {
        using var lease = snapshots.Acquire();
        var wmtsService = ActivatorUtilities.CreateInstance<WmtsService>(services, lease.LayerQuery, lease.GridSets);
        arguments = new Dictionary<string, object>(arguments) { ["ConfigurationVersion"] = lease.Version };
        var result = await wmtsService.GetTileAsync(layers, styles, format, tileMatrixSet, tileMatrix, tileRow,
            tileCol, cqlFilter,
            arguments, cancellationToken);
        if (!result.IsSuccess())
        {
            return ZServerResponseFactory.Failed(result.Message, result.Code);
        }

        await using var stream = result.Stream;
        var bytes = await stream.ToArrayAsync(cancellationToken);

        // 使用服务返回的规范化媒体类型，保证 Content-Type 与实际编码一致。
        return ZServerResponseFactory.Ok(bytes, result.ContentType ?? format);
    }
}
