using System;
using System.Collections.Immutable;
using System.Threading.Tasks;
using System.Threading;
using NetTopologySuite.Geometries;
using SkiaSharp;
using Xunit;
using ZMap;
using ZMap.Infrastructure;
using ZMap.Model;
using ZMap.Rendering;
using ZMap.Renderer.SkiaSharp;
using ZMap.Runtime;
using ZMap.Source;
using ZMap.Style;
using ZMap.TileGrid;
using ZServer.Rendering;
using ZServer.Runtime;

namespace ZServer.Tests;

/// <summary>验证栅格跨坐标系绘制按输出像素反向投影，而非线性拉伸源外框。</summary>
public class RasterReprojectionTests
{
    /// <summary>高纬度 Mercator 输出中心落在其反投影纬度对应的源像素。</summary>
    [Fact]
    public void GeographicRasterUsesInverseMercatorAtHighLatitude()
    {
        var sourceExtent = new Envelope(0, 10, 0, 80);
        var viewport = sourceExtent.Transform(4326, 3857);
        var backend = new SkiaImageRenderBackend();
        using var target = backend.CreateTarget(new RenderTargetDescriptor(32, 200,
            new ModelExtent(viewport.MinX, viewport.MinY, viewport.MaxX, viewport.MaxY), 3857,
            "image/png", true, null, 1));
        var pixels = new byte[80 * 4];
        for (var row = 0; row < 80; row++)
        {
            pixels[row * 4] = (byte)(row * 3);
            pixels[row * 4 + 3] = 255;
        }
        var projected = Assert.IsAssignableFrom<IProjectedRasterTarget>(target);
        projected.DrawProjectedRaster(sourceExtent, CoordinateReferenceSystem.Get(4326),
            CoordinateReferenceSystem.Get(3857), new ImageData(pixels, ImageDataType.Pixels, 1, 80),
            new RasterSymbolizer(), new ExpressionContext(), CancellationToken.None);
        using var stream = target.Encode("image/png", false, CancellationToken.None);
        using var bitmap = SKBitmap.Decode(stream);
        Assert.NotNull(bitmap);
        const int outputY = 100;
        var projectedY = viewport.MaxY - (outputY + 0.5) * viewport.Height / 200;
        var latitude = Math.Atan(Math.Sinh(projectedY / 6378137.0)) * 180 / Math.PI;
        var sourceRow = (int)(80 - latitude);
        var pixel = bitmap.GetPixel(16, outputY);
        Assert.InRange(pixel.Red, sourceRow * 3 - 1, sourceRow * 3 + 1);
        Assert.Equal(255, pixel.Alpha);
        Assert.True(Math.Abs(pixel.Red - 120) > 20, "Result must differ from affine stretching.");
    }

    /// <summary>经纬度输出反向映射到 Mercator 源时，同样按真实投影位置选择像素。</summary>
    [Fact]
    public void MercatorRasterUsesInverseProjectionForGeographicOutput()
    {
        var viewport = new Envelope(0, 10, 0, 80);
        var sourceExtent = viewport.Transform(4326, 3857);
        var backend = new SkiaImageRenderBackend();
        using var target = backend.CreateTarget(new RenderTargetDescriptor(32, 200,
            new ModelExtent(0, 0, 10, 80), 4326, "image/png", true, null, 1));
        var pixels = new byte[80 * 4];
        for (var row = 0; row < 80; row++)
        {
            pixels[row * 4] = (byte)(row * 3);
            pixels[row * 4 + 3] = 255;
        }
        ((IProjectedRasterTarget)target).DrawProjectedRaster(sourceExtent, CoordinateReferenceSystem.Get(3857),
            CoordinateReferenceSystem.Get(4326), new ImageData(pixels, ImageDataType.Pixels, 1, 80),
            new RasterSymbolizer(), new ExpressionContext(), CancellationToken.None);
        using var stream = target.Encode("image/png", false, CancellationToken.None);
        using var bitmap = SKBitmap.Decode(stream);
        const int outputY = 100;
        var latitude = 80 - (outputY + 0.5) * 80 / 200;
        var projectedY = 6378137.0 * Math.Log(Math.Tan(Math.PI / 4 + latitude * Math.PI / 360));
        var sourceRow = (int)((sourceExtent.MaxY - projectedY) / sourceExtent.Height * 80);
        Assert.InRange(bitmap.GetPixel(16, outputY).Red, sourceRow * 3 - 1, sourceRow * 3 + 1);
        Assert.Equal(255, bitmap.GetPixel(16, outputY).Alpha);
    }

    /// <summary>相邻源瓦片投影后恰好覆盖输出，不得发生空缝或覆盖相邻瓦片。</summary>
    [Fact]
    public void AdjacentProjectedTilesCoverViewportWithoutSeams()
    {
        var source = new Envelope(0, 10, 0, 80);
        var viewport = source.Transform(4326, 3857);
        var backend = new SkiaImageRenderBackend();
        using var target = backend.CreateTarget(new RenderTargetDescriptor(32, 200,
            new ModelExtent(viewport.MinX, viewport.MinY, viewport.MaxX, viewport.MaxY), 3857,
            "image/png", true, null, 1));
        var projected = (IProjectedRasterTarget)target;
        var sourceCrs = CoordinateReferenceSystem.Get(4326);
        var targetCrs = CoordinateReferenceSystem.Get(3857);
        projected.DrawProjectedRaster(new Envelope(0, 5, 0, 80), sourceCrs, targetCrs,
            new ImageData(new byte[] { 255, 0, 0, 255 }, ImageDataType.Pixels, 1, 1),
            new RasterSymbolizer(), new ExpressionContext(), CancellationToken.None);
        projected.DrawProjectedRaster(new Envelope(5, 10, 0, 80), sourceCrs, targetCrs,
            new ImageData(new byte[] { 0, 255, 0, 255 }, ImageDataType.Pixels, 1, 1),
            new RasterSymbolizer(), new ExpressionContext(), CancellationToken.None);
        using var stream = target.Encode("image/png", false, CancellationToken.None);
        using var bitmap = SKBitmap.Decode(stream);
        Assert.Equal(SKColors.Red, bitmap.GetPixel(15, 100));
        Assert.Equal(SKColors.Lime, bitmap.GetPixel(16, 100));
    }

    /// <summary>请求取消时不应完成影像绘制。</summary>
    [Fact]
    public void CancelledReprojectionThrows()
    {
        var backend = new SkiaImageRenderBackend();
        using var target = backend.CreateTarget(new RenderTargetDescriptor(4, 4, new ModelExtent(0, 0, 1, 1),
            3857, "image/png", true, null, 1));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            ((IProjectedRasterTarget)target).DrawProjectedRaster(new Envelope(0, 1, 0, 1),
                CoordinateReferenceSystem.Get(4326), CoordinateReferenceSystem.Get(3857),
                new ImageData(new byte[] { 255, 0, 0, 255 }, ImageDataType.Pixels, 1, 1),
                new RasterSymbolizer(), new ExpressionContext(), cancellation.Token));
    }

    /// <summary>瓦片经完整渲染服务时按源网格读取并按像素投影到高纬度输出。</summary>
    [Fact]
    public async Task TileReaderUsesSourceGridAndInverseProjection()
    {
        var sourceExtent = new Envelope(0, 10, 0, 80);
        var viewport = sourceExtent.Transform(4326, 3857);
        var provider = new GradientTileProvider(sourceExtent);
        var binding = new LayerDataBinding { SourceId = "gradient" };
        var sheet = new StyleSheet([new StyleRule { Id = "r", Name = "r",
            Symbolizers = [new RasterSymbolizer()] }], "s");
        var definition = new LayerDefinition
        {
            Id = "gradient", Name = "gradient", Enabled = true, DataBinding = binding,
            AvailableStyles = ["s"], DefaultStyleSheetId = "s"
        };
        var info = new SourceInfo { Srid = 4326, Format = "synthetic", Extent = new ModelExtent(0, 0, 10, 80) };
        var layer = new RuntimeLayer(definition, null, binding, [sheet], sheet,
            new FileSourceDefinition { Id = "gradient", Name = "gradient", Uri = "synthetic" },
            SourceOpenContext.ForFiles(), info, provider);
        var request = new RenderRequest([new RuntimeLayerSelection(layer, sheet, null, 0)], 1,
            new Viewport { Width = 32, Height = 200, Extent = viewport, Transparent = true },
            3857, new Zoom(1, ZoomUnits.Scale), "image/png", true, null, 1,
            ImmutableDictionary<string, object>.Empty, CancellationToken.None)
        {
            Tile = new TileRenderAddress("output-grid", "output-matrix", 7, 9)
        };
        await using var output = await new RenderService(new SkiaImageRenderBackend())
            .RenderAsync(request);
        using var bitmap = SKBitmap.Decode(output);
        var projectedY = viewport.MaxY - 100.5 * viewport.Height / 200;
        var latitude = Math.Atan(Math.Sinh(projectedY / 6378137.0)) * 180 / Math.PI;
        Assert.InRange(bitmap.GetPixel(16, 100).Red, (int)(80 - latitude) * 3 - 1, (int)(80 - latitude) * 3 + 1);
        Assert.Equal("source", provider.LastRequest.GridSet);
        Assert.Equal("0", provider.LastRequest.Matrix);
        Assert.Equal(0, provider.LastRequest.Column);
        Assert.Equal(0, provider.LastRequest.Row);
    }

    /// <summary>原始栅格按源 CRS 读取视口并投影到 Web Mercator 输出。</summary>
    [Fact]
    public async Task RasterReaderReceivesSourceViewportAndProjectsPixels()
    {
        var sourceExtent = new Envelope(0, 10, 0, 80);
        var viewport = sourceExtent.Transform(4326, 3857);
        var provider = new GradientRasterProvider();
        var binding = new LayerDataBinding { SourceId = "gradient" };
        var sheet = new StyleSheet([new StyleRule { Id = "r", Name = "r",
            Symbolizers = [new RasterSymbolizer()] }], "s");
        var definition = new LayerDefinition
        {
            Id = "gradient", Name = "gradient", Enabled = true, DataBinding = binding,
            AvailableStyles = ["s"], DefaultStyleSheetId = "s"
        };
        var info = new SourceInfo { Srid = 4326, Format = "synthetic", Extent = new ModelExtent(0, 0, 10, 80) };
        var layer = new RuntimeLayer(definition, null, binding, [sheet], sheet,
            new FileSourceDefinition { Id = "gradient", Name = "gradient", Uri = "synthetic" },
            SourceOpenContext.ForFiles(), info, provider);
        var request = new RenderRequest([new RuntimeLayerSelection(layer, sheet, null, 0)], 1,
            new Viewport { Width = 32, Height = 200, Extent = viewport, Transparent = true },
            3857, new Zoom(1, ZoomUnits.Scale), "image/png", true, null, 1,
            ImmutableDictionary<string, object>.Empty, CancellationToken.None);
        await using var output = await new RenderService(new SkiaImageRenderBackend())
            .RenderAsync(request);
        using var bitmap = SKBitmap.Decode(output);
        var latitude = Math.Atan(Math.Sinh((viewport.MaxY - 100.5 * viewport.Height / 200) / 6378137.0)) * 180 / Math.PI;
        Assert.InRange(bitmap.GetPixel(16, 100).Red, (int)(80 - latitude) * 3 - 1, (int)(80 - latitude) * 3 + 1);
        Assert.InRange(provider.LastRequest.Extent.MaxY, 79.999, 80.001);
        Assert.InRange(provider.LastRequest.Extent.MaxX, 9.999, 10.001);
    }

    private static ImageData CreateGradient()
    {
        var pixels = new byte[10 * 80 * 4];
        for (var y = 0; y < 80; y++)
            for (var x = 0; x < 10; x++)
            {
                var index = (y * 10 + x) * 4;
                pixels[index] = (byte)(y * 3);
                pixels[index + 3] = 255;
            }
        return new ImageData(pixels, ImageDataType.Pixels, 10, 80);
    }

    private sealed class GradientRasterProvider : ISourceProvider
    {
        public RasterReadRequest LastRequest { get; private set; }
        public string ProviderId => "gradient";
        public SourceDataKind DataKind => SourceDataKind.Raster;
        public Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
            CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ISourceReader> OpenAsync(SourceDefinition definition, SourceInfo info,
            SourceOpenContext context, CancellationToken cancellationToken) =>
            Task.FromResult<ISourceReader>(new Reader(this, info));
        private sealed class Reader(GradientRasterProvider owner, SourceInfo info) : IRasterReader
        {
            public SourceInfo Info => info;
            public Task<ImageData> ReadAsync(RasterReadRequest request, CancellationToken cancellationToken)
            {
                owner.LastRequest = request;
                return Task.FromResult(CreateGradient());
            }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class GradientTileProvider : ISourceProvider
    {
        private readonly GridSet _grid;
        public TileReadRequest LastRequest { get; private set; }
        public GradientTileProvider(Envelope extent)
        {
            _grid = new GridSet { Name = "source", SRID = 4326, Extent = extent, TileWidth = 10, TileHeight = 80 };
            _grid.AppendGrid(new Grid(0) { Name = "0", Resolution = 1, ScaleDenominator = 1,
                NumTilesWidth = 1, NumTilesHeight = 1 });
        }
        public string ProviderId => "gradient";
        public SourceDataKind DataKind => SourceDataKind.Tile;
        public Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
            CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ISourceReader> OpenAsync(SourceDefinition definition, SourceInfo info,
            SourceOpenContext context, CancellationToken cancellationToken) =>
            Task.FromResult<ISourceReader>(new Reader(this, info));

        private sealed class Reader(GradientTileProvider owner, SourceInfo info) : ISpatialTileReader
        {
            public SourceInfo Info => info;
            public GridSet GridSet => owner._grid;
            public ProjNet.CoordinateSystems.CoordinateSystem CoordinateSystem => CoordinateReferenceSystem.Get(4326);
            public Task<ImageData> ReadAsync(TileReadRequest request, CancellationToken cancellationToken)
            {
                owner.LastRequest = request;
                return Task.FromResult(CreateGradient());
            }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
