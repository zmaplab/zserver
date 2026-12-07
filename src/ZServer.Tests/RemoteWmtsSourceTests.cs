using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;
using ZMap.Source;
using ZServer.Store;

namespace ZServer.Tests;

/// <summary>使用受控 HTTP 响应验证远程 WMTS 能力与瓦片读取。</summary>
public class RemoteWmtsSourceTests
{
    /// <summary>同名数据源刷新到另一 URL 后隔离瓦片与能力缓存；原 URL 的克隆仍复用缓存。</summary>
    [Fact]
    public async Task RefreshAndCloneUseDatasetSpecificTileCaches()
    {
        var name = "wmts-identity-" + Guid.NewGuid().ToString("N");
        const string secret = "test-query-secret";
        var handler = new DatasetHandler();
        using var client = new HttpClient(handler);
        var factory = new LocalFactory(client);
        var store = new SourceStore();
        JObject Config(string dataset) => new()
        {
            ["sourceSecurity"] = new JObject { ["allowedRemoteEndpoints"] = new JArray("http://localhost/") },
            ["sources"] = new JObject
            {
                [name] = new JObject
                {
                    ["provider"] = typeof(RemoteWmtsSource).AssemblyQualifiedName,
                    ["url"] = $"http://localhost/{name}?service=GetTile&dataset={dataset}&token={secret}&matrix={{0}}&row={{1}}&col={{2}}"
                }
            }
        };
        string folderA = null, folderB = null;
        try
        {
            await store.RefreshAsync([Config("A")]);
            var a = (RemoteWmtsSource)await store.FindAsync(name);
            a.HttpClientFactory = factory;
            await a.LoadAsync();
            folderA = CacheFolder(a);
            Assert.Equal(new byte[] { 1 }, (byte[])(await a.GetImageAsync("0", 0, 0)).Data);
            var clone = (RemoteWmtsSource)a.Clone();
            await clone.LoadAsync();
            Assert.Equal(new byte[] { 1 }, (byte[])(await clone.GetImageAsync("0", 0, 0)).Data);
            Assert.Equal(1, handler.TilesA);
            var equivalent = new RemoteWmtsSource(Config("A")["sources"][name]["url"].Value<string>())
            {
                Name = name + "-alias",
                AllowedEndpoints = ["http://localhost/"],
                HttpClientFactory = factory
            };
            await equivalent.LoadAsync();
            Assert.Equal(folderA, CacheFolder(equivalent));
            Assert.Equal(new byte[] { 1 }, (byte[])(await equivalent.GetImageAsync("0", 0, 0)).Data);
            Assert.Equal(1, handler.TilesA);

            await store.RefreshAsync([Config("B")]);
            var b = (RemoteWmtsSource)await store.FindAsync(name);
            b.HttpClientFactory = factory;
            await b.LoadAsync();
            folderB = CacheFolder(b);
            Assert.NotEqual(a.GridSet.Name, b.GridSet.Name);
            var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => b.GetImageAsync("0", 0, 0)));
            Assert.All(results, image => Assert.Equal(new byte[] { 2 }, (byte[])image.Data));
            var requests = handler.TilesB;
            Assert.InRange(requests, 1, 8);
            Assert.Equal(new byte[] { 2 }, (byte[])(await b.GetImageAsync("0", 0, 0)).Data);
            Assert.Equal(requests, handler.TilesB);
            Assert.Equal(1, handler.CapabilitiesA);
            Assert.Equal(1, handler.CapabilitiesB);
            Assert.NotEqual(folderA, folderB);
            Assert.DoesNotContain(secret, folderA);
            Assert.DoesNotContain(secret, folderB);
        }
        finally
        {
            if (Directory.Exists(folderA)) Directory.Delete(folderA, true);
            if (Directory.Exists(folderB)) Directory.Delete(folderB, true);
        }
    }

    /// <summary>无需外部网络即可加载能力文档并读取瓦片。</summary>
    [Fact]
    public async Task GetRemoteWmts()
    {
        var name = "wmts-local-" + Guid.NewGuid().ToString("N");
        var handler = new LocalHandler();
        using var client = new HttpClient(handler);
        var source = new RemoteWmtsSource($"http://localhost/{name}?service=GetTile&matrix={{0}}&row={{1}}&col={{2}}")
        {
            Name = name,
            AllowedEndpoints = ["http://localhost/"],
            HttpClientFactory = new LocalFactory(client)
        };
        string folder = null;
        try
        {
            await source.LoadAsync();
            folder = CacheFolder(source);
            var image = await source.GetImageAsync("0", 0, 0);
            Assert.NotNull(source.GridSet);
            Assert.Equal(new byte[] { 1, 2, 3 }, (byte[])image.Data);
            Assert.Equal(2, handler.Count);
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    private static string CacheFolder(RemoteWmtsSource source) =>
        (string)typeof(RemoteWmtsSource).GetField("_cacheFolder", BindingFlags.Instance | BindingFlags.NonPublic)
            .GetValue(source);

    private sealed class LocalFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class DatasetHandler : HttpMessageHandler
    {
        private int _tilesA, _tilesB, _capabilitiesA, _capabilitiesB;
        public int TilesA => _tilesA;
        public int TilesB => _tilesB;
        public int CapabilitiesA => _capabilitiesA;
        public int CapabilitiesB => _capabilitiesB;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var isA = request.RequestUri.Query.Contains("dataset=A", StringComparison.Ordinal);
            if (!request.RequestUri.Query.Contains("GetCapabilities", StringComparison.Ordinal))
            {
                if (isA) Interlocked.Increment(ref _tilesA); else Interlocked.Increment(ref _tilesB);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    { Content = new ByteArrayContent([isA ? (byte)1 : (byte)2]) });
            }
            if (isA) Interlocked.Increment(ref _capabilitiesA); else Interlocked.Increment(ref _capabilitiesB);
            var identifier = isA ? "gridA" : "gridB";
            var xml = $"""
                <Capabilities><Contents>
                  <Layer><BoundingBox><LowerCorner>-180 -90</LowerCorner><UpperCorner>180 90</UpperCorner></BoundingBox></Layer>
                  <TileMatrixSet><Identifier>{identifier}</Identifier><SupportedCRS>EPSG:4326</SupportedCRS>
                    <TileMatrix><Identifier>0</Identifier><ScaleDenominator>1000</ScaleDenominator>
                      <TileWidth>256</TileWidth><TileHeight>256</TileHeight><MatrixWidth>1</MatrixWidth><MatrixHeight>1</MatrixHeight>
                    </TileMatrix>
                  </TileMatrixSet>
                </Contents></Capabilities>
                """;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(xml) });
        }
    }

    private sealed class LocalHandler : HttpMessageHandler
    {
        public int Count { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Count++;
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
            HttpContent content = request.RequestUri.Query.Contains("GetCapabilities", StringComparison.Ordinal)
                ? new StringContent(xml)
                : new ByteArrayContent([1, 2, 3]);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }
}
