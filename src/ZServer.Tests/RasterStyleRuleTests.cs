using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using NetTopologySuite.Geometries;
using Newtonsoft.Json.Linq;
using Xunit;
using ZMap;
using ZMap.Infrastructure;
using ZMap.Renderer.SkiaSharp;
using ZMap.Source;
using ZMap.Style;
using ZMap.TileGrid;
using ZServer.Store;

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
        var source = tiled ? (ISource)new TestTileSource(bounds) : new TestRasterSource(bounds)
        {
            Srid = 4326,
            CoordinateSystem = CoordinateReferenceSystem.Get(4326)
        };
        var first = new RasterStyle();
        var filtered = new RasterStyle { Filter = StyleValueFactory.Constant<bool?>(false) };
        var last = new RasterStyle();
        var fallback = new RasterStyle();
        var contextSeen = false;
        var ordinary = new StyleGroup
        {
            Filter = new CompiledStyleValue<bool?>(context =>
            {
                contextSeen = context.Feature == null && context.Scale == 1 && context.Zoom == null;
                return true;
            }),
            Styles = [first, filtered, last]
        };
        var otherwise = new StyleGroup { IsElseRule = true, Styles = [fallback] };
        var ignored = new StyleGroup { Filter = StyleValueFactory.Constant<bool?>(false), Styles = [new RasterStyle()] };
        var layer = new Layer(null, [], "test", source, [ignored, otherwise, ordinary]);
        var viewport = new Viewport { Extent = bounds, Width = 256, Height = 256 };
        var zoom = new Zoom(1, ZoomUnits.Scale);
        using var graphics = new RecordingGraphics();

        await layer.RenderAsync(graphics, viewport, 4326, zoom);
        Assert.True(contextSeen);
        Assert.Equal(new[] { first, last }, graphics.Styles);

        ordinary.Filter = StyleValueFactory.Constant<bool?>(false);
        graphics.Styles.Clear();
        await layer.RenderAsync(graphics, viewport, 4326, zoom);
        Assert.Equal(new[] { fallback }, graphics.Styles);

        if (tiled)
        {
            layer.StyleGroups.Clear();
            graphics.Styles.Clear();
            await layer.RenderAsync(graphics, viewport, 4326, zoom);
            Assert.Single(graphics.Styles);
        }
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
        var source = tiled ? (ISource)new TestTileSource(bounds) : new TestRasterSource(bounds)
        {
            Srid = 4326,
            CoordinateSystem = CoordinateReferenceSystem.Get(4326)
        };
        var style = new RasterStyle
        {
            Opacity = new CompiledStyleValue<float?>(context =>
                (context.Scale ?? context.Zoom) == 1 ? 0.25f : 0.75f)
        };
        var layer = new Layer(null, [], "pixels", source, [new StyleGroup { Styles = [style] }]);
        var viewport = new Viewport { Extent = bounds, Width = 256, Height = 256 };
        foreach (var (value, alpha) in new[] { (1d, 64), (2d, 191) })
        {
            using var graphics = new SkiaGraphicsService(256, 256);
            await layer.RenderAsync(graphics, viewport, 4326, new Zoom(value, units));
            using var stream = graphics.GetImage("image/png");
            using var bitmap = SkiaSharp.SKBitmap.Decode(stream);
            Assert.InRange(bitmap.GetPixel(128, 128).Alpha, alpha - 1, alpha + 1);
        }
    }

    /// <summary>真实配置加载后，显式空样式透明，旧无样式显示原瓦片，普通样式生效。</summary>
    [Fact]
    public async Task ConfiguredEmptyStyleDoesNotFallBackToRawTile()
    {
        var bounds = new Envelope(-0.9, 0.9, -0.9, 0.9);
        var configuration = JObject.Parse("""
            {
              "styleGroups": {
                "tile-half-opacity-regression": {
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
        var styleStore = new StyleGroupStore();
        await styleStore.RefreshAsync([configuration]);
        var sourceStore = new TestSourceStore(new TestTileSource(bounds));
        var layerStore = new LayerStore(styleStore, new ResourceGroupStore(), sourceStore,
            new SldStore("no-sld-for-tile-regression"));
        await layerStore.RefreshAsync([configuration]);
        var viewport = new Viewport { Extent = bounds, Width = 256, Height = 256 };

        foreach (var (name, expectedAlpha) in new[]
                 {
                     ("legacy-tile-regression", 255),
                     ("empty-tile-regression", 0),
                     ("styled-tile-regression", 128)
                 })
        {
            var layer = await layerStore.FindAsync(name);
            Assert.NotNull(layer);
            using var graphics = new SkiaGraphicsService(256, 256);
            await layer.RenderAsync(graphics, viewport, 4326, new Zoom(1, ZoomUnits.Scale));
            using var stream = graphics.GetImage("image/png");
            using var bitmap = SkiaSharp.SKBitmap.Decode(stream);
            var pixel = bitmap.GetPixel(128, 128);
            Assert.InRange(pixel.Alpha, expectedAlpha - (expectedAlpha == 0 ? 0 : 1), expectedAlpha);
            if (expectedAlpha > 0)
                Assert.True(pixel.Red > 240);
        }
    }

    private class TestRasterSource(Envelope bounds) : RasterSource
    {
        public override Envelope Envelope => bounds;
        public override Task<ImageData> GetImageAsync(Envelope extent) => Task.FromResult(CreateImage());
        public override Task LoadAsync() => Task.CompletedTask;
        public override ISource Clone() => this;
        public override void Dispose() { }
        public TestRasterSource() : this(new Envelope(-1, 1, -1, 1)) { }

        protected static ImageData CreateImage()
        {
            var pixels = new byte[256 * 256 * 4];
            for (var i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = 255;
                pixels[i + 3] = 255;
            }
            return new ImageData(pixels, ImageDataType.Pixels, 256, 256);
        }
    }

    private sealed class TestTileSource : TestRasterSource, ITiledSource
    {
        public TestTileSource(Envelope bounds) : base(bounds)
        {
            Srid = 4326;
            CoordinateSystem = CoordinateReferenceSystem.Get(4326);
            GridSet = GridSetFactory.CreateGridSet("test", 4326, new Envelope(-1, 1, -1, 1),
                false, [2d / 256], null, 1, 0.00028, null, 256, 256, false);
        }

        public GridSet GridSet { get; set; }
        public Task<ImageData> GetImageAsync(string matrix, int col, int row) =>
            Task.FromResult(CreateImage());
    }

    private sealed class RecordingGraphics : IGraphicsService
    {
        public readonly List<RasterStyle> Styles = [];
        public string TraceIdentifier { get; set; }
        public int Width => 256;
        public int Height => 256;
        public Stream GetImage(string format, bool bordered = false) => Stream.Null;
        public void Render(Envelope extent, Envelope geometry, ImageData image, RasterStyle style) => Styles.Add(style);
        public void Render(Envelope extent, Envelope geometry, ImageData image, RasterStyle style, ExpressionContext context) =>
            Styles.Add(style);
        public void Render(Envelope extent, Geometry geometry, VectorStyle style, ExpressionContext context) =>
            throw new NotSupportedException();
        public void Dispose() { }
    }

    private sealed class TestSourceStore(ISource source) : ISourceStore
    {
        public Task RefreshAsync(List<JObject> configurations) => Task.CompletedTask;
        public ValueTask<ISource> FindAsync(string name) =>
            ValueTask.FromResult(name == "tile-source" ? source : null);
        public ValueTask<List<ISource>> GetAllAsync() => ValueTask.FromResult(new List<ISource> { source });
    }
}
