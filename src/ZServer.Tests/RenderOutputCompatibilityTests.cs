using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.Extensions.DependencyInjection;
using NetTopologySuite.Geometries;
using Newtonsoft.Json.Linq;
using SkiaSharp;
using Xunit;
using ZMap;
using ZMap.Infrastructure;
using ZMap.Ogc;
using ZMap.Ogc.Wms;
using ZMap.Ogc.Wmts;
using ZMap.Permission;
using ZMap.Renderer.SkiaSharp;
using ZMap.Source;
using ZMap.Style;
using ZMap.TileGrid;
using ZServer.Grains.WMS;
using ZServer.Store;

namespace ZServer.Tests;

/// <summary>
/// 验证输出格式兼容、Content-Type 一致性、透明/背景语义和渲染尺寸边界。
/// 这些用例走真实的 WMS/WMTS 服务与 Skia 编码，断言响应字节而不只是错误码。
/// </summary>
public class RenderOutputCompatibilityTests
{
    private static readonly Envelope Bounds = new(-10, 10, -10, 10);

    /// <summary>WMS FORMAT 的历史别名继续可用，且 Content-Type 与实际编码字节一致。</summary>
    [Theory]
    [InlineData("image/png8", "image/png", new byte[] { 0x89, 0x50, 0x4E, 0x47 })]
    [InlineData("image/png; mode=8bit", "image/png", new byte[] { 0x89, 0x50, 0x4E, 0x47 })]
    [InlineData("image/png; mode=24bit", "image/png", new byte[] { 0x89, 0x50, 0x4E, 0x47 })]
    [InlineData("IMAGE/PNG8", "image/png", new byte[] { 0x89, 0x50, 0x4E, 0x47 })]
    [InlineData("image/jpg", "image/jpeg", new byte[] { 0xFF, 0xD8 })]
    public async Task WmsAcceptsLegacyAliasesWithMatchingContentType(string format, string contentType,
        byte[] signature)
    {
        var wms = CreateWms();
        using var result = await wms.GetMapAsync("roads", "", "EPSG:4326", "-10,-10,10,10", 16, 16,
            format, false, null, 0, null, null, Arguments());

        Assert.True(result.IsSuccess(), result.Message);
        Assert.Equal(contentType, result.ContentType);
        var bytes = await ReadAllAsync(result.Stream);
        Assert.True(bytes.Length > signature.Length);
        Assert.Equal(signature, bytes.Take(signature.Length).ToArray());
    }

    /// <summary>带未知参数的格式明确拒绝，不能静默忽略参数后交给后端抛错。</summary>
    [Theory]
    [InlineData("image/png; foo=bar")]
    [InlineData("image/png; mode=16bit")]
    [InlineData("image/jpg; foo=bar")]
    public async Task WmsRejectsUnknownFormatParameters(string format)
    {
        var query = new StubQuery();
        var wms = new WmsService(new AllowPermission(), new GraphicsServiceProvider(),
            new StubHttpClientFactory(), query);

        using var result = await wms.GetMapAsync("roads", "", "EPSG:4326", "-10,-10,10,10", 16, 16,
            format, false, null, 0, null, null, Arguments());

        Assert.Equal("InvalidFormat", result.Code);
        Assert.Equal(0, query.SelectCount);
    }

    /// <summary>TRANSPARENT=false 使用 BGCOLOR 填充背景；TRANSPARENT=true 保持透明。</summary>
    [Fact]
    public async Task WmsTransparentFalseFillsBackgroundColor()
    {
        var wms = CreateWms();

        using var opaque = await wms.GetMapAsync("roads", "", "EPSG:4326", "-10,-10,10,10", 16, 16,
            "image/png", false, "0x112233", 0, null, null, Arguments());
        Assert.True(opaque.IsSuccess(), opaque.Message);
        using var opaqueBitmap = SKBitmap.Decode(await ReadAllAsync(opaque.Stream));
        var background = opaqueBitmap.GetPixel(0, 0);
        Assert.Equal(17, background.Red);
        Assert.Equal(34, background.Green);
        Assert.Equal(51, background.Blue);
        Assert.Equal(255, background.Alpha);

        using var transparent = await wms.GetMapAsync("roads", "", "EPSG:4326", "-10,-10,10,10", 16, 16,
            "image/png", true, null, 0, null, null, Arguments());
        Assert.True(transparent.IsSuccess(), transparent.Message);
        using var transparentBitmap = SKBitmap.Decode(await ReadAllAsync(transparent.Stream));
        Assert.Equal(0, transparentBitmap.GetPixel(0, 0).Alpha);
    }

    /// <summary>WMTS/XYZ 允许 JPEG：按白色不透明背景编码，Content-Type 与字节一致。</summary>
    [Theory]
    [InlineData("image/jpeg")]
    [InlineData("image/jpg")]
    public async Task WmtsEncodesJpegOnOpaqueWhiteBackground(string format)
    {
        var gridSets = new GridSetStore();
        await gridSets.RefreshAsync([]);
        var query = new StubQuery { Layer = CreateEmptyLayer("roads") };
        var wmts = new WmtsService(new GraphicsServiceProvider(), query, new AllowPermission(),
            new StubHttpClientFactory(), gridSets);
        var version = Guid.NewGuid().ToString("N");
        var path = Utility.GetWmtsPath("roads", null, "image/jpeg", "EPSG:4326", "0", 0, 0, false, "", version);
        try
        {
            using var tile = await wmts.GetTileAsync("roads", "", format, "EPSG:4326", "0", 0, 0, null,
                new Dictionary<string, object> { ["ConfigurationVersion"] = version });

            Assert.True(tile.IsSuccess(), tile.Message);
            Assert.Equal("image/jpeg", tile.ContentType);
            var bytes = await ReadAllAsync(tile.Stream);
            Assert.Equal(new byte[] { 0xFF, 0xD8 }, bytes.Take(2).ToArray());

            using var bitmap = SKBitmap.Decode(bytes);
            var pixel = bitmap.GetPixel(4, 4);
            Assert.Equal(255, pixel.Red);
            Assert.Equal(255, pixel.Green);
            Assert.Equal(255, pixel.Blue);
            Assert.Equal(255, pixel.Alpha);
            // 缓存扩展名随规范化媒体类型，别名不会生成错误的 .png 文件。
            Assert.Equal(".jpeg", Path.GetExtension(path.FullPath));
            Assert.True(File.Exists(path.FullPath));
        }
        finally
        {
            if (File.Exists(path.FullPath)) File.Delete(path.FullPath);
            var directory = Path.GetDirectoryName(path.FullPath);
            if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
                Directory.Delete(directory);
        }
    }

    /// <summary>WMTS 仍为 png/webp 提供透明瓦片，不因允许 JPEG 而改为不透明。</summary>
    [Fact]
    public async Task WmtsKeepsTransparentFormatsTransparent()
    {
        var gridSets = new GridSetStore();
        await gridSets.RefreshAsync([]);
        var query = new StubQuery { Layer = CreateEmptyLayer("roads") };
        var wmts = new WmtsService(new GraphicsServiceProvider(), query, new AllowPermission(),
            new StubHttpClientFactory(), gridSets);
        var version = Guid.NewGuid().ToString("N");
        var path = Utility.GetWmtsPath("roads", null, "image/webp", "EPSG:4326", "0", 0, 0, false, "", version);
        try
        {
            using var tile = await wmts.GetTileAsync("roads", "", "image/webp", "EPSG:4326", "0", 0, 0, null,
                new Dictionary<string, object> { ["ConfigurationVersion"] = version });

            Assert.True(tile.IsSuccess(), tile.Message);
            Assert.Equal("image/webp", tile.ContentType);
            using var bitmap = SKBitmap.Decode(await ReadAllAsync(tile.Stream));
            Assert.Equal(0, bitmap.GetPixel(4, 4).Alpha);
        }
        finally
        {
            if (File.Exists(path.FullPath)) File.Delete(path.FullPath);
            var directory = Path.GetDirectoryName(path.FullPath);
            if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
                Directory.Delete(directory);
        }
    }

    /// <summary>WMTS 能力文档广告后端支持的全部格式，包括不透明的 JPEG。</summary>
    [Fact]
    public async Task WmtsCapabilitiesAdvertiseOpaqueFormats()
    {
        var gridSets = new GridSetStore();
        await gridSets.RefreshAsync([]);
        var query = new StubQuery
        {
            Published =
            [
                new LayerCapability("roads", "roads", "roads", false, ["default"], [4326], [])
            ]
        };
        var wmts = new WmtsService(new GraphicsServiceProvider(), query, new AllowPermission(),
            new StubHttpClientFactory(), gridSets);

        using var capabilities = await wmts.GetCapabilitiesAsync("1.0.0", "application/xml", Arguments());
        var xml = XDocument.Parse(await ReadTextAsync(capabilities.Stream));
        var ns = XNamespace.Get("http://www.opengis.net/wmts/1.0");
        var layer = Assert.Single(xml.Root.Element(ns + "Contents").Elements(ns + "Layer"));
        var formats = layer.Elements(ns + "Format").Select(element => element.Value).ToList();

        Assert.Contains("image/png", formats);
        Assert.Contains("image/jpeg", formats);
        Assert.Contains("image/webp", formats);
    }

    /// <summary>XYZ 复用 WMTS 路径：EPSG:3857 + JPEG 同样输出白色不透明瓦片。</summary>
    [Fact]
    public async Task XyzEquivalentRequestEncodesOpaqueJpeg()
    {
        var gridSets = new GridSetStore();
        await gridSets.RefreshAsync([]);
        var query = new StubQuery { Layer = CreateEmptyLayer("roads") };
        var wmts = new WmtsService(new GraphicsServiceProvider(), query, new AllowPermission(),
            new StubHttpClientFactory(), gridSets);
        var version = Guid.NewGuid().ToString("N");
        var path = Utility.GetWmtsPath("roads", null, "image/jpeg", "EPSG:3857", "0", 0, 0, false, "", version);
        try
        {
            // XYZ 控制器把 /xyz/{layers}?x=0&y=0&z=0 映射为 EPSG:3857 + tileMatrix 0/row 0/col 0。
            using var tile = await wmts.GetTileAsync("roads", "", "image/jpeg", "EPSG:3857", "0", 0, 0, null,
                new Dictionary<string, object> { ["ConfigurationVersion"] = version });

            Assert.True(tile.IsSuccess(), tile.Message);
            Assert.Equal("image/jpeg", tile.ContentType);
            using var bitmap = SKBitmap.Decode(await ReadAllAsync(tile.Stream));
            var pixel = bitmap.GetPixel(4, 4);
            Assert.Equal(255, pixel.Red);
            Assert.Equal(255, pixel.Green);
            Assert.Equal(255, pixel.Blue);
            Assert.Equal(255, pixel.Alpha);
        }
        finally
        {
            if (File.Exists(path.FullPath)) File.Delete(path.FullPath);
            var directory = Path.GetDirectoryName(path.FullPath);
            if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
                Directory.Delete(directory);
        }
    }

    /// <summary>WMS 能力文档广告部署后端实际支持的全部格式。</summary>
    [Fact]
    public async Task WmsCapabilitiesAdvertiseAllSupportedFormats()
    {
        var wms = CreateWms();
        using var capabilities = await wms.GetCapabilitiesAsync("1.1.1", "application/vnd.ogc.wms_xml",
            Arguments());
        var xml = XDocument.Parse(await ReadTextAsync(capabilities.Stream));
        var formats = xml.Root.Element("Capability").Element("Request").Element("GetMap")
            .Elements("Format").Select(element => element.Value).ToList();

        Assert.Contains("image/png", formats);
        Assert.Contains("image/jpeg", formats);
        Assert.Contains("image/webp", formats);
        Assert.DoesNotContain("image/png8", formats);
        Assert.DoesNotContain("image/jpg", formats);
    }

    /// <summary>WMS/WMTS 入口拒绝非有限 BBOX 与超限尺寸，而不是把 NaN 传入坐标变换。</summary>
    [Fact]
    public async Task WmsRejectsNonFiniteBoundingBoxAndOversizedImage()
    {
        var wms = CreateWms();

        using (var nan = await wms.GetMapAsync("roads", "", "EPSG:4326", "NaN,0,10,10", 16, 16,
                   "image/png", false, null, 0, null, null, Arguments()))
        {
            Assert.Equal("InvalidBBox", nan.Code);
        }

        using (var infinity = await wms.GetMapAsync("roads", "", "EPSG:4326", "0,0,Infinity,10", 16, 16,
                   "image/png", false, null, 0, null, null, Arguments()))
        {
            Assert.Equal("InvalidBBox", infinity.Code);
        }

        using (var oversized = await wms.GetMapAsync("roads", "", "EPSG:4326", "-10,-10,10,10", 4097, 16,
                   "image/png", false, null, 0, null, null, Arguments()))
        {
            Assert.Equal("MissingOrInvalidParameter", oversized.Code);
        }

        using (var zero = await wms.GetMapAsync("roads", "", "EPSG:4326", "-10,-10,10,10", 0, 16,
                   "image/png", false, null, 0, null, null, Arguments()))
        {
            Assert.Equal("MissingOrInvalidParameter", zero.Code);
        }

        var query = new StubQuery();
        var wmsForFeatureInfo = new WmsService(new AllowPermission(), new GraphicsServiceProvider(),
            new StubHttpClientFactory(), query);
        var featureInfo = await wmsForFeatureInfo.GetFeatureInfoAsync("roads", "EPSG:4326", "0,0,Infinity,10",
            16, 16, "application/json", 1, 1, 1, Arguments());
        Assert.Equal("InvalidBBox", featureInfo.Code);
    }

    /// <summary>直接调用 Map 时同样拒绝非正尺寸和超过总像素上限的画布。</summary>
    [Fact]
    public async Task MapRejectsInvalidViewportSizeAndPixelBudget()
    {
        var map = new Map().SetId("trace").SetSrid(4326).SetZoom(new Zoom(1, ZoomUnits.Scale))
            .SetGraphicsContextFactory(new GraphicsServiceProvider());

        await Assert.ThrowsAsync<ArgumentException>(() =>
            map.GetImageAsync(new Viewport { Extent = Bounds, Width = 0, Height = 16 }, "image/png"));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            map.GetImageAsync(new Viewport { Extent = Bounds, Width = 16, Height = -1 }, "image/png"));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            map.GetImageAsync(new Viewport { Extent = Bounds, Width = RenderLimits.MaxWidth + 1, Height = 16 },
                "image/png"));

        Assert.True(RenderLimits.IsValidSize(RenderLimits.MaxWidth, RenderLimits.MaxHeight));
        Assert.False(RenderLimits.IsValidSize(RenderLimits.MaxWidth, RenderLimits.MaxHeight + 1));
        Assert.Equal((long)RenderLimits.MaxWidth * RenderLimits.MaxHeight, RenderLimits.MaxPixels);
    }

    /// <summary>Orleans 入口返回的 Content-Type 同样使用规范化媒体类型。</summary>
    [Fact]
    public async Task WmsGrainReturnsCanonicalContentTypeForAliases()
    {
        var configuration = JObject.Parse("""
            {
              "sources": {
                "probe": { "provider": "ZServer.Tests.EmptyRenderProbeVectorSource, ZServer.Tests" }
              },
              "layers": { "roads": { "source": "probe" } }
            }
            """);
        using var services = new ServiceCollection()
            .AddSingleton<IGraphicsServiceProvider>(new GraphicsServiceProvider())
            .AddSingleton<IHttpClientFactory>(new StubHttpClientFactory())
            .AddSingleton<IPermissionService>(new AllowPermission())
            .AddLogging()
            .BuildServiceProvider();
        using var snapshots = new ConfigurationSnapshots(services, () => new GridSetStore(),
            () => new SldStore("sld-unconfigured-for-output-tests"));
        await snapshots.PublishAsync([configuration]);
        var grain = new WmsGrain(snapshots, services);

        var response = await grain.GetMapAsync("roads", "", "EPSG:4326", "-10,-10,10,10", 16, 16,
            "image/jpg", false, null, 0, null, null, Arguments());

        Assert.Null(response.Exception);
        Assert.Equal("image/jpeg", response.ContentType);
        Assert.Equal(new byte[] { 0xFF, 0xD8 }, response.Body.Take(2).ToArray());
    }

    private static WmsService CreateWms()
    {
        var query = new StubQuery { Layer = CreateEmptyLayer("roads") };
        return new WmsService(new AllowPermission(), new GraphicsServiceProvider(), new StubHttpClientFactory(),
            query);
    }

    private static Layer CreateEmptyLayer(string name)
    {
        var layer = new Layer(null, new HashSet<ServiceType> { ServiceType.WMS, ServiceType.WMTS }, name,
            new EmptyVectorSource { Name = name, Srid = 4326 }, [], Bounds)
        {
            Buffers = []
        };
        layer.ConfigureStyles([new StyleSheet([], $"{name}-default")], $"{name}-default");
        return layer;
    }

    private static Dictionary<string, object> Arguments() => new()
    {
        { Defaults.TraceIdentifier, "trace" }
    };

    private static async Task<byte[]> ReadAllAsync(Stream stream)
    {
        stream.Position = 0;
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer);
        return buffer.ToArray();
    }

    private static async Task<string> ReadTextAsync(Stream stream)
    {
        using var reader = new StreamReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        return await reader.ReadToEndAsync();
    }

    private sealed class StubQuery : ILayerQueryService
    {
        public Layer Layer { get; set; }
        public IReadOnlyList<LayerCapability> Published { get; set; } = [];
        public int SelectCount { get; private set; }

        public Task<LayerQueryResult> GetLayersAsync(List<LayerQuery> queryList,
            IPermissionService permissionService, string traceIdentifier)
            => Task.FromResult(new LayerQueryResult([], 0, []));

        public Task<IReadOnlyList<LayerCapability>> GetPublishedTargetsAsync(ServiceType service,
            string traceIdentifier)
            => Task.FromResult(Published);

        public Task<LayerSelectionResult> SelectAsync(IReadOnlyList<LayerQuery> queryList, ServiceType service,
            IPermissionService permissionService, string traceIdentifier)
        {
            SelectCount++;
            var layer = Layer ?? CreateEmptyLayer("roads");
            return Task.FromResult(LayerSelectionResult.Success(
                [new LayerSelection(layer, 0, queryList[0].Layer, "default", null, false, false)]));
        }
    }

    private sealed class AllowPermission : IPermissionService
    {
        public ValueTask<bool> EnforceAsync(string action, string resource, PolicyEffect policyEffect)
            => ValueTask.FromResult(true);
    }

    private sealed class StubHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }

    /// <summary>不返回任何要素的矢量源，用于观察背景像素。</summary>
    private sealed class EmptyVectorSource : VectorSourceBase
    {
        public override Envelope Envelope => Bounds;

        public override async IAsyncEnumerable<Feature> GetFeaturesAsync(Envelope extent, string filter,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            yield break;
        }

        public override ISource Clone() => new EmptyVectorSource
        {
            Name = Name,
            Srid = Srid,
            CoordinateSystem = CoordinateSystem
        };

        public override void Dispose()
        {
        }

        public override Task LoadAsync() => Task.CompletedTask;
    }
}

/// <summary>由配置加载器实例化的空矢量源；用于验证无 HTTP 上下文的 grain 输出类型。</summary>
public sealed class EmptyRenderProbeVectorSource : VectorSourceBase
{
    private Envelope _envelope = new(-10, 10, -10, 10);

    /// <inheritdoc />
    public override Envelope Envelope => _envelope;

    /// <inheritdoc />
    public override Task LoadAsync()
    {
        Srid = 4326;
        CoordinateSystem = CoordinateReferenceSystem.Get(4326);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override async IAsyncEnumerable<Feature> GetFeaturesAsync(Envelope extent, string filter,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.CompletedTask;
        yield break;
    }

    /// <inheritdoc />
    public override ISource Clone() => new EmptyRenderProbeVectorSource
    {
        Name = Name,
        Key = Key,
        Srid = Srid,
        CoordinateSystem = CoordinateSystem,
        _envelope = _envelope
    };

    /// <inheritdoc />
    public override void Dispose()
    {
    }
}
