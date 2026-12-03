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
            Name = "unit-test"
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
            Name = "unit-test"
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => source.LoadAsync());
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
