using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Orleans;
using ZMap.Extensions;
using ZServer.Interfaces;
using ZServer.Interfaces.WMTS;
using ZServer.Protocol;
using ZServer.Runtime;

namespace ZServer.Grains.WMTS;

/// <summary>WMTS 瓦片 Grain 适配器，将瓦片请求转交给运行时协议服务。</summary>
/// <remarks>
/// 保持普通非重入调度，使同一路由键的并发瓦片请求串行执行：首个请求渲染并写入缓存，
/// 后续请求读取缓存，避免热点瓦片缓存击穿。能力文档由 <see cref="WmtsCapabilitiesGrain"/> 独立处理。
/// </remarks>
// ReSharper disable once InconsistentNaming
public class WMTSGrain(RuntimeWmtsRenderService runtimeWmts) : Grain, IWMTSGrain
{
    public async ValueTask<ZServerResponse> GetCapabilitiesAsync(string version, string format,
        IDictionary<string, object> arguments, CancellationToken cancellationToken = default)
    {
        if (!runtimeWmts.IsReady)
            return ZServerResponseFactory.Failed("Configuration is not ready.", "ServiceUnavailable");
        var request = WmtsGrainCompatibility.ToCapabilitiesRequest(version, format, arguments);
        using var result = await runtimeWmts.GetCapabilitiesAsync(request, cancellationToken);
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
        if (!runtimeWmts.IsReady)
            return ZServerResponseFactory.Failed("Configuration is not ready.", "ServiceUnavailable");
        var request = WmtsGrainCompatibility.ToRequest(layers, styles, format, tileMatrixSet,
            tileMatrix, tileRow, tileCol, cqlFilter, arguments);
        using var result = await runtimeWmts.GetTileAsync(request, cancellationToken);
        if (!result.IsSuccess())
        {
            return ZServerResponseFactory.Failed(result.Message, result.Code);
        }

        var bytes = await result.Stream.ToArrayAsync(cancellationToken);
        return ZServerResponseFactory.Ok(bytes, result.ContentType ?? format);
    }
}
