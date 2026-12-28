using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using ZMap.Source;
using ZMap.Source.Wmts;

namespace ZServer.Tests;

/// <summary>
/// 验证远程 WMTS 请求的 HTTP 资源释放行为。
/// </summary>
public class RemoteWmtsResourceTests
{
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
        source.RemoteClient = new TestHttpClientFactory(client);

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
            RemoteClient = new TestHttpClientFactory(client)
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
            RemoteClient = new TestHttpClientFactory(client)
        };
        typeof(RemoteWmtsSource).GetField("_cacheFolder", BindingFlags.Instance | BindingFlags.NonPublic)
            .SetValue(source, folder);

        await Assert.ThrowsAsync<InvalidDataException>(() => source.GetImageAsync("1", 0, 0));
        Assert.False(Directory.Exists(folder));
    }

    /// <summary>远端缺瓦片与服务失败必须区分，两者都不发布缓存文件。</summary>
    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.BadGateway)]
    public async Task MissingTileAndUpstreamFailureAreDistinct(HttpStatusCode status)
    {
        var folder = Path.Combine(Path.GetTempPath(), $"zserver-wmts-status-{Guid.NewGuid():N}");
        using var client = new HttpClient(new ResponseHandler(new HttpResponseMessage(status)));
        using var source = new RemoteWmtsSource("https://unit.test/{0}/{1}/{2}")
        {
            Name = "unit-test", AllowedEndpoints = ["https://unit.test/"],
            RemoteClient = new TestHttpClientFactory(client)
        };
        typeof(RemoteWmtsSource).GetField("_cacheFolder", BindingFlags.Instance | BindingFlags.NonPublic)
            .SetValue(source, folder);
        if (status == HttpStatusCode.NotFound)
            Assert.Null(await source.GetImageAsync("1", 0, 0));
        else
            await Assert.ThrowsAsync<HttpRequestException>(() => source.GetImageAsync("1", 0, 0));
        Assert.False(Directory.Exists(folder));
    }

    /// <summary>空响应不能发布为空瓦片缓存。</summary>
    [Fact]
    public async Task EmptySuccessfulTileIsRejected()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"zserver-wmts-empty-{Guid.NewGuid():N}");
        using var client = new HttpClient(new ResponseHandler(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent([])
        }));
        using var source = new RemoteWmtsSource("https://unit.test/{0}/{1}/{2}")
        {
            Name = "unit-test", AllowedEndpoints = ["https://unit.test/"],
            RemoteClient = new TestHttpClientFactory(client)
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
            RemoteClient = new TestHttpClientFactory(client)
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

    private sealed class TestHttpClientFactory(HttpClient client) : IHttpClientFactory, ISourceRemoteClient
    {
        public HttpClient CreateClient(string name)
        {
            return client;
        }

        public Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            HttpCompletionOption completionOption, CancellationToken cancellationToken)
        {
            return client.SendAsync(request, completionOption, cancellationToken);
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
