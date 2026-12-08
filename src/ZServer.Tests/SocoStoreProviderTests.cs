using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;
using Xunit;
using ZServer.Store;

namespace ZServer.Tests;

/// <summary>
/// 使用本地 HTTP 处理器验证 Soco 配置读取、签名请求和 JSON 解析，不依赖外部地址或真实凭据。
/// </summary>
public class SocoStoreProviderTests
{
    private const string ConfigurationUrl = "https://config.example.test/api/v1.configuration";
    private const string ApplicationId = "test-app-id";

    /// <summary>
    /// 验证成功的 HTTP 响应会携带签名请求头，并解析出配置文档列表。
    /// </summary>
    [Fact]
    public async Task GetConfigurationParsesSuccessfulResponse()
    {
        var secret = CreateTestSecret();
        var handler = new RecordingHandler(() => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(Encoding.UTF8.GetBytes(
                "\uFEFF{\"success\":true,\"code\":0,\"msg\":\"\",\"data\":[" +
                "{\"id\":\"1\",\"name\":\"Zserver\",\"config\":\"{\\\"layers\\\":{\\\"roads\\\":{\\\"source\\\":\\\"roads-source\\\"}}}\"}," +
                "{\"id\":\"2\",\"name\":\"empty\",\"config\":\"\"}]}\u200B"))
        });
        var provider = CreateProvider(handler, secret);

        var configurations = await provider.GetConfigurationAsync();

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(ConfigurationUrl, request.Uri.ToString());
        Assert.Equal(ApplicationId, request.Headers["AppId"]);
        Assert.False(string.IsNullOrWhiteSpace(request.Headers["Nonce"]));
        Assert.True(long.TryParse(request.Headers["Timestamp"], out _));
        // 只校验签名形状，不输出测试密钥。
        Assert.Equal(20, Convert.FromBase64String(request.Headers["Sign"]).Length);

        var configuration = Assert.Single(configurations);
        var layers = Assert.IsType<JObject>(configuration["layers"]);
        var layer = Assert.Single(layers.Properties());
        Assert.Equal("roads", layer.Name);
        Assert.Equal("roads-source", layer.Value.Value<string>("source"));
    }

    /// <summary>
    /// 验证非成功状态码返回 null，而不是抛出或返回部分配置。
    /// </summary>
    [Fact]
    public async Task GetConfigurationReturnsNullWhenServerFails()
    {
        var handler = new RecordingHandler(() => new HttpResponseMessage(HttpStatusCode.Unauthorized)
        {
            Content = new StringContent("not-a-configuration")
        });
        var provider = CreateProvider(handler, CreateTestSecret());

        var configurations = await provider.GetConfigurationAsync();

        Assert.Null(configurations);
        Assert.Single(handler.Requests);
    }

    /// <summary>
    /// 验证成功响应中的空配置项不会生成配置对象。
    /// </summary>
    [Fact]
    public async Task GetConfigurationReturnsEmptyListWhenResponseHasNoConfigurations()
    {
        var handler = new RecordingHandler(() => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"success":true,"code":0,"msg":"","data":[{}]}""")
        });
        var provider = CreateProvider(handler, CreateTestSecret());

        var configurations = await provider.GetConfigurationAsync();

        Assert.Empty(configurations);
        Assert.Single(handler.Requests);
    }

    /// <summary>
    /// 验证 Read 按 List&lt;JObject&gt; 返回配置，并区分空列表与 null。
    /// </summary>
    [Fact]
    public void ReadReturnsConfigurationList()
    {
        var configurations = SocoStoreProvider.Read("""
                                                    {
                                                        "success": true,
                                                        "code": 0,
                                                        "msg": "",
                                                        "data": [
                                                            {
                                                                "id": "67f8b2bfe84e12c3a3dd8708",
                                                                "name": "Zserver",
                                                                "description": "Zserver的配置",
                                                                "config": "{\"layers\": \"2\"}"
                                                            }
                                                        ]
                                                    }
                                                    """);
        var configuration = Assert.Single(configurations);
        Assert.Equal("2", configuration.Value<string>("layers"));

        Assert.Empty(SocoStoreProvider.Read("""
                                            {
                                                "success": true,
                                                "code": 0,
                                                "msg": "",
                                                "data": [{}]
                                            }
                                            """));
        Assert.Null(SocoStoreProvider.Read("""
                                           {
                                               "success": true,
                                               "code": 0,
                                               "msg": "",
                                               "data": []
                                           }
                                           """));
        Assert.Null(SocoStoreProvider.Read(null));
        Assert.Null(SocoStoreProvider.Read(""));
    }

    private static string CreateTestSecret()
        => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private static SocoStoreProvider CreateProvider(HttpMessageHandler handler, string secret)
        => new(ConfigurationUrl,
            new StoreConfigOptions
            {
                AppId = ApplicationId,
                AppSecret = secret
            },
            new StubHttpClientFactory(handler),
            NullLogger<SocoStoreProvider>.Instance);

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, false);
    }

    private sealed class RecordingHandler(Func<HttpResponseMessage> responseFactory) : HttpMessageHandler
    {
        public List<CapturedRequest> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var headers = request.Headers.ToDictionary(header => header.Key,
                header => string.Join(",", header.Value), StringComparer.OrdinalIgnoreCase);
            Requests.Add(new CapturedRequest(request.Method, request.RequestUri!, headers));
            return Task.FromResult(responseFactory());
        }
    }

    private sealed record CapturedRequest(HttpMethod Method, Uri Uri, IReadOnlyDictionary<string, string> Headers);
}
