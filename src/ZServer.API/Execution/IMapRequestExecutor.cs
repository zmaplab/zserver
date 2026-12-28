using System.Threading;
using System.Threading.Tasks;
using ZServer.Protocol;

namespace ZServer.API.Execution;

/// <summary>WMS 应用层请求执行端口；由组合根根据部署模式选择具体实现。</summary>
public interface IMapRequestExecutor
{
    /// <summary>执行 GetMap 请求。</summary>
    /// <param name="request">强类型 GetMap 请求。</param>
    /// <param name="cancellationToken">请求取消信号。</param>
    /// <returns>可写回 HTTP 的执行结果。</returns>
    Task<MapRequestResult> GetMapAsync(WmsGetMapRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>执行 GetFeatureInfo 请求。</summary>
    /// <param name="request">强类型 GetFeatureInfo 请求。</param>
    /// <param name="cancellationToken">请求取消信号。</param>
    /// <returns>可写回 HTTP 的执行结果。</returns>
    Task<MapRequestResult> GetFeatureInfoAsync(WmsFeatureInfoRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>执行 GetCapabilities 请求。</summary>
    /// <param name="request">强类型能力文档请求。</param>
    /// <param name="cancellationToken">请求取消信号。</param>
    /// <returns>可写回 HTTP 的执行结果。</returns>
    Task<MapRequestResult> GetCapabilitiesAsync(CapabilitiesRequest request,
        CancellationToken cancellationToken = default);
}
