using System;
using System.Collections.Immutable;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using ZMap;
using ZMap.Rendering;
using ZMap.Renderer.SkiaSharp;
using ZServer.Rendering;

namespace ZServer.Tests;

/// <summary>验证 V2 RenderService 的请求校验、后端能力和资源释放。</summary>
public class RenderServiceTests
{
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

    /// <summary>Skia 适配器可在新 RenderService 下编码空画布。</summary>
    [Fact]
    public async Task SkiaBackendEncodesEmptyCanvas()
    {
        var service = new RenderService(new SkiaImageRenderBackend(new GraphicsServiceProvider()));
        await using var stream = await service.RenderAsync(CreateRequest(CancellationToken.None));

        Assert.True(stream.Length > 0);
    }

    private static RenderRequest CreateRequest(CancellationToken cancellationToken)
    {
        return new RenderRequest(
            ImmutableArray<ZServer.Runtime.RuntimeLayerSelection>.Empty,
            1,
            new Viewport
            {
                Width = 32,
                Height = 32,
                Extent = new NetTopologySuite.Geometries.Envelope(0, 1, 0, 1)
            },
            4326,
            new Zoom(1, ZoomUnits.Matrix),
            ImageFormats.Png,
            true,
            "#000000",
            1,
            ImmutableDictionary<string, object>.Empty,
            cancellationToken);
    }

    private sealed class FakeBackend : IImageRenderBackend
    {
        public bool SupportsEncoding { get; set; } = true;
        public int TargetsCreated { get; private set; }
        public int TargetsDisposed { get; private set; }

        public string Id => "fake";
        public ImageBackendCapabilities Capabilities => ImageBackendCapabilities.Unrestricted;

        public bool CanEncode(string format, bool transparent)
        {
            return SupportsEncoding;
        }

        public IRenderTarget CreateTarget(RenderTargetDescriptor descriptor)
        {
            TargetsCreated++;
            return new FakeTarget(() => TargetsDisposed++);
        }
    }

    private sealed class FakeTarget(System.Action disposed) : IRenderTarget
    {
        public void Draw(NetTopologySuite.Geometries.Geometry geometry, ZMap.Style.Symbolizer symbolizer,
            ZMap.Style.ExpressionContext context, CancellationToken cancellationToken)
        {
        }

        public void DrawRaster(NetTopologySuite.Geometries.Envelope extent,
            NetTopologySuite.Geometries.Envelope geometry, ZMap.Source.ImageData image,
            ZMap.Style.RasterSymbolizer symbolizer, ZMap.Style.ExpressionContext context,
            CancellationToken cancellationToken)
        {
        }

        public Stream Encode(string format, bool bordered, CancellationToken cancellationToken)
        {
            return new MemoryStream(System.Text.Encoding.UTF8.GetBytes("encoded"));
        }

        public void Dispose()
        {
            disposed();
        }
    }
}
