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
using ProjNet.CoordinateSystems;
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
/// 验证请求级渲染上下文、取消贯穿、后端能力声明、输出所有权和并发隔离。
/// </summary>
public class RenderRequestTests
{
    private static readonly Envelope Bounds = new(-10, 10, -10, 10);

    /// <summary>不支持格式在创建画布前被拒绝，Skia 编码器也不再回退 PNG。</summary>
    [Fact]
    public async Task MapRejectsUnsupportedFormatBeforeCreatingTarget()
    {
        var provider = new DrivingProvider(["image/png"]);
        var map = new Map().SetId("trace").SetSrid(4326).SetZoom(new Zoom(1, ZoomUnits.Matrix))
            .SetGraphicsContextFactory(provider);

        var exception = await Assert.ThrowsAsync<ImageFormatNotSupportedException>(() =>
            map.GetImageAsync(new Viewport { Extent = Bounds, Width = 32, Height = 32 }, "image/svg+xml"));

        Assert.Equal(0, provider.CreateCount);
        Assert.Contains("image/png", exception.SupportedFormats);

        using var graphics = new SkiaGraphicsService(8, 8);
        Assert.Throws<NotSupportedException>(() => graphics.GetImage("image/svg+xml"));
        Assert.Throws<NotSupportedException>(() => graphics.GetImage("image/gif"));

        var skia = new Map().SetId("trace").SetSrid(4326).SetZoom(new Zoom(1, ZoomUnits.Matrix))
            .SetGraphicsContextFactory(new GraphicsServiceProvider());
        await Assert.ThrowsAsync<ImageFormatNotSupportedException>(() =>
            skia.GetImageAsync(
                new Viewport { Extent = Bounds, Width = 8, Height = 8, Transparent = true },
                "image/jpeg"));
    }

    /// <summary>Skia 后端声明受支持的格式和透明能力，历史别名可规范化，未知参数显式不可用。</summary>
    [Fact]
    public void SkiaBackendDeclaresFormatsAndTransparency()
    {
        var capabilities = new GraphicsServiceProvider().Capabilities;

        Assert.True(capabilities.SupportsFormat("image/png"));
        Assert.True(capabilities.SupportsFormat("IMAGE/JPEG"));
        Assert.False(capabilities.SupportsFormat("image/svg+xml"));
        Assert.True(capabilities.SupportsTransparentBackground("image/png"));
        Assert.False(capabilities.SupportsTransparentBackground("image/jpeg"));

        // 首版之前可用的别名：png8 / mode=8bit / mode=24bit / jpg 继续可用。
        Assert.True(capabilities.SupportsFormat("image/png8"));
        Assert.True(capabilities.SupportsFormat("image/png; mode=8bit"));
        Assert.True(capabilities.SupportsFormat("image/png; MODE=24bit"));
        Assert.True(capabilities.SupportsFormat("image/jpg"));
        Assert.True(capabilities.SupportsTransparentBackground("image/png; mode=8bit"));
        Assert.False(capabilities.SupportsTransparentBackground("image/jpg"));

        // 未知参数会改变输出语义，不能静默忽略后交给后端抛错。
        Assert.False(capabilities.SupportsFormat("image/png; foo=bar"));
        Assert.False(capabilities.SupportsFormat("image/png; mode=16bit"));
        Assert.False(capabilities.SupportsFormat("   "));
    }

    /// <summary>WMS/WMTS 在读取图层或缓存前返回明确的 InvalidFormat。</summary>
    [Fact]
    public async Task ProtocolsRejectUnsupportedFormatBeforeSelectionOrCache()
    {
        var provider = new DrivingProvider(["image/png"]);
        var query = new StubQuery();
        var wms = new WmsService(new AllowPermission(), provider, new StubHttpClientFactory(), query);
        using (var result = await wms.GetMapAsync("roads", "", "EPSG:4326", "-10,-10,10,10", 64, 64,
                   "image/svg+xml", false, null, 0, null, null, new Dictionary<string, object>()))
        {
            Assert.Equal("InvalidFormat", result.Code);
        }

        Assert.Equal(0, provider.CreateCount);
        Assert.Equal(0, query.SelectCount);

        var skiaQuery = new StubQuery();
        var skiaWms = new WmsService(new AllowPermission(), new GraphicsServiceProvider(),
            new StubHttpClientFactory(), skiaQuery);
        using (var transparent = await skiaWms.GetMapAsync("roads", "", "EPSG:4326", "-10,-10,10,10", 64, 64,
                   "image/jpeg", true, null, 0, null, null, new Dictionary<string, object>()))
        {
            Assert.Equal("InvalidFormat", transparent.Code);
        }

        Assert.Equal(0, skiaQuery.SelectCount);

        var gridSets = new GridSetStore();
        await gridSets.RefreshAsync([]);
        var version = Guid.NewGuid().ToString("N");
        var path = Utility.GetWmtsPath("roads", null, "image/svg+xml", "EPSG:4326", "0", 0, 0, false, "", version);
        try
        {
            var wmts = new WmtsService(provider, query, new AllowPermission(), new StubHttpClientFactory(), gridSets);
            using var tile = await wmts.GetTileAsync("roads", "", "image/svg+xml", "EPSG:4326", "0", 0, 0, null,
                new Dictionary<string, object> { ["ConfigurationVersion"] = version });
            Assert.Equal("InvalidFormat", tile.Code);
            Assert.Equal(0, provider.CreateCount);
            Assert.False(File.Exists(path.FullPath));
        }
        finally
        {
            if (File.Exists(path.FullPath)) File.Delete(path.FullPath);
        }
    }

    /// <summary>能力文档广告部署后端实际声明的全部输出格式。</summary>
    [Fact]
    public async Task CapabilitiesAdvertiseDeclaredFormats()
    {
        var provider = new DrivingProvider(["image/png", "image/jpeg"]);
        var wms = new WmsService(new AllowPermission(), provider, new StubHttpClientFactory(), new StubQuery());
        using var capabilities = await wms.GetCapabilitiesAsync("1.1.1", "application/vnd.ogc.wms_xml",
            Arguments());
        var xml = XDocument.Parse(await ReadTextAsync(capabilities.Stream));
        var formats = xml.Root.Element("Capability").Element("Request").Element("GetMap")
            .Elements("Format").Select(element => element.Value).ToList();
        Assert.Contains("image/png", formats);
        Assert.Contains("image/jpeg", formats);

        var gridSets = new GridSetStore();
        await gridSets.RefreshAsync([]);
        var query = new StubQuery
        {
            Published =
            [
                new LayerCapability("roads", "roads", "roads", false, ["default"], [4326], [])
            ]
        };
        var wmts = new WmtsService(provider, query, new AllowPermission(), new StubHttpClientFactory(), gridSets);
        using var wmtsCapabilities = await wmts.GetCapabilitiesAsync("1.0.0", "application/xml", Arguments());
        var wmtsXml = XDocument.Parse(await ReadTextAsync(wmtsCapabilities.Stream));
        var ns = XNamespace.Get("http://www.opengis.net/wmts/1.0");
        var layer = Assert.Single(wmtsXml.Root.Element(ns + "Contents").Elements(ns + "Layer"));
        var wmtsFormats = layer.Elements(ns + "Format").Select(element => element.Value).ToList();
        Assert.Contains("image/png", wmtsFormats);
        Assert.Contains("image/jpeg", wmtsFormats);
    }

    /// <summary>声明的每个格式都能实际编码出非空图片。</summary>
    [Fact]
    public void SkiaCanEncodeEveryAdvertisedFormat()
    {
        var capabilities = new GraphicsServiceProvider().Capabilities;
        foreach (var format in capabilities.Formats)
        {
            try
            {
                using var graphics = new SkiaGraphicsService(4, 4, SKColors.Red);
                using var stream = graphics.GetImage(format);
                Assert.True(stream.Length > 0, format);
            }
            catch (Exception exception)
            {
                Assert.Fail($"{format}: {exception.GetType().Name} {exception.Message}");
            }
        }
    }

    /// <summary>发布期仍按渲染器的既有规则拒绝不支持的静态效果和常量值。</summary>
    [Fact]
    public async Task PublicationRejectsUnsupportedEffectsAndConstants()
    {
        var store = new StyleGroupStore();
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.RefreshAsync(
            [JObject.Parse("""
                           {
                             "styleGroups": {
                               "sprite": { "styles": [{ "type": "spriteFill", "uri": "file://missing.png" }] }
                             }
                           }
                           """)]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.RefreshAsync(
            [JObject.Parse("""
                           {
                             "styleGroups": {
                               "raster": { "styles": [{ "type": "Raster", "hueRotate": 45 }] }
                             }
                           }
                           """)]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.RefreshAsync(
            [JObject.Parse("""
                           {
                             "styleGroups": {
                               "line": { "styles": [{ "type": "line", "gapWidth": 4 }] }
                             }
                           }
                           """)]));
    }

    /// <summary>进行中取消会释放图形目标并抛出取消，不返回成功图像。</summary>
    [Fact]
    public async Task MapCancellationDisposesTarget()
    {
        var source = new SlowVectorSource();
        var layer = CreateVectorLayer(source, "slow");
        var provider = new DrivingProvider(["image/png"]);
        var map = new Map().SetId("trace").SetSrid(4326).SetZoom(new Zoom(1, ZoomUnits.Scale))
            .SetGraphicsContextFactory(provider);
        await map.AddLayers([layer]);
        using var cancellation = new CancellationTokenSource();

        var pending = map.GetImageAsync(new Viewport { Extent = Bounds, Width = 32, Height = 32 },
            "image/png", cancellation.Token);
        await source.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.True(provider.LastService.Disposed);
        Assert.True(source.ReaderDisposed);
    }

    /// <summary>图层加载阶段取消会中止数据源准备，不再加入后续图层。</summary>
    [Fact]
    public async Task MapAddLayersCancellationStopsSourceLoading()
    {
        var source = new SlowLoadVectorSource();
        var layer = CreateVectorLayer(source, "slow-load");
        var map = new Map().SetId("trace").SetSrid(4326).SetZoom(new Zoom(1, ZoomUnits.Scale))
            .SetGraphicsContextFactory(new DrivingProvider(["image/png"]));
        using var cancellation = new CancellationTokenSource();

        var pending = map.AddLayers([layer], cancellation.Token);
        await source.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Empty(map.Layers);
    }

    /// <summary>栅格读取阶段的取消令牌来自入口并释放图形目标。</summary>
    [Fact]
    public async Task RasterReadCancellationDisposesTarget()
    {
        var source = new SlowRasterSource(Bounds);
        var layer = CreateRasterLayer(source, "slow-raster", null);
        var provider = new DrivingProvider(["image/png"]);
        var map = new Map().SetId("trace").SetSrid(4326).SetZoom(new Zoom(1, ZoomUnits.Scale))
            .SetGraphicsContextFactory(provider);
        await map.AddLayers([layer]);
        using var cancellation = new CancellationTokenSource();

        var pending = map.GetImageAsync(new Viewport { Extent = Bounds, Width = 32, Height = 32 },
            "image/png", cancellation.Token);
        var first = await Task.WhenAny(source.Started.Task, pending);
        Assert.True(first == source.Started.Task,
            pending.IsFaulted ? pending.Exception?.ToString() : "render completed without reading the raster source");
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.True(source.ObservedToken.CanBeCanceled);
        Assert.True(provider.LastService.Disposed);
    }

    /// <summary>瓦片读取使用可取消重载，并在取消后释放目标。</summary>
    [Fact]
    public async Task TileReadCancellationDisposesTarget()
    {
        var source = new SlowTileSource();
        var style = new RasterStyle();
        var layer = new Layer(null, [], "slow-tile", source,
            [new StyleGroup { Styles = [style] }], new Envelope(-0.9, 0.9, -0.9, 0.9))
        {
            Buffers = [],
            Enabled = true,
            HttpClientFactory = new StubHttpClientFactory()
        };
        layer.ConfigureStyles([new StyleSheet(layer.StyleGroups, "slow-tile-default")], "slow-tile-default");
        var provider = new DrivingProvider(["image/png"]);
        var map = new Map().SetId("trace").SetSrid(4326).SetZoom(new Zoom(1, ZoomUnits.Scale))
            .SetGraphicsContextFactory(provider);
        await map.AddLayers([layer]);
        using var cancellation = new CancellationTokenSource();

        var pending = map.GetImageAsync(
            new Viewport { Extent = new Envelope(-0.9, 0.9, -0.9, 0.9), Width = 256, Height = 256 },
            "image/png", cancellation.Token);
        await source.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.True(source.ObservedToken.CanBeCanceled);
        Assert.True(provider.LastService.Disposed);
    }

    /// <summary>动态样式命中后端不支持的符号时返回明确的协议错误，不生成残缺图片。</summary>
    [Fact]
    public async Task WmsReportsUnsupportedEffectExplicitly()
    {
        var layer = CreateRasterLayer(new LegacyRasterSource(Bounds), "roads", null);
        var query = new StubQuery { Layer = layer };
        var wms = new WmsService(new AllowPermission(), new ThrowingProvider(), new StubHttpClientFactory(), query);

        using var result = await wms.GetMapAsync("roads", "", "EPSG:4326", "-10,-10,10,10", 32, 32,
            "image/png", false, null, 0, null, null, new Dictionary<string, object>());

        Assert.Equal("OperationNotSupported", result.Code);
        Assert.Equal("The requested rendering feature is not supported.", result.Message);
    }

    /// <summary>数据源类型、资源 scheme 等非效果类 NotSupportedException 仍映射为内部错误。</summary>
    [Fact]
    public async Task WmsKeepsNonEffectNotSupportedAsInternalError()
    {
        var layer = CreateRasterLayer(new LegacyRasterSource(Bounds), "roads", null);
        var query = new StubQuery { Layer = layer };
        var wms = new WmsService(new AllowPermission(), new PlatformFailingProvider(), new StubHttpClientFactory(),
            query);

        using var result = await wms.GetMapAsync("roads", "", "EPSG:4326", "-10,-10,10,10", 32, 32,
            "image/png", false, null, 0, null, null, new Dictionary<string, object>());

        Assert.Equal("InternalError", result.Code);
        Assert.Equal("The request could not be completed.", result.Message);
    }

    /// <summary>Skia 编码入口在已取消令牌下不返回成功流。</summary>
    [Fact]
    public void SkiaEncodeHonorsCancellation()
    {
        using var graphics = new SkiaGraphicsService(8, 8);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() =>
            graphics.GetImage("image/png", false, cancellation.Token));
    }

    /// <summary>WMTS 渲染取消后不写成功缓存，且释放画布。</summary>
    [Fact]
    public async Task WmtsCancellationDoesNotWriteCache()
    {
        var source = new SlowVectorSource();
        var layer = CreateVectorLayer(source, "roads");
        var query = new StubQuery { Layer = layer };
        var provider = new DrivingProvider(["image/png"]);
        var gridSets = new GridSetStore();
        await gridSets.RefreshAsync([]);
        var version = $"{Guid.NewGuid():N}-{Guid.NewGuid():N}";
        var path = Utility.GetWmtsPath("roads", null, "image/png", "EPSG:4326", "0", 0, 0, false, "", version);
        var versionRoot = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "cache", "wmts", "versions",
            version.Split('-')[0]);
        try
        {
            var wmts = new WmtsService(provider, query, new AllowPermission(), new StubHttpClientFactory(), gridSets);
            using var cancellation = new CancellationTokenSource();
            var pending = wmts.GetTileAsync("roads", "", "image/png", "EPSG:4326", "0", 0, 0, null,
                new Dictionary<string, object> { ["ConfigurationVersion"] = version }, cancellation.Token)
                .AsTask();
            await source.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            cancellation.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
            Assert.False(File.Exists(path.FullPath));
            // 取消的请求不应为本次版本创建任何缓存目录。
            Assert.False(Directory.Exists(versionRoot));
            Assert.True(provider.LastService.Disposed);
            Assert.True(source.ReaderDisposed);
        }
        finally
        {
            if (File.Exists(path.FullPath)) File.Delete(path.FullPath);
            if (Directory.Exists(versionRoot)) Directory.Delete(versionRoot, true);
        }
    }

    /// <summary>缓存写入中途取消不留下最终文件或临时文件。</summary>
    [Fact]
    public async Task CancelledCacheWriteLeavesNoPartialFile()
    {
        var directory = Path.Combine(Path.GetTempPath(), "zserver-cache-cancel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "tile.png");
        try
        {
            using var stream = new BlockingReadStream();
            using var cancellation = new CancellationTokenSource();
            var pending = WmtsService.WriteCacheAsync(path, stream, cancellation.Token);
            await stream.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            cancellation.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
            Assert.False(File.Exists(path));
            Assert.False(Directory.Exists(directory));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }
    }

    /// <summary>并发 Map 使用独立画布，颜色和透明度互不串扰。</summary>
    [Fact]
    public async Task ConcurrentMapsDoNotShareCanvas()
    {
        var colors = new[]
        {
            new byte[] { 255, 0, 0 }, new byte[] { 0, 255, 0 }, new byte[] { 0, 0, 255 },
            new byte[] { 220, 160, 30 }, new byte[] { 10, 200, 190 }, new byte[] { 180, 40, 210 }
        };
        var tasks = Enumerable.Range(0, 24).Select(async index =>
        {
            var color = colors[index % colors.Length];
            var source = new ColorRasterSource(Bounds, color[0], color[1], color[2]);
            var layer = CreateRasterLayer(source, "color-" + index, null);
            var map = new Map().SetId("trace-" + index).SetSrid(4326)
                .SetZoom(new Zoom(1, ZoomUnits.Scale))
                .SetGraphicsContextFactory(new GraphicsServiceProvider());
            await map.AddLayers([layer]);
            await using var stream = await map.GetImageAsync(
                new Viewport
                {
                    Extent = Bounds, Width = 32, Height = 32, Transparent = true
                }, "image/png");
            using var bitmap = SKBitmap.Decode(stream);
            var pixel = bitmap.GetPixel(16, 16);
            Assert.Equal(color[0], pixel.Red);
            Assert.Equal(color[1], pixel.Green);
            Assert.Equal(color[2], pixel.Blue);
            Assert.Equal(255, pixel.Alpha);
        });

        await Task.WhenAll(tasks);
    }

    /// <summary>真实渲染路径保持图层倒序、半透明叠放和背景/透明语义。</summary>
    [Fact]
    public async Task MapPreservesLayerOrderAlphaAndBackground()
    {
        var red = new ColorRasterSource(Bounds, 255, 0, 0);
        var blue = new ColorRasterSource(Bounds, 0, 0, 255);
        var bottom = CreateRasterLayer(red, "red", null);
        var top = CreateRasterLayer(blue, "blue", StyleValueFactory.Constant<float?>(0.5f));
        var map = new Map().SetId("trace").SetSrid(4326).SetZoom(new Zoom(1, ZoomUnits.Scale))
            .SetGraphicsContextFactory(new GraphicsServiceProvider());
        await map.AddLayers([top, bottom]);

        await using var stream = await map.GetImageAsync(
            new Viewport { Extent = Bounds, Width = 32, Height = 32, Transparent = true }, "image/png");
        using var bitmap = SKBitmap.Decode(stream);
        var pixel = bitmap.GetPixel(16, 16);
        Assert.InRange(pixel.Red, 126, 128);
        Assert.Equal(0, pixel.Green);
        Assert.InRange(pixel.Blue, 127, 128);
        Assert.Equal(255, pixel.Alpha);

        var empty = new Map().SetId("trace").SetSrid(4326).SetZoom(new Zoom(1, ZoomUnits.Scale))
            .SetGraphicsContextFactory(new GraphicsServiceProvider());
        await using var transparent = await empty.GetImageAsync(
            new Viewport { Extent = Bounds, Width = 8, Height = 8, Transparent = true }, "image/png");
        using var transparentBitmap = SKBitmap.Decode(transparent);
        Assert.Equal(0, transparentBitmap.GetPixel(4, 4).Alpha);

        await using var colored = await empty.GetImageAsync(
            new Viewport
            {
                Extent = Bounds, Width = 8, Height = 8, Transparent = false, BackgroundColor = "0x112233"
            }, "image/png");
        using var coloredBitmap = SKBitmap.Decode(colored);
        var background = coloredBitmap.GetPixel(4, 4);
        Assert.Equal(17, background.Red);
        Assert.Equal(34, background.Green);
        Assert.Equal(51, background.Blue);
        Assert.Equal(255, background.Alpha);
    }

    /// <summary>外部 IGraphicsService 仅实现旧接口时，新的取消重载默认转发，行为保持兼容。</summary>
    [Fact]
    public async Task LegacyGraphicsImplementationKeepsWorking()
    {
        var graphics = new LegacyGraphics();
        var provider = new LegacyProvider(graphics);
        var source = new LegacyRasterSource(Bounds);
        var layer = CreateRasterLayer(source, "legacy", null);
        var map = new Map().SetId("trace").SetSrid(4326).SetZoom(new Zoom(1, ZoomUnits.Scale))
            .SetGraphicsContextFactory(provider);
        await map.AddLayers([layer]);

        await using var stream = await map.GetImageAsync(
            new Viewport { Extent = Bounds, Width = 8, Height = 8 }, "image/png");

        Assert.NotNull(stream);
        Assert.Equal(1, graphics.RasterRenders);
        Assert.Equal(1, graphics.ImageReads);
        Assert.Equal(1, source.Reads);
        Assert.Same(ImageBackendCapabilities.Unrestricted, provider.GetCapabilities());
    }

    /// <summary>非 HTTP 的 Orleans grain 入口把取消令牌传到渲染并释放请求资源。</summary>
    [Fact]
    public async Task WmsGrainPropagatesCancellationWithoutHttpContext()
    {
        var configuration = JObject.Parse("""
            {
              "sources": {
                "blocking": { "provider": "ZServer.Tests.CancellationProbeVectorSource, ZServer.Tests" }
              },
              "layers": { "blocking": { "source": "blocking" } }
            }
            """);
        var httpClientFactory = new StubHttpClientFactory();
        var graphics = new DrivingProvider(["image/png"]);
        using var services = new ServiceCollection()
            .AddSingleton<IGraphicsServiceProvider>(graphics)
            .AddSingleton<IHttpClientFactory>(httpClientFactory)
            .AddSingleton<IPermissionService>(new AllowPermission())
            .AddLogging()
            .BuildServiceProvider();
        using var snapshots = new ConfigurationSnapshots(services, () => new GridSetStore(),
            () => new SldStore("sld-unconfigured-for-render-tests"));
        await snapshots.PublishAsync([configuration]);

        var grain = new WmsGrain(snapshots, services);
        CancellationProbeVectorSource.Reset();

        using var cancellation = new CancellationTokenSource();
        var pending = grain.GetMapAsync("blocking", "", "EPSG:4326", "-10,-10,10,10", 32, 32,
            "image/png", false, null, 0, null, null, Arguments(), cancellation.Token).AsTask();
        await CancellationProbeVectorSource.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.True(graphics.LastService.Disposed);
    }

    private static Dictionary<string, object> Arguments() => new()
    {
        { Defaults.TraceIdentifier, "trace" }
    };

    private static Layer CreateVectorLayer(ISource source, string name)
    {
        var layer = new Layer(null, [], name, source, [], Bounds)
        {
            Buffers = [],
            Enabled = true,
            HttpClientFactory = new StubHttpClientFactory()
        };
        layer.ConfigureStyles([new StyleSheet([], name + "-default")], name + "-default");
        return layer;
    }

    private static Layer CreateRasterLayer(ISource source, string name, StyleValue<float?> opacity)
    {
        var style = new RasterStyle { Opacity = opacity };
        var layer = new Layer(null, [], name, source,
            [new StyleGroup { Styles = [style] }], Bounds)
        {
            Buffers = [],
            Enabled = true,
            HttpClientFactory = new StubHttpClientFactory()
        };
        layer.ConfigureStyles([new StyleSheet(layer.StyleGroups, name + "-default")], name + "-default");
        return layer;
    }

    private static async Task<string> ReadTextAsync(Stream stream)
    {
        using var reader = new StreamReader(stream, System.Text.Encoding.UTF8);
        return await reader.ReadToEndAsync();
    }

    /// <summary>声明指定格式并记录创建/释放的测试后端。</summary>
    private sealed class DrivingProvider : IGraphicsServiceProvider, IImageBackendCapabilityProvider
    {
        private readonly ImageBackendCapabilities _capabilities;

        public DrivingProvider(IReadOnlyList<string> formats)
        {
            _capabilities = new ImageBackendCapabilities
            {
                Id = "test",
                Formats = formats
            };
        }

        public int CreateCount { get; private set; }
        public TrackingGraphics LastService { get; private set; }
        public ImageBackendCapabilities Capabilities => _capabilities;

        public IGraphicsService Create(int width, int height)
        {
            CreateCount++;
            LastService = new TrackingGraphics(width, height);
            return LastService;
        }
    }

    /// <summary>不声明能力的兼容后端。</summary>
    private sealed class LegacyProvider(IGraphicsService graphics) : IGraphicsServiceProvider
    {
        public IGraphicsService Create(int width, int height) => graphics;
    }

    /// <summary>只实现旧接口的图形目标，用于验证默认接口重载的转发。</summary>
    private sealed class LegacyGraphics : IGraphicsService
    {
        public string TraceIdentifier { get; set; }
        public int Width => 8;
        public int Height => 8;
        public int RasterRenders { get; private set; }
        public int ImageReads { get; private set; }

        public Stream GetImage(string format, bool bordered = false)
        {
            ImageReads++;
            return new MemoryStream([1, 2, 3]);
        }

        public void Render(Envelope extent, Envelope geometry, ImageData image, RasterStyle style)
        {
            RasterRenders++;
        }

        public void Render(Envelope extent, Envelope geometry, ImageData image, RasterStyle style,
            ExpressionContext context)
        {
            RasterRenders++;
        }

        public void Render(Envelope extent, Geometry geometry, VectorStyle style, ExpressionContext context)
        {
        }

        public void Dispose()
        {
        }
    }

    /// <summary>请求独占的跟踪图形目标。</summary>
    private sealed class TrackingGraphics(int width, int height) : IGraphicsService
    {
        public string TraceIdentifier { get; set; }
        public int Width { get; } = width;
        public int Height { get; } = height;
        public bool Disposed { get; private set; }

        public Stream GetImage(string format, bool bordered = false) => new MemoryStream([1, 2, 3]);

        public void Render(Envelope extent, Envelope geometry, ImageData image, RasterStyle style)
        {
        }

        public void Render(Envelope extent, Envelope geometry, ImageData image, RasterStyle style,
            ExpressionContext context)
        {
        }

        public void Render(Envelope extent, Geometry geometry, VectorStyle style, ExpressionContext context)
        {
        }

        public void Dispose() => Disposed = true;
    }

    /// <summary>只实现旧 IRasterSource 方法的兼容数据源。</summary>
    private sealed class LegacyRasterSource(Envelope envelope) : IRasterSource
    {
        public int Reads { get; private set; }
        public string Key { get; set; }
        public string Name { get; set; } = "legacy";
        public int Srid { get; } = 4326;
        public CoordinateSystem CoordinateSystem { get; } = CoordinateReferenceSystem.Get(4326);
        public Envelope Envelope { get; } = envelope;

        public Task<ImageData> GetImageAsync(Envelope extent)
        {
            Reads++;
            return Task.FromResult(CreateImage(1, 1, 1));
        }

        public Task LoadAsync() => Task.CompletedTask;
        public ISource Clone() => this;
        public void Dispose()
        {
        }
    }

    /// <summary>按颜色输出整幅影像的测试数据源。</summary>
    private sealed class ColorRasterSource : RasterSource
    {
        private readonly Envelope _envelope;
        private readonly byte _red;
        private readonly byte _green;
        private readonly byte _blue;

        public ColorRasterSource(Envelope envelope, byte red, byte green, byte blue)
        {
            _envelope = envelope;
            _red = red;
            _green = green;
            _blue = blue;
            Srid = 4326;
            CoordinateSystem = CoordinateReferenceSystem.Get(4326);
            Name = "color";
        }

        public override Envelope Envelope => _envelope;

        public override Task<ImageData> GetImageAsync(Envelope extent)
        {
            var pixels = new byte[32 * 32 * 4];
            for (var i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = _red;
                pixels[i + 1] = _green;
                pixels[i + 2] = _blue;
                pixels[i + 3] = 255;
            }

            return Task.FromResult(new ImageData(pixels, ImageDataType.Pixels, 32, 32));
        }

        public override Task LoadAsync() => Task.CompletedTask;
        public override ISource Clone() => this;
        public override void Dispose()
        {
        }
    }

    /// <summary>读取开始后阻塞、取消时抛出取消的矢量源。</summary>
    private sealed class SlowVectorSource : VectorSourceBase
    {
        public TaskCompletionSource<bool> Started { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>流式读取会话是否已在取消后释放。</summary>
        public bool ReaderDisposed { get; private set; }

        public SlowVectorSource()
        {
            Srid = 4326;
            CoordinateSystem = CoordinateReferenceSystem.Get(4326);
            Name = "slow";
        }

        public override Envelope Envelope => Bounds;

        public override async IAsyncEnumerable<Feature> GetFeaturesAsync(Envelope extent, string filter,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            try
            {
                Started.TrySetResult(true);
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                yield break;
            }
            finally
            {
                ReaderDisposed = true;
            }
        }

        public override ISource Clone() => this;
        public override void Dispose()
        {
        }
        public override Task LoadAsync() => Task.CompletedTask;
    }

    /// <summary>加载阶段阻塞、取消时抛出取消的矢量源。</summary>
    private sealed class SlowLoadVectorSource : VectorSourceBase
    {
        public TaskCompletionSource<bool> Started { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public SlowLoadVectorSource()
        {
            Srid = 4326;
            CoordinateSystem = CoordinateReferenceSystem.Get(4326);
            Name = "slow-load";
        }

        public override Envelope Envelope => Bounds;

        public override async Task LoadAsync(CancellationToken cancellationToken)
        {
            Started.TrySetResult(true);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }

        public override Task LoadAsync() => Task.CompletedTask;

        public override async IAsyncEnumerable<Feature> GetFeaturesAsync(Envelope extent, string filter,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            yield break;
        }

        public override ISource Clone() => this;
        public override void Dispose()
        {
        }
    }

    /// <summary>读取阶段阻塞、取消时抛出取消的栅格源。</summary>
    private sealed class SlowRasterSource : RasterSource
    {
        public SlowRasterSource(Envelope envelope)
        {
            Envelope = envelope;
            Srid = 4326;
            CoordinateSystem = CoordinateReferenceSystem.Get(4326);
            Name = "slow-raster";
        }

        public TaskCompletionSource<bool> Started { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public CancellationToken ObservedToken { get; private set; }
        public override Envelope Envelope { get; }

        public override async Task<ImageData> GetImageAsync(Envelope extent, CancellationToken cancellationToken)
        {
            ObservedToken = cancellationToken;
            Started.TrySetResult(true);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return CreateImage(1, 1, 1);
        }

        public override Task<ImageData> GetImageAsync(Envelope extent) => Task.FromResult(CreateImage(1, 1, 1));
        public override Task LoadAsync() => Task.CompletedTask;
        public override ISource Clone() => this;
        public override void Dispose()
        {
        }
    }

    /// <summary>读取阶段阻塞、取消时抛出取消的瓦片源。</summary>
    private sealed class SlowTileSource : ITiledSource
    {
        public TaskCompletionSource<bool> Started { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public CancellationToken ObservedToken { get; private set; }
        public string Key { get; set; }
        public string Name { get; set; } = "slow-tile";
        public int Srid { get; } = 4326;
        public CoordinateSystem CoordinateSystem { get; } = CoordinateReferenceSystem.Get(4326);
        public Envelope Envelope { get; } = new(-0.9, 0.9, -0.9, 0.9);
        public GridSet GridSet { get; set; }

        public SlowTileSource()
        {
            GridSet = GridSetFactory.CreateGridSet("test", 4326, new Envelope(-1, 1, -1, 1), false,
                [2d / 256], null, 1, 0.00028, null, 256, 256, false);
        }

        public Task<ImageData> GetImageAsync(string matrix, int col, int row) =>
            GetImageAsync(matrix, col, row, CancellationToken.None);

        public async Task<ImageData> GetImageAsync(string matrix, int col, int row,
            CancellationToken cancellationToken)
        {
            ObservedToken = cancellationToken;
            Started.TrySetResult(true);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return CreateImage(1, 1, 1);
        }

        public Task LoadAsync() => Task.CompletedTask;
        public ISource Clone() => this;
        public void Dispose()
        {
        }
    }

    /// <summary>模拟渲染阶段拒绝不支持符号的测试后端。</summary>
    private sealed class ThrowingProvider : IGraphicsServiceProvider, IImageBackendCapabilityProvider
    {
        public ImageBackendCapabilities Capabilities { get; } = new()
        {
            Id = "throwing",
            Formats = [ImageFormats.Png]
        };

        public IGraphicsService Create(int width, int height) => new ThrowingGraphics(width, height);
    }

    private sealed class ThrowingGraphics(int width, int height) : IGraphicsService
    {
        public string TraceIdentifier { get; set; }
        public int Width { get; } = width;
        public int Height { get; } = height;

        public Stream GetImage(string format, bool bordered = false) => new MemoryStream([1, 2, 3]);

        public void Render(Envelope extent, Envelope geometry, ImageData image, RasterStyle style) =>
            throw new UnsupportedRenderingEffectException("Unsupported effect.");

        public void Render(Envelope extent, Envelope geometry, ImageData image, RasterStyle style,
            ExpressionContext context) => throw new UnsupportedRenderingEffectException("Unsupported effect.");

        public void Render(Envelope extent, Geometry geometry, VectorStyle style, ExpressionContext context) =>
            throw new UnsupportedRenderingEffectException("Unsupported effect.");

        public void Dispose()
        {
        }
    }

    /// <summary>模拟数据源/BCL 层抛出的 NotSupportedException，必须保持内部错误。</summary>
    private sealed class PlatformFailingProvider : IGraphicsServiceProvider, IImageBackendCapabilityProvider
    {
        public ImageBackendCapabilities Capabilities { get; } = new()
        {
            Id = "platform-failing",
            Formats = [ImageFormats.Png]
        };

        public IGraphicsService Create(int width, int height) => new PlatformFailingGraphics(width, height);
    }

    private sealed class PlatformFailingGraphics(int width, int height) : IGraphicsService
    {
        public string TraceIdentifier { get; set; }
        public int Width { get; } = width;
        public int Height { get; } = height;

        public Stream GetImage(string format, bool bordered = false) => new MemoryStream([1, 2, 3]);

        public void Render(Envelope extent, Envelope geometry, ImageData image, RasterStyle style) =>
            throw new NotSupportedException("Unsupported image data type.");

        public void Render(Envelope extent, Envelope geometry, ImageData image, RasterStyle style,
            ExpressionContext context) => throw new NotSupportedException("Unsupported image data type.");

        public void Render(Envelope extent, Geometry geometry, VectorStyle style, ExpressionContext context) =>
            throw new NotSupportedException("Unsupported image URI scheme.");

        public void Dispose()
        {
        }
    }

    /// <summary>阻塞读取、取消时抛出取消的流。</summary>
    private sealed class BlockingReadStream : Stream
    {
        public TaskCompletionSource<bool> Started { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Started.TrySetResult(true);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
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
            var layer = Layer ?? CreateVectorLayer(new SlowVectorSource(), "roads");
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

    private static ImageData CreateImage(byte red, byte green, byte blue)
    {
        var pixels = new byte[4];
        pixels[0] = red;
        pixels[1] = green;
        pixels[2] = blue;
        pixels[3] = 255;
        return new ImageData(pixels, ImageDataType.Pixels, 1, 1);
    }
}

/// <summary>
/// 由配置加载器实例化的取消探针数据源；用于验证无 HTTP 上下文的 Orleans 入口。
/// </summary>
public sealed class CancellationProbeVectorSource : VectorSourceBase
{
    private static TaskCompletionSource<bool> _started =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Envelope _envelope = new(-10, 10, -10, 10);

    /// <summary>当前测试的读取开始信号。</summary>
    public static TaskCompletionSource<bool> Started => _started;

    /// <summary>重置静态读取开始信号，避免同一进程内测试互相阻塞。</summary>
    public static void Reset() =>
        _started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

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
        Started.TrySetResult(true);
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        yield break;
    }

    /// <inheritdoc />
    public override ISource Clone() => new CancellationProbeVectorSource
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
