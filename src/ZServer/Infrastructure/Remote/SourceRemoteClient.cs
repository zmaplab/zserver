using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ZMap.Source;

namespace ZServer.Store;

/// <summary>
/// 使用宿主 IHttpClientFactory 的远端数据源客户端适配器。
/// </summary>
/// <param name="httpClientFactory">宿主 HTTP 客户端工厂；不得为 null。</param>
public sealed class SourceRemoteClient(IHttpClientFactory httpClientFactory) : ISourceRemoteClient
{
    private readonly IHttpClientFactory _httpClientFactory =
        httpClientFactory ?? throw new System.ArgumentNullException(nameof(httpClientFactory));

    /// <inheritdoc />
    public Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
        HttpCompletionOption completionOption, CancellationToken cancellationToken)
    {
        var httpClient = _httpClientFactory.CreateClient("ZServer.RemoteWmts");
        return httpClient.SendAsync(request, completionOption, cancellationToken);
    }
}
