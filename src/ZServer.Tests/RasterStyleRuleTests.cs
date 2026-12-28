using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NetTopologySuite.Geometries;
using Newtonsoft.Json.Linq;
using Xunit;
using ZMap;
using ZMap.Engine.Rendering;
using ZMap.Engine.Runtime;
using ZMap.Infrastructure;
using ZMap.Model;
using ZMap.Rendering;
using ZMap.Renderer.SkiaSharp;
using ZMap.Runtime;
using ZMap.Source;
using ZMap.Source.CloudOptimizedGeoTIFF;
using ZMap.Style;
using ZMap.TileGrid;
using ZMap.Configuration;
using ZServer.Secrets;

namespace ZServer.Tests;

/// <summary>验证真实栅格和瓦片图层路径的规则过滤与绘制顺序。</summary>
[Collection("Style configuration isolation")]
public class RasterStyleRuleTests
{
    /// <summary>两种数据源均按规则与符号条件绘制，Else 仅在普通规则未命中时生效。</summary>
    /// <param name="tiled">是否使用瓦片数据源。</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RasterAndTilesApplyRulesAndSymbolFilters(bool tiled)
    {
        var bounds = new Envelope(-0.9, 0.9, -0.9, 0.9);
        var first = new RasterSymbolizer { Opacity = StyleValueFactory.Constant<float?>(0.1f) };
        var filtered = new RasterSymbolizer
        {
            Filter = StyleValueFactory.Constant<bool?>(false),
            Opacity = StyleValueFactory.Constant<float?>(0.9f)
        };
        var last = new RasterSymbolizer { Opacity = StyleValueFactory.Constant<float?>(0.2f) };
        var fallback = new RasterSymbolizer { Opacity = StyleValueFactory.Constant<float?>(0.3f) };
        var contextSeen = false;
        var ordinary = new StyleRule
        {
            Filter = new CompiledStyleValue<bool?>(context =>
            {
                contextSeen = context.Feature == null && context.Scale == 1 && context.Zoom == null;
                return true;
            }),
            Symbolizers = [first, filtered, last]
        };
        var otherwise = new StyleRule { ElseRule = true, Symbolizers = [fallback] };
        var ignored = new StyleRule { Filter = StyleValueFactory.Constant<bool?>(false),
            Symbolizers = [new RasterSymbolizer()] };
        var sheet = new StyleSheet([ignored, otherwise, ordinary], "test");
        var request = CreateRequest(tiled, bounds, sheet, new Zoom(1, ZoomUnits.Scale));
        var graphics = new RecordingBackend();

        await using var output = await new RenderService(graphics).RenderAsync(request);
        Assert.True(contextSeen);
        Assert.Equal(new[] { 0.1f, 0.2f }, graphics.Styles.Select(style => style.Opacity));

        var fallbackSheet = new StyleSheet([ignored, otherwise,
            new StyleRule { Filter = StyleValueFactory.Constant<bool?>(false), Symbolizers = [first, filtered, last] }], "test");
        var fallbackRequest = CreateRequest(tiled, bounds, fallbackSheet, new Zoom(1, ZoomUnits.Scale));
        graphics.Styles.Clear();
        await using var fallbackOutput = await new RenderService(graphics).RenderAsync(fallbackRequest);
        Assert.Equal(new[] { 0.3f }, graphics.Styles.Select(style => style.Opacity));
    }

    /// <summary>实际栅格化使用当前请求的比例尺或缩放级别计算透明度。</summary>
    /// <param name="tiled">是否通过瓦片数据源渲染。</param>
    /// <param name="units">请求使用的缩放单位。</param>
    [Theory]
    [InlineData(false, ZoomUnits.Scale)]
    [InlineData(true, ZoomUnits.Scale)]
    [InlineData(false, ZoomUnits.Matrix)]
    [InlineData(true, ZoomUnits.Matrix)]
    public async Task RasterPixelsUseRequestContext(bool tiled, ZoomUnits units)
    {
        var bounds = new Envelope(-0.9, 0.9, -0.9, 0.9);
        var style = new RasterSymbolizer
        {
            Opacity = new CompiledStyleValue<float?>(context =>
                (context.Scale ?? context.Zoom) == 1 ? 0.25f : 0.75f)
        };
        var sheet = new StyleSheet([new StyleRule { Symbolizers = [style] }], "pixels");
        foreach (var (value, alpha) in new[] { (1d, 64), (2d, 191) })
        {
            var request = CreateRequest(tiled, bounds, sheet, new Zoom(value, units));
            await using var stream = await new RenderService(new SkiaImageRenderBackend()).RenderAsync(request);
            using var bitmap = SkiaSharp.SKBitmap.Decode(stream);
            Assert.InRange(bitmap.GetPixel(128, 128).Alpha, alpha - 1, alpha + 1);
        }
    }

    /// <summary>真实配置加载后，显式空样式透明，旧无样式显示原瓦片，普通样式生效。</summary>
    [Fact]
    public async Task ConfiguredEmptyStyleDoesNotFallBackToRawTile()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "fixtures");
        var bounds = new Envelope(0, 512, 0, 512);
        var configuration = JObject.Parse("""
            {
              "styleGroups": {
                "tile-half-opacity-regression": {
                  "maxZoom": 1000000000,
                  "styles": [{"type": "Raster", "opacity": 0.5}]
                }
              },
              "styleSheets": {
                "tile-empty-regression": {"rules": []},
                "tile-styled-regression": {"rules": ["tile-half-opacity-regression"]}
              },
              "layers": {
                "legacy-tile-regression": {"source": "tile-source"},
                "empty-tile-regression": {
                  "source": "tile-source",
                  "availableStyles": ["tile-empty-regression"],
                  "defaultStyle": "tile-empty-regression"
                },
                "styled-tile-regression": {
                  "source": "tile-source",
                  "availableStyles": ["tile-styled-regression"],
                  "defaultStyle": "tile-styled-regression"
                }
              }
            }
            """);
        configuration["sourceSecurity"] = new JObject { ["allowedFileRoots"] = new JArray(root) };
        configuration["sources"] = new JObject
        {
            ["tile-source"] = new JObject
            {
                ["provider"] = "cog",
                ["file"] = Path.Combine(root, "tiny-cog.tif")
            }
        };
        var store = new ConfigurationModelStore([new CogSourceProvider()], new EnvironmentSecretResolver());
        var model = await store.BuildAsync([configuration]);
        using var snapshot = new RuntimeSnapshotBuilder().Build(model, 1);
        var sourceLayer = snapshot.Layers["legacy-tile-regression"];
        await using var reader = Assert.IsAssignableFrom<ISpatialTileReader>(
            await sourceLayer.SourceProvider.OpenAsync(sourceLayer.SourceDefinition, sourceLayer.SourceInfo,
                sourceLayer.SourceOpenContext, CancellationToken.None));
        var zoom = new Zoom(reader.GridSet.GridLevels["0"].ScaleDenominator, ZoomUnits.Scale);
        var viewport = new Viewport { Extent = bounds, Width = 512, Height = 512 };
        var renderer = new RenderService(new SkiaImageRenderBackend());
        var redX = -1;
        var redY = -1;
        byte redValue = 0;

        foreach (var (name, expectedAlpha) in new[]
                 {
                     ("legacy-tile-regression", 255),
                     ("empty-tile-regression", 0),
                     ("styled-tile-regression", 128)
                 })
        {
            var layer = snapshot.Layers[name];
            var request = new RenderRequest([new RuntimeLayerSelection(layer, layer.DefaultStyleSheet, null, 0)],
                snapshot.Version, viewport, 3857, zoom, "image/png", true, null, CancellationToken.None);
            await using var stream = await renderer.RenderAsync(request);
            using var bitmap = SkiaSharp.SKBitmap.Decode(stream);
            Assert.NotNull(bitmap);
            if (redX < 0)
            {
                for (var y = 0; y < bitmap.Height && redX < 0; y++)
                    for (var x = 0; x < bitmap.Width; x++)
                    {
                        var candidate = bitmap.GetPixel(x, y);
                        if (candidate.Alpha == 255 && candidate.Red > 100 && candidate.Red > candidate.Green)
                        {
                            redX = x;
                            redY = y;
                            redValue = candidate.Red;
                            break;
                        }
                    }
                Assert.True(redX >= 0, "The fixture must contain an opaque red pixel.");
            }
            var pixel = bitmap.GetPixel(redX, redY);
            Assert.InRange(pixel.Alpha, expectedAlpha - (expectedAlpha == 0 ? 0 : 1), expectedAlpha);
            if (expectedAlpha > 0)
                Assert.InRange((int)pixel.Red, redValue - 2, redValue + 2);
        }
    }

    private static RenderRequest CreateRequest(bool tiled, Envelope bounds, StyleSheet sheet, Zoom zoom)
    {
        var binding = new LayerDataBinding { SourceId = "source" };
        var definition = new LayerDefinition
        {
            Id = "test", Name = "test", DataBinding = binding, AvailableStyles = [sheet.Id],
            DefaultStyleSheetId = sheet.Id, Enabled = true
        };
        var source = new FileSourceDefinition { Id = "source", Name = "source", Uri = "synthetic" };
        var info = new SourceInfo { Srid = 4326, Extent = new ModelExtent(-1, -1, 1, 1) };
        var layer = new RuntimeLayer(definition, null, binding, [sheet], sheet, source,
            SourceOpenContext.ForFiles(), info, new TestProvider(tiled));
        return new RenderRequest([new RuntimeLayerSelection(layer, sheet, null, 0)], 1,
            new Viewport { Extent = bounds, Width = 256, Height = 256 }, 4326, zoom, "image/png",
            true, null, CancellationToken.None);
    }

    private sealed class TestProvider(bool tiled) : ISourceProvider
    {
        public string ProviderId => "synthetic";
        public SourceDataKind DataKind => tiled ? SourceDataKind.Tile : SourceDataKind.Raster;
        public Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
            CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ISourceReader> OpenAsync(SourceDefinition definition, SourceInfo info,
            SourceOpenContext context, CancellationToken cancellationToken) =>
            Task.FromResult<ISourceReader>(tiled ? new TileReader(info) : new RasterReader(info));
        private static ImageData CreateImage()
        {
            var pixels = new byte[256 * 256 * 4];
            for (var i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = 255;
                pixels[i + 3] = 255;
            }
            return new ImageData(pixels, ImageDataType.Pixels, 256, 256);
        }
        private sealed class RasterReader(SourceInfo info) : IRasterReader
        {
            public SourceInfo Info => info;
            public Task<ImageData> ReadAsync(RasterReadRequest request, CancellationToken cancellationToken) =>
                Task.FromResult(CreateImage());
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
        private sealed class TileReader(SourceInfo info) : ISpatialTileReader
        {
            public SourceInfo Info => info;
            public GridSet GridSet { get; } = GridSetFactory.CreateGridSet("test", 4326,
                new Envelope(-1, 1, -1, 1), false, [2d / 256], null, 1, 0.00028, null, 256, 256, false);
            public ProjNet.CoordinateSystems.CoordinateSystem CoordinateSystem => CoordinateReferenceSystem.Get(4326);
            public Task<ImageData> ReadAsync(TileReadRequest request, CancellationToken cancellationToken) =>
                Task.FromResult(CreateImage());
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class RecordingBackend : IImageRenderBackend
    {
        public readonly List<EvaluatedRasterSymbolizer> Styles = [];
        public string Id => "recording";
        public ImageBackendCapabilities Capabilities => ImageBackendCapabilities.Unrestricted;
        public bool CanEncode(string format, bool transparent) => true;
        public IRenderTarget CreateTarget(RenderTargetDescriptor descriptor) => new Target(this);
        private sealed class Target(RecordingBackend owner) : IRenderTarget
        {
            public void Draw(Geometry geometry, EvaluatedSymbolizer symbolizer,
                CancellationToken cancellationToken) => throw new NotSupportedException();
            public void DrawRaster(Envelope extent, Envelope geometry, ImageData image,
                EvaluatedRasterSymbolizer symbolizer, CancellationToken cancellationToken) =>
                owner.Styles.Add(symbolizer);
            public void DrawProjectedRaster(Envelope sourceExtent,
                ProjNet.CoordinateSystems.CoordinateSystem sourceCrs,
                ProjNet.CoordinateSystems.CoordinateSystem targetCrs, ImageData image,
                EvaluatedRasterSymbolizer symbolizer, CancellationToken cancellationToken) =>
                throw new NotSupportedException();
            public Stream Encode(string format, bool bordered, CancellationToken cancellationToken) => new MemoryStream([1]);
            public void Dispose() { }
        }
    }

}
