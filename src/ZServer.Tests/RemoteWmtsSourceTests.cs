using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;
using ZMap.Engine.Runtime;
using ZMap.Model;
using ZMap.Source;
using ZMap.Source.Wmts;
using ZMap.Configuration;
using ZServer.Secrets;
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
        JObject Config(string dataset) => new()
        {
            ["sourceSecurity"] = new JObject { ["allowedRemoteEndpoints"] = new JArray("http://localhost/") },
            ["sources"] = new JObject
            {
                [name] = new JObject
                {
                    ["provider"] = typeof(RemoteWmtsSource).AssemblyQualifiedName,
                    ["url"] = $"http://localhost/{name}?service=GetTile&dataset={dataset}&token={secret}&LAYER=base&STYLE=default&FORMAT=image/png&TILEMATRIXSET=grid{dataset}&matrix={{0}}&row={{1}}&col={{2}}",
                    ["layer"] = "base",
                    ["style"] = "default",
                    ["format"] = "image/png",
                    ["matrixSet"] = "grid" + dataset
                }
            },
            ["layers"] = new JObject { [name] = new JObject { ["source"] = name } }
        };
        async Task<RuntimeSnapshot> Build(List<JObject> configurations, long version, CancellationToken cancellationToken)
        {
            var store = new ConfigurationModelStore([new WmtsSourceProvider()], new EnvironmentSecretResolver(), new SourceRemoteClient(factory));
            var model = await store.BuildAsync(configurations, cancellationToken);
            return new RuntimeSnapshotBuilder().Build(model, version);
        }
        async Task<ISpatialTileReader> Open(RuntimeSnapshotLease lease)
        {
            var source = lease.Snapshot.Layers[name].SourceBinding;
            return Assert.IsAssignableFrom<ISpatialTileReader>(await source.Provider.OpenAsync(
                source.Definition, source.Info, source.OpenContext, CancellationToken.None));
        }
        static Task<ImageData> Read(ISpatialTileReader reader) => reader.ReadAsync(
            new TileReadRequest(reader.GridSet.Name, "0", 0, 0, "image/png"), CancellationToken.None);

        using var snapshots = new TestRuntimeSnapshots(Build);
        await snapshots.PublishAsync([Config("A")]);
        using var oldLease = snapshots.Acquire();
        await using var a = await Open(oldLease);
        await using var clone = await Open(oldLease);
        Assert.Equal(new byte[] { 1 }, (byte[])(await Read(a)).Data);
        var folderA = CacheFolder(ReaderSource(a));
        Assert.Equal(new byte[] { 1 }, (byte[])(await Read(clone)).Data);
        Assert.Equal(1, handler.TilesA);

        handler.ValueA = 3;
        using var equivalentSnapshots = new TestRuntimeSnapshots(Build);
        await equivalentSnapshots.PublishAsync([Config("A")]);
        using var equivalentLease = equivalentSnapshots.Acquire();
        await using var equivalent = await Open(equivalentLease);
        Assert.Equal(new byte[] { 3 }, (byte[])(await Read(equivalent)).Data);
        var folderEquivalent = CacheFolder(ReaderSource(equivalent));
        Assert.NotEqual(folderA, folderEquivalent);
        Assert.Equal(new byte[] { 1 }, (byte[])(await Read(clone)).Data);
        Assert.Equal(2, handler.TilesA);
        await equivalent.DisposeAsync();
        equivalentLease.Dispose();
        equivalentSnapshots.Dispose();
        Assert.False(Directory.Exists(folderEquivalent));

        await snapshots.PublishAsync([Config("B")]);
        using var currentLease = snapshots.Acquire();
        await using var b = await Open(currentLease);
        Assert.NotEqual(a.GridSet.Name, b.GridSet.Name);
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Read(b)));
        Assert.All(results, image => Assert.Equal(new byte[] { 2 }, (byte[])image.Data));
        var folderB = CacheFolder(ReaderSource(b));
        var requests = handler.TilesB;
        Assert.InRange(requests, 1, 8);
        Assert.Equal(new byte[] { 2 }, (byte[])(await Read(b)).Data);
        Assert.Equal(requests, handler.TilesB);
        Assert.Equal(2, handler.CapabilitiesA);
        Assert.Equal(1, handler.CapabilitiesB);
        Assert.NotEqual(folderA, folderB);
        Assert.DoesNotContain(secret, folderA);
        Assert.DoesNotContain(secret, folderB);
        await a.DisposeAsync();
        await clone.DisposeAsync();
        oldLease.Dispose();
        Assert.False(Directory.Exists(folderA));
        await b.DisposeAsync();
        currentLease.Dispose();
        snapshots.Dispose();
        Assert.False(Directory.Exists(folderB));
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
            RemoteClient = new LocalFactory(client)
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

    /// <summary>配置的矩阵集与能力文档中当前可解析的矩阵集不一致时，发现阶段明确拒绝。</summary>
    [Fact]
    public async Task ProviderRejectsDifferentConfiguredMatrixSet()
    {
        using var client = new HttpClient(new LocalHandler());
        using var provider = new WmtsSourceProvider();
        var definition = new RemoteSourceDefinition
        {
            Id = "remote", Name = "remote", Protocol = RemoteSourceProtocol.Wmts,
            Url = "http://localhost/tile?service=GetTile&TILEMATRIXSET=not-advertised&matrix={0}&row={1}&col={2}",
            MatrixSet = "not-advertised"
        };
        var context = new SourceOpenContext(null, null, ["http://localhost/"], new LocalFactory(client));

        var error = await Assert.ThrowsAsync<ModelValidationException>(() =>
            provider.DiscoverAsync(definition, context, CancellationToken.None));
        Assert.Equal("sources.remote.matrixSet", error.Path);
    }

    /// <summary>矩阵集不匹配通过配置候选边界时保留数据源字段路径。</summary>
    [Fact]
    public async Task CandidateRejectsDifferentConfiguredMatrixSet()
    {
        using var client = new HttpClient(new LocalHandler());
        var config = JObject.Parse("""
            {
              "sourceSecurity":{"allowedRemoteEndpoints":["http://localhost/"]},
              "sources":{"remote":{"provider":"wmts","url":"http://localhost/tile?service=GetTile&TILEMATRIXSET=not-advertised&LAYER=base&STYLE=default&FORMAT=image%2Fpng&matrix={z}&row={y}&col={x}",
                                   "layer":"base","style":"default","matrixSet":"not-advertised","format":"image/png"}},
              "layers":{"roads":{"source":"remote","styleGroups":[]}}
            }
            """);
        var store = new ConfigurationModelStore([new WmtsSourceProvider()], new EnvironmentSecretResolver(),
            new SourceRemoteClient(new LocalFactory(client)));
        var error = await Assert.ThrowsAsync<ModelValidationException>(() => store.BuildAsync([config]));
        Assert.True(error.Path == "sources.remote.matrixSet", $"{error.Path}: {error.Message}");
    }

    /// <summary>旧 WMTS 配置省略数据集字段时沿用 URL 中的 LAYER、STYLE、TILEMATRIXSET 和 FORMAT。</summary>
    [Fact]
    public async Task LegacyUrlDatasetParametersAreUsedWhenOmitted()
    {
        var capabilities = RegionalCapabilities
            .Replace("<Identifier>roads</Identifier>", "<Identifier>roads</Identifier><Style><Identifier>default</Identifier></Style>",
                StringComparison.Ordinal)
            .Replace("<Format>image/png</Format>", "<Format>tiles</Format>", StringComparison.Ordinal);
        var handler = new CapabilityHandler(capabilities);
        var config = JObject.Parse("""
            {
              "sources":{"remote":{"provider":"wmts","url":"http://localhost/tile?service=GetTile&TILEMATRIXSET=regional&LAYER=roads&STYLE=default&FORMAT=tiles&matrix={z}&row={y}&col={x}"}},
              "layers":{"roads":{"source":"remote"}}
            }
            """);
        using var client = new HttpClient(handler);
        var store = new ConfigurationModelStore([new WmtsSourceProvider()],
            new EnvironmentSecretResolver(), new SourceRemoteClient(new LocalFactory(client)));
        var model = await store.BuildAsync([config]);
        try
        {
            Assert.Equal("tiles", model.Sources.SourceInfos["remote"].Format);
        }
        finally
        {
            model.Sources.Dispose();
        }
    }

    /// <summary>端点档案在候选发现和打开 Reader 时均可用，无需外部服务。</summary>
    [Fact]
    public async Task CandidateDiscoversSourceUsingEndpointProfile()
    {
        var handler = new LocalHandler();
        using var client = new HttpClient(handler);
        var config = JObject.Parse("""
            {
              "sourceSecurity":{"allowedRemoteEndpoints":["http://localhost/"]},
              "remoteEndpointProfiles":{"ep":{"baseUri":"http://localhost/tiles/"}},
              "sources":{"remote":{"provider":"wmts","endpointProfileId":"ep",
                                   "layer":"base","style":"default","matrixSet":"world","format":"image/png"}},
              "layers":{"roads":{"source":"remote","styleGroups":[]}}
            }
            """);
        var store = new ConfigurationModelStore([new WmtsSourceProvider()], new EnvironmentSecretResolver(),
            new SourceRemoteClient(new LocalFactory(client)));
        var model = await store.BuildAsync([config]);
        try
        {
            Assert.Equal("ep", model.Sources.CreateOpenContext("remote").RemoteEndpoint.Id);
            Assert.Equal("world", model.Sources.SourceInfos["remote"].GridSet);
            Assert.Equal(1, handler.Count);
        }
        finally
        {
            model.Sources.Dispose();
        }
    }

    /// <summary>不支持的端点请求策略必须在发起 HTTP 请求前拒绝。</summary>
    [Fact]
    public async Task CandidateRejectsUnsupportedEndpointPolicyBeforeRequest()
    {
        var handler = new LocalHandler();
        using var client = new HttpClient(handler);
        var config = JObject.Parse("""
            {
              "sourceSecurity":{"allowedRemoteEndpoints":["http://localhost/"]},
              "remoteEndpointProfiles":{"ep":{"baseUri":"http://localhost/tiles/","requestTimeout":5}},
              "sources":{"remote":{"provider":"wmts","endpointProfileId":"ep",
                                   "layer":"base","style":"default","matrixSet":"world","format":"image/png"}},
              "layers":{"roads":{"source":"remote","styleGroups":[]}}
            }
            """);
        var store = new ConfigurationModelStore([new WmtsSourceProvider()], new EnvironmentSecretResolver(),
            new SourceRemoteClient(new LocalFactory(client)));
        var error = await Assert.ThrowsAsync<ModelValidationException>(() => store.BuildAsync([config]));
        Assert.Equal("sources.remote.provider", error.Path);
        Assert.Equal(0, handler.Count);
    }

    /// <summary>旧 URL 中冲突、重复或动态矩阵集参数不得绕过候选检查。</summary>
    [Theory]
    [InlineData("world", "TILEMATRIXSET=other", 0)]
    [InlineData(null, "tilematrixset=other", 1)]
    [InlineData("world", "TILEMATRIXSET=world&tilematrixset=world", 0)]
    [InlineData("world", "TILEMATRIXSET={z}", 0)]
    [InlineData(" ", "TILEMATRIXSET=other", 0)]
    public async Task ProviderRejectsAmbiguousUrlMatrixSet(string configured, string matrixQuery, int expectedRequests)
    {
        var handler = new LocalHandler();
        using var client = new HttpClient(handler);
        using var provider = new WmtsSourceProvider();
        var definition = new RemoteSourceDefinition
        {
            Id = "remote", Name = "remote", Protocol = RemoteSourceProtocol.Wmts,
            Url = "http://localhost/tile?service=GetTile&" + matrixQuery + "&matrix={z}&row={y}&col={x}",
            MatrixSet = configured
        };
        var context = new SourceOpenContext(null, null, ["http://localhost/"], new LocalFactory(client));
        var error = await Assert.ThrowsAsync<ModelValidationException>(() =>
            provider.DiscoverAsync(definition, context, CancellationToken.None));
        Assert.Equal(configured == " " ? "sources.remote.matrixSet" : "sources.remote.url", error.Path);
        Assert.Equal(expectedRequests, handler.Count);
    }

    /// <summary>旧 URL 的大小写和百分号编码不影响合法矩阵集匹配。</summary>
    [Fact]
    public async Task ProviderAcceptsMatchingEncodedUrlMatrixSet()
    {
        using var client = new HttpClient(new LocalHandler());
        using var provider = new WmtsSourceProvider();
        var definition = new RemoteSourceDefinition
        {
            Id = "remote", Name = "remote", Protocol = RemoteSourceProtocol.Wmts,
            Url = "http://localhost/tile?service=GetTile&tilematrixset=%77orld&matrix={z}&row={y}&col={x}",
            MatrixSet = "world"
        };
        var context = new SourceOpenContext(null, null, ["http://localhost/"], new LocalFactory(client));
        var info = await provider.DiscoverAsync(definition, context, CancellationToken.None);
        Assert.Equal("world", info.GridSet);
    }

    /// <summary>多图层能力文档按配置选择区域矩阵，读取时使用其真实原点和行列。</summary>
    [Fact]
    public async Task ProviderUsesConfiguredRegionalMatrixAndOrigin()
    {
        var handler = new CapabilityHandler(RegionalCapabilities);
        using var client = new HttpClient(handler);
        using var provider = new WmtsSourceProvider();
        var definition = new RemoteSourceDefinition
        {
            Id = "remote", Name = "remote", Protocol = RemoteSourceProtocol.Wmts, Layer = "roads",
            Url = "http://localhost/tile?service=GetTile&TILEMATRIXSET=regional&LAYER=roads&FORMAT=image%2Fpng&matrix={z}&row={y}&col={x}",
            MatrixSet = "regional", Format = "image/png"
        };
        var context = new SourceOpenContext(null, null, ["http://localhost/"], new LocalFactory(client));
        var info = await provider.DiscoverAsync(definition, context, CancellationToken.None);
        await using var sourceReader = await provider.OpenAsync(definition, info, context, CancellationToken.None);
        var reader = Assert.IsAssignableFrom<ISpatialTileReader>(sourceReader);
        var tile = reader.GridSet.GetEnvelope("level-0", 1, 2).Extent;
        Assert.Equal(1256, tile.MinX, 6);
        Assert.Equal(1512, tile.MaxX, 6);
        Assert.Equal(4232, tile.MinY, 6);
        Assert.Equal(4488, tile.MaxY, 6);
        var image = await reader.ReadAsync(new TileReadRequest("regional", "level-0", 1, 2, "image/png"),
            CancellationToken.None);
        Assert.NotNull(image);
        Assert.Contains("matrix=level-0", handler.LastTileQuery, StringComparison.Ordinal);
        Assert.Contains("row=2", handler.LastTileQuery, StringComparison.Ordinal);
        Assert.Contains("col=1", handler.LastTileQuery, StringComparison.Ordinal);
    }

    /// <summary>EPSG:4326 能力文档的纬度、经度轴顺序转换为内部 X/Y 原点。</summary>
    [Fact]
    public async Task GeographicMatrixOriginUsesEpsgAxisOrder()
    {
        var xml = RegionalCapabilities.Replace("EPSG:3857", "urn:ogc:def:crs:EPSG::4326", StringComparison.Ordinal)
            .Replace("<TopLeftCorner>1000 5000</TopLeftCorner>", "<TopLeftCorner>45 120</TopLeftCorner>",
                StringComparison.Ordinal);
        using var client = new HttpClient(new CapabilityHandler(xml));
        using var provider = new WmtsSourceProvider();
        var definition = new RemoteSourceDefinition
        {
            Id = "remote", Name = "remote", Protocol = RemoteSourceProtocol.Wmts, Layer = "roads",
            Url = "http://localhost/tile?service=GetTile&TILEMATRIXSET=regional&LAYER=roads&FORMAT=image%2Fpng&matrix={z}&row={y}&col={x}",
            MatrixSet = "regional", Format = "image/png"
        };
        var context = new SourceOpenContext(null, null, ["http://localhost/"], new LocalFactory(client));
        var info = await provider.DiscoverAsync(definition, context, CancellationToken.None);
        await using var sourceReader = await provider.OpenAsync(definition, info, context, CancellationToken.None);
        var grid = Assert.IsAssignableFrom<ISpatialTileReader>(sourceReader).GridSet;
        var originTile = grid.GetEnvelope("level-0", 0, 0).Extent;
        Assert.Equal(120, originTile.MinX, 8);
        Assert.Equal(45, originTile.MaxY, 8);
    }

    /// <summary>带 OGC 命名空间的数值按固定区域性解析，不能受主机区域设置影响。</summary>
    [Fact]
    public void NamespacedCapabilityCoordinatesUseInvariantCulture()
    {
        const string xml = """
            <wmts:Capabilities xmlns:wmts="http://www.opengis.net/wmts/1.0" xmlns:ows="http://www.opengis.net/ows/1.1">
              <wmts:Contents>
                <wmts:Layer><ows:Identifier>roads</ows:Identifier>
                  <wmts:Style><ows:Identifier>default</ows:Identifier></wmts:Style>
                  <wmts:Format>image/png</wmts:Format>
                  <wmts:TileMatrixSetLink><wmts:TileMatrixSet>regional</wmts:TileMatrixSet></wmts:TileMatrixSetLink>
                </wmts:Layer>
                <wmts:TileMatrixSet><ows:Identifier>regional</ows:Identifier><ows:SupportedCRS>EPSG:3857</ows:SupportedCRS>
                  <wmts:TileMatrix><ows:Identifier>0</ows:Identifier><wmts:ScaleDenominator>3571.4285714285716</wmts:ScaleDenominator>
                    <wmts:TopLeftCorner>1000.5 5000.25</wmts:TopLeftCorner>
                    <wmts:TileWidth>256</wmts:TileWidth><wmts:TileHeight>256</wmts:TileHeight>
                    <wmts:MatrixWidth>1</wmts:MatrixWidth><wmts:MatrixHeight>1</wmts:MatrixHeight>
                  </wmts:TileMatrix>
                </wmts:TileMatrixSet>
              </wmts:Contents>
            </wmts:Capabilities>
            """;
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var metadata = WmtsCapabilityGrid.Parse(xml, "remote", "roads", "regional", "default", "image/png");
            Assert.Equal(1000.5, metadata.GridSet.Extent.MinX, 6);
            Assert.Equal(5000.25, metadata.GridSet.Extent.MaxY, 6);
        }
        finally { CultureInfo.CurrentCulture = original; }
    }

    /// <summary>路径式旧模板无法核对实际矩阵集时，不能把它当作已验证配置。</summary>
    [Fact]
    public async Task ProviderRejectsUnverifiablePathMatrixSet()
    {
        var handler = new LocalHandler();
        using var client = new HttpClient(handler);
        using var provider = new WmtsSourceProvider();
        var definition = new RemoteSourceDefinition
        {
            Id = "remote", Name = "remote", Protocol = RemoteSourceProtocol.Wmts,
            Url = "http://localhost/wmts/other/{z}/{y}/{x}?service=GetTile", MatrixSet = "world"
        };
        var context = new SourceOpenContext(null, null, ["http://localhost/"], new LocalFactory(client));
        var error = await Assert.ThrowsAsync<ModelValidationException>(() =>
            provider.DiscoverAsync(definition, context, CancellationToken.None));
        Assert.Equal("sources.remote.url", error.Path);
        Assert.Equal(0, handler.Count);
    }

    /// <summary>旧 URL 的图层、样式或格式与配置不一致时，不得访问远端。</summary>
    [Theory]
    [InlineData("LAYER=other&STYLE=default&FORMAT=image%2Fpng")]
    [InlineData("LAYER=roads&STYLE=other&FORMAT=image%2Fpng")]
    [InlineData("LAYER=roads&STYLE=default&FORMAT=image%2Fjpeg")]
    [InlineData("STYLE=default&FORMAT=image%2Fpng")]
    public async Task ProviderRejectsUrlDatasetMismatch(string datasetQuery)
    {
        var handler = new CapabilityHandler(RegionalCapabilities);
        using var client = new HttpClient(handler);
        using var provider = new WmtsSourceProvider();
        var definition = new RemoteSourceDefinition
        {
            Id = "remote", Name = "remote", Protocol = RemoteSourceProtocol.Wmts,
            Layer = "roads", Style = "default", Format = "image/png", MatrixSet = "regional",
            Url = "http://localhost/tile?service=GetTile&TILEMATRIXSET=regional&" + datasetQuery +
                  "&matrix={z}&row={y}&col={x}"
        };
        var context = new SourceOpenContext(null, null, ["http://localhost/"], new LocalFactory(client));
        var error = await Assert.ThrowsAsync<ModelValidationException>(() =>
            provider.DiscoverAsync(definition, context, CancellationToken.None));
        Assert.Equal("sources.remote.url", error.Path);
        Assert.Equal(0, handler.Requests);
    }

    /// <summary>未链接的矩阵集与缺失原点的矩阵不能作为候选发布。</summary>
    [Theory]
    [InlineData("unlinked")]
    [InlineData("missing-origin")]
    [InlineData("changing-origin")]
    [InlineData("style")]
    [InlineData("format")]
    [InlineData("limits")]
    [InlineData("duplicate-link")]
    public async Task ProviderRejectsUnrepresentableMatrixMetadata(string mode)
    {
        var xml = mode switch
        {
            "unlinked" => RegionalCapabilities.Replace("<TileMatrixSet>regional</TileMatrixSet>",
                "<TileMatrixSet>other</TileMatrixSet>", StringComparison.Ordinal),
            "missing-origin" => RegionalCapabilities.Replace("<TopLeftCorner>1000 5000</TopLeftCorner>",
                "", StringComparison.Ordinal),
            "limits" => RegionalCapabilities.Replace("<TileMatrixSet>regional</TileMatrixSet></TileMatrixSetLink>",
                "<TileMatrixSet>regional</TileMatrixSet><TileMatrixSetLimits/></TileMatrixSetLink>",
                StringComparison.Ordinal),
            "duplicate-link" => RegionalCapabilities.Replace("<TileMatrixSet>regional</TileMatrixSet></TileMatrixSetLink>",
                "<TileMatrixSet>regional</TileMatrixSet></TileMatrixSetLink><TileMatrixSetLink><TileMatrixSet>regional</TileMatrixSet></TileMatrixSetLink>",
                StringComparison.Ordinal),
            "changing-origin" => RegionalCapabilities.Replace("</TileMatrixSet></Contents>", """
                <TileMatrix><Identifier>level-1</Identifier><ScaleDenominator>7142.857142857143</ScaleDenominator>
                <TopLeftCorner>1001 5000</TopLeftCorner><TileWidth>256</TileWidth><TileHeight>256</TileHeight>
                <MatrixWidth>1</MatrixWidth><MatrixHeight>2</MatrixHeight></TileMatrix></TileMatrixSet></Contents>
                """, StringComparison.Ordinal),
            _ => RegionalCapabilities
        };
        using var client = new HttpClient(new CapabilityHandler(xml));
        using var provider = new WmtsSourceProvider();
        var definition = new RemoteSourceDefinition
        {
            Id = "remote", Name = "remote", Protocol = RemoteSourceProtocol.Wmts, Layer = "roads",
            Url = "http://localhost/tile?service=GetTile&TILEMATRIXSET=regional&LAYER=roads&" +
                  (mode == "style" ? "STYLE=missing&" : "") +
                  (mode == "format" ? "FORMAT=image%2Fjpeg" : "FORMAT=image%2Fpng") + "&matrix={z}&row={y}&col={x}",
            MatrixSet = "regional", Format = mode == "format" ? "image/jpeg" : "image/png",
            Style = mode == "style" ? "missing" : null
        };
        var context = new SourceOpenContext(null, null, ["http://localhost/"], new LocalFactory(client));
        var error = await Assert.ThrowsAsync<ModelValidationException>(() =>
            provider.DiscoverAsync(definition, context, CancellationToken.None));
        Assert.Equal(mode == "style" ? "sources.remote.style" : mode == "format"
            ? "sources.remote.format" : "sources.remote.matrixSet", error.Path);
    }

    private const string RegionalCapabilities = """
        <Capabilities><Contents>
          <Layer><Identifier>other-layer</Identifier><TileMatrixSetLink><TileMatrixSet>other</TileMatrixSet></TileMatrixSetLink></Layer>
          <Layer><Identifier>roads</Identifier><Format>image/png</Format><TileMatrixSetLink><TileMatrixSet>regional</TileMatrixSet></TileMatrixSetLink></Layer>
          <TileMatrixSet><Identifier>other</Identifier><SupportedCRS>EPSG:3857</SupportedCRS>
            <TileMatrix><Identifier>0</Identifier><ScaleDenominator>3571.4285714285716</ScaleDenominator>
              <TopLeftCorner>0 0</TopLeftCorner><TileWidth>256</TileWidth><TileHeight>256</TileHeight>
              <MatrixWidth>1</MatrixWidth><MatrixHeight>1</MatrixHeight></TileMatrix>
          </TileMatrixSet>
          <TileMatrixSet><Identifier>regional</Identifier><SupportedCRS>EPSG:3857</SupportedCRS>
            <TileMatrix><Identifier>level-0</Identifier><ScaleDenominator>3571.4285714285716</ScaleDenominator>
              <TopLeftCorner>1000 5000</TopLeftCorner><TileWidth>256</TileWidth><TileHeight>256</TileHeight>
              <MatrixWidth>2</MatrixWidth><MatrixHeight>3</MatrixHeight></TileMatrix>
          </TileMatrixSet></Contents></Capabilities>
        """;

    private sealed class CapabilityHandler(string xml) : HttpMessageHandler
    {
        public string LastTileQuery { get; private set; }
        public int Requests { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests++;
            if (request.RequestUri.Query.Contains("GetCapabilities", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(xml) });
            LastTileQuery = request.RequestUri.Query;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) });
        }
    }

    /// <summary>预填网格配置不能绕过远端能力文档验证。</summary>
    [Fact]
    public async Task PreconfiguredGridStillLoadsRemoteCapabilities()
    {
        var name = "wmts-grid-" + Guid.NewGuid().ToString("N");
        var handler = new LocalHandler();
        using var client = new HttpClient(handler);
        using var source = new RemoteWmtsSource($"http://localhost/{name}?service=GetTile&matrix={{0}}&row={{1}}&col={{2}}")
        {
            Name = name,
            AllowedEndpoints = ["http://localhost/"],
            RemoteClient = new LocalFactory(client),
            GridSet = new ZMap.TileGrid.GridSet { Name = "injected" }
        };
        await source.LoadAsync();
        Assert.Equal(1, handler.Count);
        Assert.Equal("world", source.GridSet.Name);
    }

    /// <summary>同一 URL 的能力文档变化后，新版本使用新网格，已加载的旧版本仍保留旧网格。</summary>
    /// <returns>异步验证任务。</returns>
    [Fact]
    public async Task SameUrlCapabilitiesRemainIsolatedAcrossVersions()
    {
        var handler = new DatasetHandler();
        using var client = new HttpClient(handler);
        var factory = new LocalFactory(client);
        const string url = "http://localhost/tile?dataset=A&service=GetTile&LAYER=base&STYLE=default&FORMAT=image/png&TILEMATRIXSET=gridA&matrix={0}&row={1}&col={2}";
        using var snapshots = new TestRuntimeSnapshots(async (configurations, version, cancellationToken) =>
        {
            var store = new ConfigurationModelStore([new WmtsSourceProvider()], new EnvironmentSecretResolver(), new SourceRemoteClient(factory));
            var model = await store.BuildAsync(configurations, cancellationToken);
            return new RuntimeSnapshotBuilder().Build(model, version);
        });
        var config = new JObject
        {
            ["sourceSecurity"] = new JObject { ["allowedRemoteEndpoints"] = new JArray("http://localhost/") },
            ["sources"] = new JObject { ["remote"] = new JObject
            {
                ["provider"] = typeof(RemoteWmtsSource).AssemblyQualifiedName,
                ["url"] = url,
                ["layer"] = "base",
                ["style"] = "default",
                ["matrixSet"] = "gridA",
                ["format"] = "image/png"
            } },
            ["layers"] = new JObject { ["remote"] = new JObject { ["source"] = "remote" } }
        };
        await snapshots.PublishAsync([config]);
        using var oldLease = snapshots.Acquire();
        handler.ScaleA = 2000;
        await snapshots.PublishAsync([config]);
        using var currentLease = snapshots.Acquire();
        var oldSource = oldLease.Snapshot.Layers["remote"].SourceBinding;
        var newSource = currentLease.Snapshot.Layers["remote"].SourceBinding;
        await using var old = (ISpatialTileReader)await oldSource.Provider.OpenAsync(
            oldSource.Definition, oldSource.Info, oldSource.OpenContext, CancellationToken.None);
        await using var current = (ISpatialTileReader)await newSource.Provider.OpenAsync(
            newSource.Definition, newSource.Info, newSource.OpenContext, CancellationToken.None);
        Assert.NotEqual(oldLease.Snapshot.Version, currentLease.Snapshot.Version);
        Assert.Equal(1000, old.GridSet.GridLevels["0"].ScaleDenominator);
        Assert.Equal(2000, current.GridSet.GridLevels["0"].ScaleDenominator);
        Assert.Equal(2, handler.CapabilitiesA);
    }

    /// <summary>原型替换和 Provider 释放后，已打开的 Reader 仍持有原版本缓存直到自身释放。</summary>
    /// <returns>异步生命周期验证任务。</returns>
    [Fact]
    public async Task ProviderReaderSurvivesPrototypeReplacementAndDisposal()
    {
        var handler = new DatasetHandler();
        using var client = new HttpClient(handler);
        using var provider = new WmtsSourceProvider();
        var definition = new RemoteSourceDefinition
        {
            Id = "remote", Name = "remote", Protocol = RemoteSourceProtocol.Wmts, Layer = "base",
            MatrixSet = "gridA", Style = "default", Format = "image/png",
            Url = "http://localhost/tile?dataset=A&service=GetTile&LAYER=base&STYLE=default&FORMAT=image/png&TILEMATRIXSET=gridA&matrix={0}&row={1}&col={2}"
        };
        var context = new SourceOpenContext(null, null, ["http://localhost/"], new LocalFactory(client));
        var info = await provider.DiscoverAsync(definition, context, CancellationToken.None);
        await using var old = Assert.IsAssignableFrom<ISpatialTileReader>(
            await provider.OpenAsync(definition, info, context, CancellationToken.None));
        var request = new TileReadRequest("gridA", "0", 0, 0, "image/png");
        Assert.Equal(new byte[] { 1 }, (byte[])(await old.ReadAsync(request, CancellationToken.None)).Data);
        var source = (RemoteWmtsSource)old.GetType().GetField("_source", BindingFlags.Instance | BindingFlags.NonPublic)
            .GetValue(old);
        var oldFolder = CacheFolder(source);
        Assert.True(Directory.Exists(oldFolder));

        handler.ValueA = 2;
        handler.ScaleA = 2000;
        var currentInfo = await provider.DiscoverAsync(definition, context, CancellationToken.None);
        await using var current = Assert.IsAssignableFrom<ISpatialTileReader>(
            await provider.OpenAsync(definition, currentInfo, context, CancellationToken.None));
        Assert.Equal(new byte[] { 2 }, (byte[])(await current.ReadAsync(request, CancellationToken.None)).Data);
        provider.Dispose();
        Assert.True(Directory.Exists(oldFolder));
        Assert.Equal(new byte[] { 1 }, (byte[])(await old.ReadAsync(request, CancellationToken.None)).Data);
        await old.DisposeAsync();
        Assert.False(Directory.Exists(oldFolder));
    }

    /// <summary>并发首读返回相同的首个已发布瓦片，即使上游响应不同。</summary>
    [Fact]
    public async Task ConcurrentFirstReadsUseThePublishedTile()
    {
        var handler = new RacingHandler();
        using var client = new HttpClient(handler);
        using var source = new RemoteWmtsSource("http://localhost/tile?service=GetTile&matrix={0}&row={1}&col={2}")
        {
            Name = "race",
            AllowedEndpoints = ["http://localhost/"],
            RemoteClient = new LocalFactory(client)
        };
        await source.LoadAsync();
        var first = source.GetImageAsync("0", 0, 0);
        await handler.FirstEntered.Task;
        var second = source.GetImageAsync("0", 0, 0);
        await handler.SecondEntered.Task;
        handler.FirstRelease.SetResult();
        var firstImage = await first;
        handler.SecondRelease.SetResult();
        var secondImage = await second;
        Assert.Equal(new byte[] { 1 }, (byte[])firstImage.Data);
        Assert.Equal((byte[])firstImage.Data, (byte[])secondImage.Data);
        Assert.Equal((byte[])firstImage.Data, (byte[])(await source.GetImageAsync("0", 0, 0)).Data);
    }

    private static string CacheFolder(RemoteWmtsSource source) =>
        (string)typeof(RemoteWmtsSource).GetField("_cacheFolder", BindingFlags.Instance | BindingFlags.NonPublic)
            .GetValue(source);

    private static RemoteWmtsSource ReaderSource(ISpatialTileReader reader) =>
        Assert.IsType<RemoteWmtsSource>(reader.GetType().GetField("_source", BindingFlags.Instance | BindingFlags.NonPublic)
            ?.GetValue(reader));

    private sealed class LocalFactory(HttpClient client) : IHttpClientFactory, ISourceRemoteClient
    {
        public HttpClient CreateClient(string name) => client;

        public Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            HttpCompletionOption completionOption, CancellationToken cancellationToken)
        {
            return client.SendAsync(request, completionOption, cancellationToken);
        }
    }

    private sealed class DatasetHandler : HttpMessageHandler
    {
        private int _tilesA, _tilesB, _capabilitiesA, _capabilitiesB;
        public int TilesA => _tilesA;
        public int TilesB => _tilesB;
        public int CapabilitiesA => _capabilitiesA;
        public int CapabilitiesB => _capabilitiesB;
        public byte ValueA { get; set; } = 1;
        public string GridA { get; set; } = "gridA";
        public int ScaleA { get; set; } = 1000;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var isA = request.RequestUri.Query.Contains("dataset=A", StringComparison.Ordinal);
            if (!request.RequestUri.Query.Contains("GetCapabilities", StringComparison.Ordinal))
            {
                if (isA) Interlocked.Increment(ref _tilesA); else Interlocked.Increment(ref _tilesB);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    { Content = new ByteArrayContent([isA ? ValueA : (byte)2]) });
            }
            if (isA) Interlocked.Increment(ref _capabilitiesA); else Interlocked.Increment(ref _capabilitiesB);
            var identifier = isA ? GridA : "gridB";
            var xml = $"""
                <Capabilities><Contents>
                  <Layer><Identifier>base</Identifier><Style><Identifier>default</Identifier></Style><Format>image/png</Format><BoundingBox><LowerCorner>-180 -90</LowerCorner><UpperCorner>180 90</UpperCorner></BoundingBox><TileMatrixSetLink><TileMatrixSet>{identifier}</TileMatrixSet></TileMatrixSetLink></Layer>
                  <TileMatrixSet><Identifier>{identifier}</Identifier><SupportedCRS>EPSG:4326</SupportedCRS>
                    <TileMatrix><Identifier>0</Identifier><ScaleDenominator>{(isA ? ScaleA : 1000)}</ScaleDenominator><TopLeftCorner>90 -180</TopLeftCorner>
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
                  <Layer><Identifier>base</Identifier><Style><Identifier>default</Identifier></Style><Format>image/png</Format><BoundingBox><LowerCorner>-180 -90</LowerCorner><UpperCorner>180 90</UpperCorner></BoundingBox><TileMatrixSetLink><TileMatrixSet>world</TileMatrixSet></TileMatrixSetLink></Layer>
                  <TileMatrixSet><Identifier>world</Identifier><SupportedCRS>EPSG:4326</SupportedCRS>
                    <TileMatrix><Identifier>0</Identifier><ScaleDenominator>1000</ScaleDenominator><TopLeftCorner>90 -180</TopLeftCorner>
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

    private sealed class RacingHandler : HttpMessageHandler
    {
        private int _tileRequests;
        public readonly TaskCompletionSource FirstEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource SecondEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource FirstRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource SecondRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.Query.Contains("GetCapabilities", StringComparison.Ordinal))
            {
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
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(xml) };
            }
            var requestNumber = Interlocked.Increment(ref _tileRequests);
            var entered = requestNumber == 1 ? FirstEntered : SecondEntered;
            var release = requestNumber == 1 ? FirstRelease : SecondRelease;
            entered.SetResult();
            await release.Task.WaitAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([(byte)requestNumber])
            };
        }
    }
}
