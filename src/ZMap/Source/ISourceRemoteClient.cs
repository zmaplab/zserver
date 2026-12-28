using System.Net.Http;
using System.Threading;

namespace ZMap.Source;

/// <summary>
/// 远端数据源访问 HTTP 资源的最小端口。
/// </summary>
/// <remarks>
/// 核心读取契约不依赖宿主的 HTTP 依赖注入方式；宿主负责创建并持有具体实现。
/// 调用方负责释放返回的响应。
/// </remarks>
public interface ISourceRemoteClient
{
    /// <summary>
    /// 发送远端数据源请求。
    /// </summary>
    /// <param name="request">请求消息；调用方负责释放。</param>
    /// <param name="completionOption">响应读取完成选项。</param>
    /// <param name="cancellationToken">请求取消信号。</param>
    /// <returns>远端响应；调用方负责释放。</returns>
    Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, HttpCompletionOption completionOption,
        CancellationToken cancellationToken);
}
