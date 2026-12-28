using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Orleans;
using Orleans.Concurrency;
using ZMap.Extensions;
using ZServer.Interfaces;
using ZServer.Interfaces.WMTS;
using ZServer.Protocol;
using ZServer.Runtime;

namespace ZServer.Grains.WMTS;

/// <summary>WMTS 能力文档 Grain 适配器，将能力文档请求转交给运行时协议服务。</summary>
/// <remarks>能力文档 Grain 不保存状态，允许重入和无状态 worker 并发生成能力文档；瓦片调度保持独立。</remarks>
[Reentrant]
[StatelessWorker]
public class WmtsCapabilitiesGrain(RuntimeWmtsRenderService runtimeWmts) : Grain, IWmtsCapabilitiesGrain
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
}
