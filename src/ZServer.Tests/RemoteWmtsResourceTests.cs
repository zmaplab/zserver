using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using ZMap;
using ZMap.Source;

namespace ZServer.Tests;

/// <summary>
/// 验证远程 WMTS 请求的 HTTP 资源释放行为。
/// </summary>
public class RemoteWmtsResourceTests
{
    /// <summary>地图加入未预加载的远程图层时先注入 HTTP 工厂，再请求能力文档。</summary>
    [Fact]
    public async Task MapLoadsRemoteLayerUsingItsHttpFactory()
    {
        var handler = new CapabilitiesHandler();
        using var client = new HttpClient(handler);
        var name = "map-test-" + Guid.NewGuid().ToString("N");
        var source = new RemoteWmtsSource($"https://unit.test/{name}/{{0}}/{{1}}/{{2}}")
        {
            Name = name,
            AllowedEndpoints = ["https://unit.test/"]
        };
        var layer = new Layer(null, null, name, source, null) { HttpClientFactory = new TestHttpClientFactory(client) };
        try
        {
            await new Map().AddLayers([layer]);
            Assert.NotNull(source.GridSet);
            Assert.Equal(1, handler.RequestCount);
        }
        finally
        {
            var folder = (string)typeof(RemoteWmtsSource).GetField("_cacheFolder", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(source);
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    /// <summary>
    /// 能力请求失败时，响应内容也必须释放。
    /// </summary>
    [Fact]
    public async Task FailedCapabilitiesResponseDisposesContent()
    {
        var content = new TrackingContent();
        using var client = new HttpClient(new ResponseHandler(
            new HttpResponseMessage(HttpStatusCode.BadGateway)
            {
                Content = content
            }));
        var source = new RemoteWmtsSource($"https://unit.test/{Guid.NewGuid():N}/{{0}}/{{1}}/{{2}}")
        {
            Name = "unit-test",
            AllowedEndpoints = ["https://unit.test/"]
        };
        source.HttpClientFactory = new TestHttpClientFactory(client);

        await Assert.ThrowsAsync<ArgumentException>(() => source.LoadAsync());

        Assert.True(content.IsDisposed);
    }

    /// <summary>
    /// 没有注入 HTTP 工厂时应立即失败，避免创建无法管理生命周期的客户端。
    /// </summary>
    [Fact]
    public async Task MissingHttpClientFactoryFailsClearly()
    {
        var source = new RemoteWmtsSource($"https://unit.test/{Guid.NewGuid():N}/{{0}}/{{1}}/{{2}}")
        {
            Name = "unit-test",
            AllowedEndpoints = ["https://unit.test/"]
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => source.LoadAsync());
    }

    /// <summary>拒绝将远程源名称或矩阵标识作为缓存目录穿越路径。</summary>
    [Fact]
    public async Task RejectsUnsafeCacheComponents()
    {
        var source = new RemoteWmtsSource("https://unit.test/{0}/{1}/{2}") { Name = "../outside" };
        await Assert.ThrowsAsync<ArgumentException>(() => source.LoadAsync());
        await Assert.ThrowsAsync<ArgumentException>(() => source.GetImageAsync("../outside", 0, 0));
    }

    /// <summary>端点不在允许列表中时，HTTP 请求不会发出。</summary>
    [Fact]
    public async Task RejectsUnlistedEndpoint()
    {
        var source = new RemoteWmtsSource("https://unit.test/{0}/{1}/{2}")
        {
            Name = "unit-test",
            AllowedEndpoints = ["https://other.test/"]
        };
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => source.LoadAsync());
        Assert.Contains("endpoint", exception.Message);
    }

    /// <summary>取消远程请求时将取消信号传给 HTTP 处理器。</summary>
    [Fact]
    public async Task CancellationReachesHttpHandler()
    {
        var handler = new ConcurrentTileHandler(2);
        using var client = new HttpClient(handler);
        using var cancellation = new CancellationTokenSource();
        var source = new RemoteWmtsSource("https://unit.test/{0}/{1}/{2}")
        {
            Name = "unit-test",
            AllowedEndpoints = ["https://unit.test/"],
            HttpClientFactory = new TestHttpClientFactory(client)
        };
        typeof(RemoteWmtsSource).GetField("_cacheFolder", BindingFlags.Instance | BindingFlags.NonPublic)
            .SetValue(source, Path.Combine(Path.GetTempPath(), "zserver-cancel-" + Guid.NewGuid().ToString("N")));
        var pending = source.GetImageAsync("1", 0, 0, cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
    }

    /// <summary>远程瓦片超过响应大小限制时不发布缓存文件。</summary>
    [Fact]
    public async Task OversizedTileIsRejected()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"zserver-wmts-{Guid.NewGuid():N}");
        using var client = new HttpClient(new ResponseHandler(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(new byte[16 * 1024 * 1024 + 1])
        }));
        var source = new RemoteWmtsSource("https://unit.test/{0}/{1}/{2}")
        {
            Name = "unit-test",
            AllowedEndpoints = ["https://unit.test/"],
            HttpClientFactory = new TestHttpClientFactory(client)
        };
        typeof(RemoteWmtsSource).GetField("_cacheFolder", BindingFlags.Instance | BindingFlags.NonPublic)
            .SetValue(source, folder);

        await Assert.ThrowsAsync<InvalidDataException>(() => source.GetImageAsync("1", 0, 0));
        Assert.False(Directory.Exists(folder));
    }

    /// <summary>
    /// 并发下载同一瓦片时，缓存只发布完整内容，且清理所有临时文件。
    /// </summary>
    [Fact]
    public async Task ConcurrentTileRequestsPublishCompleteCacheFile()
    {
        const int requestCount = 8;
        var folder = Path.Combine(Path.GetTempPath(), $"zserver-wmts-{Guid.NewGuid():N}");
        var handler = new ConcurrentTileHandler(requestCount);
        using var client = new HttpClient(handler);
        var source = new RemoteWmtsSource("https://unit.test/{0}/{1}/{2}")
        {
            Name = "unit-test",
            AllowedEndpoints = ["https://unit.test/"],
            HttpClientFactory = new TestHttpClientFactory(client)
        };
        typeof(RemoteWmtsSource).GetField("_cacheFolder", BindingFlags.Instance | BindingFlags.NonPublic)
            .SetValue(source, folder);

        try
        {
            var results = await Task.WhenAll(Enumerable.Range(0, requestCount)
                .Select(_ => source.GetImageAsync("1", 2, 3)));
            Assert.All(results, result => Assert.Equal(handler.Bytes, (byte[])result.Data));
            Assert.Equal(handler.Bytes, await File.ReadAllBytesAsync(Path.Combine(folder, "1_3_2.png")));
            Assert.Single(Directory.GetFiles(folder));
            Assert.Equal(requestCount, handler.RequestCount);
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, true);
            }
        }
    }

    private sealed class ConcurrentTileHandler(int expectedRequests) : HttpMessageHandler
    {
        private readonly TaskCompletionSource _allStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _requestCount;
        public int RequestCount => _requestCount;
        public byte[] Bytes { get; } = Enumerable.Range(0, 65536).Select(i => (byte)i).ToArray();

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _requestCount) == expectedRequests)
            {
                _allStarted.TrySetResult();
            }

            await _allStarted.Task.WaitAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Bytes) };
        }
    }

    private sealed class CapabilitiesHandler : HttpMessageHandler
    {
        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RequestCount++;
            const string xml = """
                <Capabilities><Contents>
                  <Layer><BoundingBox><LowerCorner>-180 -90</LowerCorner><UpperCorner>180 90</UpperCorner></BoundingBox></Layer>
                  <TileMatrixSet><Identifier>world</Identifier><SupportedCRS>EPSG:4326</SupportedCRS>
                    <TileMatrix><Identifier>0</Identifier><ScaleDenominator>1000</ScaleDenominator>
                      <TileWidth>256</TileWidth><TileHeight>256</TileHeight><MatrixWidth>1</MatrixWidth><MatrixHeight>1</MatrixHeight>
                    </TileMatrix>
                  </TileMatrixSet>
                </Contents></Capabilities>
                """;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(xml) });
        }
    }

    private sealed class TestHttpClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
        {
            return client;
        }
    }

    private sealed class ResponseHandler(HttpResponseMessage response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(response);
        }
    }

    private sealed class TrackingContent : HttpContent
    {
        public bool IsDisposed { get; private set; }

        protected override Task SerializeToStreamAsync(
            Stream stream,
            TransportContext context)
        {
            return Task.CompletedTask;
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return true;
        }

        protected override void Dispose(bool disposing)
        {
            IsDisposed = true;
            base.Dispose(disposing);
        }
    }
}
