using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using NetTopologySuite.Geometries;
using SkiaSharp;
using Xunit;
using ZMap;
using ZMap.Engine.Rendering;
using ZMap.Engine.Runtime;
using ZMap.Model;
using ZMap.Rendering;
using ZMap.Renderer.SkiaSharp;
using ZMap.Runtime;
using ZMap.Source;
using ZMap.Style;
using ZMap.TileGrid;

namespace ZServer.Tests;

/// <summary>验证 V2 RenderService 的请求校验、后端能力和资源释放。</summary>
public class RenderServiceTests
{
    /// <summary>无效画布尺寸在创建绘制目标前被拒绝，并保留尺寸上限的边界约束。</summary>
    /// <param name="width">请求的画布宽度。</param>
    /// <param name="height">请求的画布高度。</param>
    [Theory]
    [InlineData(0, 16)]
    [InlineData(16, -1)]
    [InlineData(RenderLimits.MaxWidth + 1, 16)]
    [InlineData(16, RenderLimits.MaxHeight + 1)]
    public async Task InvalidViewportSizeIsRejectedBeforeTargetCreation(int width, int height)
    {
        var backend = new FakeBackend();
        var request = CreateRequest(CancellationToken.None) with
        {
            Viewport = new Viewport { Width = width, Height = height, Extent = new Envelope(0, 1, 0, 1) }
        };
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => new RenderService(backend).RenderAsync(request));
        Assert.Equal(0, backend.TargetsCreated);
        Assert.True(RenderLimits.IsValidSize(RenderLimits.MaxWidth, RenderLimits.MaxHeight));
        Assert.Equal((long)RenderLimits.MaxWidth * RenderLimits.MaxHeight, RenderLimits.MaxPixels);
    }

    /// <summary>缺失、空、退化或非有限范围在创建目标前被拒绝。</summary>
    [Fact]
    public async Task InvalidExtentIsRejectedBeforeTargetCreation()
    {
        var extents = new Envelope[]
        {
            null, new(), new(0, 0, 0, 1), new(0, 1, 0, 0),
            new(0, double.PositiveInfinity, 0, 1),
            new(-double.MaxValue, double.MaxValue, 0, 1)
        };
        foreach (var extent in extents)
        {
            var backend = new FakeBackend();
            var request = CreateRequest(CancellationToken.None) with
            {
                Viewport = new Viewport { Width = 16, Height = 16, Extent = extent }
            };
            await Assert.ThrowsAsync<ArgumentException>(() => new RenderService(backend).RenderAsync(request));
            Assert.Equal(0, backend.TargetsCreated);
        }
    }

    /// <summary>空选择仍能创建目标并编码输出。</summary>
    [Fact]
    public async Task EmptySelectionEncodesThroughBackend()
    {
        var backend = new FakeBackend();
        var service = new RenderService(backend);
        var stream = await service.RenderAsync(CreateRequest(CancellationToken.None));

        Assert.Equal("encoded", await new StreamReader(stream).ReadToEndAsync());
        Assert.Equal(1, backend.TargetsCreated);
        Assert.Equal(1, backend.TargetsDisposed);
        stream.Dispose();
    }

    /// <summary>引擎接受不可定位的编码输出流，交由协议层按流式响应处理。</summary>
    [Fact]
    public async Task NonSeekableEncodedStreamIsReturnedToCaller()
    {
        var backend = new FakeBackend { ReturnNonSeekable = true };
        await using var stream = await new RenderService(backend).RenderAsync(CreateRequest(CancellationToken.None));

        Assert.False(stream.CanSeek);
        Assert.Equal("encoded", await new StreamReader(stream).ReadToEndAsync());
        Assert.Equal(1, backend.TargetsDisposed);
    }

    /// <summary>后端返回空编码流时拒绝成功输出并释放流与绘制目标。</summary>
    [Fact]
    public async Task EmptyEncodedStreamIsRejectedAndDisposed()
    {
        var backend = new FakeBackend { ReturnEmpty = true };
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new RenderService(backend).RenderAsync(CreateRequest(CancellationToken.None)));
        Assert.Equal(1, backend.TargetsDisposed);
        Assert.False(backend.LastOutput.CanRead);
    }

    /// <summary>后端未创建目标时明确失败，不进入编码。</summary>
    [Fact]
    public async Task NullTargetIsRejected()
    {
        var backend = new FakeBackend { ReturnNullTarget = true };
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new RenderService(backend).RenderAsync(CreateRequest(CancellationToken.None)));
        Assert.Equal(1, backend.TargetsCreated);
        Assert.Null(backend.LastOutput);
    }

    /// <summary>编码期间取消会释放已生成的流，不能返回成功输出。</summary>
    [Fact]
    public async Task CancellationAfterEncodingDisposesOutput()
    {
        using var cancellation = new CancellationTokenSource();
        var backend = new FakeBackend { OnEncode = cancellation.Cancel };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new RenderService(backend).RenderAsync(CreateRequest(cancellation.Token)));
        Assert.Equal(1, backend.TargetsDisposed);
        Assert.False(backend.LastOutput.CanRead);
    }

    /// <summary>后端不支持的格式在创建目标前被拒绝。</summary>
    [Fact]
    public async Task UnsupportedFormatIsRejected()
    {
        var backend = new FakeBackend { SupportsEncoding = false };
        var service = new RenderService(backend);
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            service.RenderAsync(CreateRequest(CancellationToken.None)));
        Assert.Equal(0, backend.TargetsCreated);
    }

    /// <summary>真实 Skia 后端拒绝未知格式及不支持透明背景的 JPEG 请求。</summary>
    /// <param name="format">请求的图片格式。</param>
    /// <param name="transparent">是否请求透明背景。</param>
    [Theory]
    [InlineData("image/svg+xml", false)]
    [InlineData("image/gif", false)]
    [InlineData("image/jpeg", true)]
    public async Task SkiaRejectsUnsupportedOutput(string format, bool transparent)
    {
        var request = CreateRequest(CancellationToken.None) with { Format = format, Transparent = transparent };
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            new RenderService(new SkiaImageRenderBackend()).RenderAsync(request));
    }

    /// <summary>取消请求不产生成功输出并释放目标。</summary>
    [Fact]
    public async Task CancellationIsObservedBeforeTargetCreation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var backend = new FakeBackend();
        var service = new RenderService(backend);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.RenderAsync(CreateRequest(cancellation.Token)));
        Assert.Equal(0, backend.TargetsCreated);
    }

    /// <summary>矢量、栅格和瓦片读取期间取消时释放请求 Reader 和绘制目标。</summary>
    /// <param name="kind">需要验证的源数据类型。</param>
    [Theory]
    [InlineData(SourceDataKind.Vector)]
    [InlineData(SourceDataKind.Raster)]
    [InlineData(SourceDataKind.Tile)]
    public async Task CancellationDuringReadDisposesReaderAndTarget(SourceDataKind kind)
    {
        using var cancellation = new CancellationTokenSource();
        var provider = new BlockingProvider(kind);
        var original = CreateSolidLayer("blocking", 255, 0);
        var oldLayer = original.Layer;
        var definition = new LayerDefinition
        {
            Id = "blocking", Name = "blocking", DataBinding = oldLayer.DataBinding,
            AvailableStyles = ["blocking"], DefaultStyleSheetId = "blocking", Enabled = true
        };
        var layer = new RuntimeLayer(definition, null, oldLayer.DataBinding, [original.StyleSheet],
            original.StyleSheet, oldLayer.SourceDefinition, oldLayer.SourceOpenContext, oldLayer.SourceInfo, provider);
        var request = CreateRequest(cancellation.Token) with
        {
            Selections = [new RuntimeLayerSelection(layer, original.StyleSheet, null, 0)]
        };
        var backend = new FakeBackend();
        var pending = new RenderService(backend).RenderAsync(request);
        try
        {
            await provider.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            cancellation.Cancel();
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.True(provider.ObservedToken.IsCancellationRequested);
        Assert.True(provider.Disposed);
        Assert.Equal(1, backend.TargetsCreated);
        Assert.Equal(1, backend.TargetsDisposed);
    }

    /// <summary>Reader 清理失败不会中断其他资源释放或覆盖原始渲染错误。</summary>
    [Fact]
    public async Task ReaderDisposalFailurePreservesOriginalErrorAndReleasesResources()
    {
        var backend = new FakeBackend();
        var request = CreateRequest(CancellationToken.None);
        var disposed = false;
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await using var context = new RenderContext(request, backend.CreateTarget(
                new RenderTargetDescriptor(32, 32, request.Viewport.Extent.ToModelExtent(),
                    true, "#000000")));
            context.Track(new AsyncResource(() => disposed = true));
            context.Track(new AsyncResource(() => throw new InvalidOperationException("dispose failure")));
            throw new InvalidOperationException("render failure");
        });
        Assert.Equal("render failure", exception.Message);
        Assert.True(disposed);
        Assert.Equal(1, backend.TargetsDisposed);
    }

    /// <summary>Skia 适配器可在新 RenderService 下编码空画布。</summary>
    [Fact]
    public async Task SkiaBackendEncodesEmptyCanvas()
    {
        var service = new RenderService(new SkiaImageRenderBackend());
        await using var stream = await service.RenderAsync(CreateRequest(CancellationToken.None));

        Assert.True(stream.Length > 0);
    }

    /// <summary>V2 目标直接绘制矢量面，真实编码像素保留颜色与透明背景。</summary>
    [Fact]
    public void SkiaTargetDrawsVectorSymbolizerWithExpectedPixels()
    {
        var geometry = new GeometryFactory().ToGeometry(new Envelope(2, 8, 2, 8));
        var descriptor = new RenderTargetDescriptor(32, 32, new ModelExtent(0, 0, 10, 10),
            true, "#000000");
        using var target = new SkiaImageRenderBackend().CreateTarget(descriptor);
        target.Draw(geometry, new EvaluatedFillSymbolizer(
            "#c73412", 1, true, null, null, null, null, false), CancellationToken.None);
        using var stream = target.Encode("image/png", false, CancellationToken.None);
        using var bitmap = SKBitmap.Decode(stream);

        Assert.NotNull(bitmap);
        Assert.Equal(new SKColor(0xc7, 0x34, 0x12, 0xff), bitmap.GetPixel(16, 16));
        Assert.Equal(0, bitmap.GetPixel(0, 0).Alpha);
    }

    /// <summary>Skia 后端可以直接消费已求值参数，不需要执行样式表达式。</summary>
    [Fact]
    public void SkiaTargetConsumesEvaluatedParameters()
    {
        var geometry = new GeometryFactory().ToGeometry(new Envelope(2, 8, 2, 8));
        var descriptor = new RenderTargetDescriptor(32, 32, new ModelExtent(0, 0, 10, 10),
            true, "#000000");
        using var target = new SkiaImageRenderBackend().CreateTarget(descriptor);
        var evaluatedTarget = Assert.IsAssignableFrom<IEvaluatedRenderTarget>(target);
        evaluatedTarget.Draw(geometry, new EvaluatedFillSymbolizer(
            "#c73412", 1, true, null, null, null, null, false), CancellationToken.None);
        using var stream = target.Encode("image/png", false, CancellationToken.None);
        using var bitmap = SKBitmap.Decode(stream);
        Assert.Equal(new SKColor(0xc7, 0x34, 0x12, 0xff), bitmap.GetPixel(16, 16));
    }

    /// <summary>Skia 矢量输出与旧目标记录的完整 RGBA 像素基线一致。</summary>
    /// <param name="transparent">是否使用透明画布。</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SkiaTargetMatchesRecordedVectorPixels(bool transparent)
    {
        var extent = new Envelope(0, 10, 0, 10);
        var geometry = new GeometryFactory().ToGeometry(new Envelope(2, 8, 2, 8));
        var descriptor = new RenderTargetDescriptor(32, 32, new ModelExtent(0, 0, 10, 10),
            transparent, "0x112233");
        using var target = new SkiaImageRenderBackend().CreateTarget(descriptor);
        target.Draw(geometry, new EvaluatedFillSymbolizer(
            "#c73412", 1, true, null, null, null, null, false), CancellationToken.None);
        using var newStream = target.Encode("image/png", false, CancellationToken.None);
        using var newBitmap = SKBitmap.Decode(newStream);

        Assert.NotNull(newBitmap);
        Assert.Equal(32, newBitmap.Width);
        Assert.Equal(32, newBitmap.Height);
        var expected = transparent
            ? "9A3A198B78CAD6FE4D75A2BEA88B43A79FBFB95865D533D24F24BD02A01CC564"
            : "1DC55F6E10B3ED759D39F06033B76AC1C19CE9B9690A4B1F5C46F156D9ECE9E4";
        Assert.Equal(expected, PixelBaseline.Digest(newBitmap));
    }

    /// <summary>绘制前取消或符号器不受支持时不执行部分绘制。</summary>
    [Fact]
    public void SkiaTargetRejectsCancelledOrUnsupportedVectorDraw()
    {
        var geometry = new GeometryFactory().ToGeometry(new Envelope(2, 8, 2, 8));
        var descriptor = new RenderTargetDescriptor(16, 16, new ModelExtent(0, 0, 10, 10),
            true, "#000000");
        using var target = new SkiaImageRenderBackend().CreateTarget(descriptor);
        var evaluatedTarget = Assert.IsAssignableFrom<IEvaluatedRenderTarget>(target);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            evaluatedTarget.Draw(geometry, new EvaluatedFillSymbolizer(
                "#000000", 1, true, null, null, null, null, false), cancellation.Token));
        Assert.Throws<NotSupportedException>(() =>
            evaluatedTarget.Draw(geometry, new UnsupportedEvaluatedSymbolizer(), CancellationToken.None));
        using var stream = target.Encode("image/png", false, CancellationToken.None);
        using var bitmap = SKBitmap.Decode(stream);
        Assert.Equal(0, bitmap.GetPixel(8, 8).Alpha);
    }

    private sealed record UnsupportedEvaluatedSymbolizer : EvaluatedSymbolizer;

    /// <summary>请求中首个图层位于最上方，与旧 Map 的倒序叠放保持一致。</summary>
    [Fact]
    public async Task FirstRequestedLayerIsDrawnOnTop()
    {
        var top = CreateSolidLayer("top", 255, 0);
        var bottom = CreateSolidLayer("bottom", 0, 255);
        var request = CreateRequest(CancellationToken.None) with
        {
            Selections = [top, bottom],
            Viewport = new Viewport { Width = 4, Height = 4, Extent = new Envelope(0, 1, 0, 1) }
        };
        await using var stream = await new RenderService(new SkiaImageRenderBackend())
            .RenderAsync(request);
        using var bitmap = SKBitmap.Decode(stream);
        Assert.NotNull(bitmap);
        var pixel = bitmap.GetPixel(2, 2);
        Assert.Equal(255, pixel.Red);
        Assert.Equal(0, pixel.Blue);
        Assert.Equal(255, pixel.Alpha);
    }

    /// <summary>运行时栅格符号器按请求顺序混合半透明图层。</summary>
    [Fact]
    public async Task SemiTransparentRasterLayersBlendInRequestOrder()
    {
        var bottom = CreateSolidLayer("red", 255, 0);
        var top = CreateSolidLayer("blue", 0, 255);
        var sheet = new StyleSheet(
            [new StyleRule
            {
                Id = "half-blue", Name = "half-blue",
                Symbolizers = [new RasterSymbolizer { Opacity = StyleValueFactory.Constant<float?>(0.5f) }]
            }], "half-blue");
        top = top with { StyleSheet = sheet };
        var request = CreateRequest(CancellationToken.None) with
        {
            Selections = [top, bottom],
            Viewport = new Viewport { Width = 32, Height = 32, Extent = new Envelope(0, 1, 0, 1) }
        };
        await using var stream = await new RenderService(new SkiaImageRenderBackend()).RenderAsync(request);
        using var bitmap = SKBitmap.Decode(stream);
        Assert.NotNull(bitmap);
        var pixel = bitmap.GetPixel(16, 16);
        Assert.InRange(pixel.Red, 126, 128);
        Assert.Equal(0, pixel.Green);
        Assert.InRange(pixel.Blue, 127, 128);
        Assert.Equal(255, pixel.Alpha);
    }

    /// <summary>共享渲染服务的并发请求各自持有画布，输出颜色不会互相污染。</summary>
    [Fact]
    public async Task ConcurrentRequestsUseIndependentCanvases()
    {
        var renderer = new RenderService(new SkiaImageRenderBackend());
        var tasks = Enumerable.Range(0, 24).Select(index => Task.Run(async () =>
        {
            var red = (byte)(index * 10);
            var blue = (byte)(255 - red);
            var request = CreateRequest(CancellationToken.None) with
            {
                Selections = [CreateSolidLayer("concurrent-" + index, red, blue)],
                Viewport = new Viewport
                {
                    Width = 32, Height = 32, Extent = new Envelope(0, 1, 0, 1)
                }
            };
            await using var stream = await renderer.RenderAsync(request);
            using var bitmap = SKBitmap.Decode(stream);
            Assert.NotNull(bitmap);
            var pixel = bitmap.GetPixel(16, 16);
            Assert.Equal(red, pixel.Red);
            Assert.Equal(blue, pixel.Blue);
            Assert.Equal(255, pixel.Alpha);
        }));
        await Task.WhenAll(tasks);
    }

    /// <summary>实际影像只覆盖视口一部分时，剩余画布保持透明且影像不会被拉伸到整个视口。</summary>
    [Fact]
    public async Task RasterIsPlacedAtItsActualExtent()
    {
        var selection = CreateSolidLayer("partial", 255, 0);
        Assert.IsType<SolidProvider>(selection.Layer.SourceProvider).ImageExtent = new Envelope(0, 0.5, 0, 1);
        var request = CreateRequest(CancellationToken.None) with
        {
            Selections = [selection],
            Viewport = new Viewport { Width = 8, Height = 8, Extent = new Envelope(0, 1, 0, 1) }
        };
        await using var stream = await new RenderService(new SkiaImageRenderBackend())
            .RenderAsync(request);
        using var bitmap = SKBitmap.Decode(stream);
        Assert.Equal(255, bitmap.GetPixel(1, 4).Red);
        Assert.Equal(255, bitmap.GetPixel(1, 4).Alpha);
        Assert.Equal(0, bitmap.GetPixel(6, 4).Alpha);
    }

    /// <summary>不可见的运行时图层不打开数据源，可见范围内的图层正常读取。</summary>
    [Theory]
    [InlineData(500, 0)]
    [InlineData(1500, 1)]
    [InlineData(2000, 0)]
    public async Task LayerVisibleLimitControlsSourceReads(double scale, int expectedReads)
    {
        var selection = CreateSolidLayer("limited", 255, 0, new VisibleLimit(VisibleLimitUnits.Scale, 1000, 2000));
        var provider = Assert.IsType<SolidProvider>(selection.Layer.SourceProvider);
        var request = CreateRequest(CancellationToken.None) with
        {
            Selections = [selection],
            Zoom = new Zoom(scale, ZoomUnits.Scale),
            Viewport = new Viewport { Width = 4, Height = 4, Extent = new Envelope(0, 1, 0, 1) }
        };
        await using var stream = await new RenderService(new SkiaImageRenderBackend())
            .RenderAsync(request);
        Assert.Equal(expectedReads, provider.OpenCount);
    }

    /// <summary>组级可见范围和图层级范围共同决定是否读取成员。</summary>
    [Theory]
    [InlineData(500, 0)]
    [InlineData(1500, 1)]
    [InlineData(2000, 0)]
    public async Task GroupVisibleLimitControlsSourceReads(double scale, int expectedReads)
    {
        var selection = CreateSolidLayer("limited", 255, 0) with
        {
            GroupVisibleLimit = new VisibleLimit(VisibleLimitUnits.Scale, 1000, 2000)
        };
        var provider = Assert.IsType<SolidProvider>(selection.Layer.SourceProvider);
        var request = CreateRequest(CancellationToken.None) with
        {
            Selections = [selection], Zoom = new Zoom(scale, ZoomUnits.Scale),
            Viewport = new Viewport { Width = 4, Height = 4, Extent = new Envelope(0, 1, 0, 1) }
        };
        await using var stream = await new RenderService(new SkiaImageRenderBackend())
            .RenderAsync(request);
        Assert.Equal(expectedReads, provider.OpenCount);
    }

    /// <summary>图层范围单位不匹配时报告错误，并且不打开数据源。</summary>
    /// <returns>异步渲染验证任务。</returns>
    [Fact]
    public async Task LayerVisibleLimitRejectsMismatchedUnits()
    {
        var selection = CreateSolidLayer("limited", 255, 0,
            new VisibleLimit(VisibleLimitUnits.Scale, 1000, 2000));
        var provider = Assert.IsType<SolidProvider>(selection.Layer.SourceProvider);
        var request = CreateRequest(CancellationToken.None) with
        {
            Selections = [selection],
            Zoom = new Zoom(1, ZoomUnits.Matrix),
            Viewport = new Viewport { Width = 4, Height = 4, Extent = new Envelope(0, 1, 0, 1) }
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new RenderService(new SkiaImageRenderBackend()).RenderAsync(request));
        Assert.Equal(0, provider.OpenCount);
    }

    /// <summary>矩阵缩放按视口分辨率选择源网格，不能把输出矩阵级别当成源比例尺。</summary>
    [Fact]
    public async Task MatrixZoomSelectsSourceGridByViewportResolution()
    {
        using var cancellation = new CancellationTokenSource();
        var provider = new BlockingProvider(SourceDataKind.Tile) { IncludeCoarseGrid = true };
        var original = CreateSolidLayer("matrix-source", 255, 0);
        var source = original.Layer;
        var definition = new LayerDefinition
        {
            Id = "matrix-source", Name = "matrix-source", DataBinding = source.DataBinding,
            AvailableStyles = ["matrix-source"], DefaultStyleSheetId = "matrix-source", Enabled = true
        };
        var layer = new RuntimeLayer(definition, null, source.DataBinding, [original.StyleSheet],
            original.StyleSheet, source.SourceDefinition, source.SourceOpenContext, source.SourceInfo, provider);
        var request = CreateRequest(cancellation.Token) with
        {
            Selections = [new RuntimeLayerSelection(layer, original.StyleSheet, null, 0)],
            Zoom = new Zoom(0, ZoomUnits.Matrix)
        };
        var render = new RenderService(new FakeBackend()).RenderAsync(request);
        try
        {
            await provider.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal("0", provider.RequestedMatrix);
        }
        finally
        {
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => render);
        }
    }

    private static RuntimeLayerSelection CreateSolidLayer(string id, byte red, byte blue, VisibleLimit? visible = null)
    {
        var binding = new LayerDataBinding { SourceId = id };
        var sheet = new StyleSheet([new StyleRule { Id = id, Name = id, Symbolizers = [new RasterSymbolizer()] }], id);
        var definition = new LayerDefinition
        {
            Id = id, Name = id, DataBinding = binding, AvailableStyles = [id], DefaultStyleSheetId = id,
            VisibleLimit = visible, Enabled = true
        };
        var info = new SourceInfo { Srid = 4326, Format = "synthetic", Extent = new ModelExtent(0, 0, 1, 1) };
        var layer = new RuntimeLayer(definition, null, binding, [sheet], sheet,
            new FileSourceDefinition { Id = id, Name = id, Uri = "synthetic" },
            SourceOpenContext.ForFiles(), info, new SolidProvider(red, blue));
        return new RuntimeLayerSelection(layer, sheet, null, 0);
    }

    private sealed class BlockingProvider(SourceDataKind kind) : ISourceProvider
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken ObservedToken { get; private set; }
        public bool Disposed { get; private set; }
        public bool IncludeCoarseGrid { get; init; }
        public string RequestedMatrix { get; private set; }
        public string ProviderId => "blocking";
        public SourceDataKind DataKind => kind;
        public Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
            CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ISourceReader> OpenAsync(SourceDefinition definition, SourceInfo info,
            SourceOpenContext context, CancellationToken cancellationToken) =>
            Task.FromResult<ISourceReader>(kind switch
            {
                SourceDataKind.Vector => new VectorReader(this, info),
                SourceDataKind.Raster => new RasterReader(this, info),
                SourceDataKind.Tile => new TileReader(this, info),
                _ => throw new NotSupportedException()
            });

        private async Task BlockAsync(CancellationToken cancellationToken)
        {
            ObservedToken = cancellationToken;
            Started.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        private sealed class VectorReader(BlockingProvider owner, SourceInfo info) : IVectorReader
        {
            public SourceInfo Info => info;
            public async IAsyncEnumerable<Feature> QueryAsync(VectorReadRequest request,
                [EnumeratorCancellation] CancellationToken cancellationToken)
            {
                await owner.BlockAsync(cancellationToken);
                yield break;
            }
            public ValueTask DisposeAsync() { owner.Disposed = true; return ValueTask.CompletedTask; }
        }

        private sealed class RasterReader(BlockingProvider owner, SourceInfo info) : IRasterReader
        {
            public SourceInfo Info => info;
            public async Task<ImageData> ReadAsync(RasterReadRequest request, CancellationToken cancellationToken)
            {
                await owner.BlockAsync(cancellationToken);
                return null;
            }
            public ValueTask DisposeAsync() { owner.Disposed = true; return ValueTask.CompletedTask; }
        }

        private sealed class TileReader : ISpatialTileReader
        {
            private readonly BlockingProvider _owner;
            public SourceInfo Info { get; }
            public GridSet GridSet { get; }
            public ProjNet.CoordinateSystems.CoordinateSystem CoordinateSystem => null;
            public TileReader(BlockingProvider owner, SourceInfo info)
            {
                _owner = owner;
                Info = info;
                GridSet = new GridSet { Name = "source", SRID = 4326, Extent = new Envelope(0, 1, 0, 1),
                    TileWidth = 32, TileHeight = 32 };
                GridSet.AppendGrid(new Grid(0) { Name = "0", Resolution = 1.0 / 32, ScaleDenominator = 1,
                    NumTilesWidth = 1, NumTilesHeight = 1 });
                if (owner.IncludeCoarseGrid)
                    GridSet.AppendGrid(new Grid(1) { Name = "coarse", Resolution = 1.0 / 8,
                        ScaleDenominator = 0.1, NumTilesWidth = 1, NumTilesHeight = 1 });
            }
            public async Task<ImageData> ReadAsync(TileReadRequest request, CancellationToken cancellationToken)
            {
                _owner.RequestedMatrix = request.Matrix;
                await _owner.BlockAsync(cancellationToken);
                return null;
            }
            public ValueTask DisposeAsync() { _owner.Disposed = true; return ValueTask.CompletedTask; }
        }
    }

    private sealed class SolidProvider(byte red, byte blue) : ISourceProvider
    {
        public Envelope ImageExtent { get; set; }
        public int OpenCount { get; private set; }
        public string ProviderId => "solid";
        public SourceDataKind DataKind => SourceDataKind.Raster;
        public Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
            CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ISourceReader> OpenAsync(SourceDefinition definition, SourceInfo info,
            SourceOpenContext context, CancellationToken cancellationToken)
        {
            OpenCount++;
            return Task.FromResult<ISourceReader>(new Reader(info, red, blue, ImageExtent));
        }
        private sealed class Reader(SourceInfo info, byte red, byte blue, Envelope imageExtent) : IRasterReader
        {
            public SourceInfo Info => info;
            public Task<ImageData> ReadAsync(RasterReadRequest request, CancellationToken cancellationToken)
            {
                var pixels = new byte[4 * 4 * 4];
                for (var index = 0; index < pixels.Length; index += 4)
                {
                    pixels[index] = red;
                    pixels[index + 2] = blue;
                    pixels[index + 3] = 255;
                }
                return Task.FromResult(new ImageData(pixels, ImageDataType.Pixels, 4, 4) { Extent = imageExtent });
            }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private static RenderRequest CreateRequest(CancellationToken cancellationToken)
    {
        return new RenderRequest(
            ImmutableArray<RuntimeLayerSelection>.Empty,
            1,
            new Viewport
            {
                Width = 32,
                Height = 32,
                Extent = new Envelope(0, 1, 0, 1)
            },
            4326,
            new Zoom(1, ZoomUnits.Matrix),
            ImageFormats.Png,
            true,
            "#000000",
            cancellationToken);
    }

    private sealed class FakeBackend : IImageRenderBackend
    {
        public bool SupportsEncoding { get; set; } = true;
        public int TargetsCreated { get; private set; }
        public int TargetsDisposed { get; private set; }
        public bool ReturnEmpty { get; init; }
        public bool ReturnNonSeekable { get; init; }
        public bool ReturnNullTarget { get; init; }
        public Action OnEncode { get; init; }
        public Stream LastOutput { get; private set; }

        public string Id => "fake";
        public ImageBackendCapabilities Capabilities => ImageBackendCapabilities.Unrestricted;

        public bool CanEncode(string format, bool transparent)
        {
            return SupportsEncoding;
        }

        public IRenderTarget CreateTarget(RenderTargetDescriptor descriptor)
        {
            TargetsCreated++;
            if (ReturnNullTarget) return null;
            return new FakeTarget(() => TargetsDisposed++, () =>
            {
                LastOutput = ReturnEmpty ? new MemoryStream() :
                    ReturnNonSeekable ? new NonSeekableStream(System.Text.Encoding.UTF8.GetBytes("encoded")) :
                    new MemoryStream(System.Text.Encoding.UTF8.GetBytes("encoded"));
                OnEncode?.Invoke();
                return LastOutput;
            });
        }
    }

    private sealed class AsyncResource(Action dispose) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class NonSeekableStream : Stream
    {
        private readonly MemoryStream _inner;
        private int _disposed;

        public NonSeekableStream(byte[] bytes) => _inner = new MemoryStream(bytes);

        public override bool CanRead => Volatile.Read(ref _disposed) == 0;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            _inner.ReadAsync(buffer, cancellationToken);

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing && Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _inner.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    private sealed class FakeTarget(Action disposed, Func<Stream> encode) : IRenderTarget
    {
        public void Draw(Geometry geometry, EvaluatedSymbolizer symbolizer,
            CancellationToken cancellationToken)
        {
        }

        public void DrawRaster(Envelope extent,
            Envelope geometry, ImageData image,
            EvaluatedRasterSymbolizer symbolizer,
            CancellationToken cancellationToken)
        {
        }

        public void DrawProjectedRaster(Envelope sourceExtent,
            ProjNet.CoordinateSystems.CoordinateSystem sourceCrs,
            ProjNet.CoordinateSystems.CoordinateSystem targetCrs, ImageData image,
            EvaluatedRasterSymbolizer symbolizer, CancellationToken cancellationToken)
        {
        }

        public Stream Encode(string format, bool bordered, CancellationToken cancellationToken)
        {
            return encode();
        }

        public void Dispose()
        {
            disposed();
        }
    }
}
