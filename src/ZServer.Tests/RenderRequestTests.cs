using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using NetTopologySuite.Geometries;
using Newtonsoft.Json.Linq;
using ProjNet.CoordinateSystems;
using SkiaSharp;
using Xunit;
using ZMap;
using ZMap.Infrastructure;
using ZMap.Ogc;
using ZMap.Rendering;
using ZMap.Model;
using ZMap.Renderer.SkiaSharp;
using ZMap.Runtime;
using ZMap.Source;
using ZMap.Style;
using ZMap.TileGrid;
using ZServer.Grains.WMS;
using ZServer.Rendering;
using ZServer.Runtime;
using ZServer.Store;

namespace ZServer.Tests;

/// <summary>
/// 验证请求级渲染上下文、取消贯穿、后端能力声明、输出所有权和并发隔离。
/// </summary>
public class RenderRequestTests
{
    private static readonly Envelope Bounds = new(-10, 10, -10, 10);

    /// <summary>Skia 后端声明受支持的格式和透明能力，历史别名可规范化，未知参数显式不可用。</summary>
    [Fact]
    public void SkiaBackendDeclaresFormatsAndTransparency()
    {
        var capabilities = new SkiaImageRenderBackend().Capabilities;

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

    /// <summary>声明的每个格式都能实际编码出非空图片。</summary>
    [Fact]
    public void SkiaCanEncodeEveryAdvertisedFormat()
    {
        var backend = new SkiaImageRenderBackend();
        var capabilities = backend.Capabilities;
        foreach (var format in capabilities.Formats)
        {
            try
            {
                using var graphics = backend.CreateTarget(new RenderTargetDescriptor(
                    4, 4, new ModelExtent(0, 0, 4, 4), 4326, format, false, "#ff0000", 1));
                using var stream = graphics.Encode(format, false, CancellationToken.None);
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
        var store = new StyleRuleStore();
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

    /// <summary>Skia 渲染目标编码入口在已取消令牌下不返回成功流。</summary>
    [Fact]
    public void SkiaEncodeHonorsCancellation()
    {
        using var graphics = new SkiaImageRenderBackend().CreateTarget(new RenderTargetDescriptor(
            8, 8, new ModelExtent(0, 0, 1, 1), 4326, "image/png", true, null, 1));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() =>
            graphics.Encode("image/png", false, cancellation.Token));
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
            var pending = RuntimeWmtsRenderService.WriteCacheAsync(path, stream, cancellation.Token);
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

    /// <summary>无样式栅格输出与旧渲染记录的透明及背景像素一致。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StylelessRasterMatchesRecordedPixels(bool transparent)
    {
        var viewport = new Viewport
        {
            Extent = Bounds, Width = 32, Height = 32, Transparent = transparent, BackgroundColor = "0x112233"
        };
        var zoom = new Zoom(1, ZoomUnits.Scale);
        var binding = new LayerDataBinding { SourceId = "raster" };
        var sheet = new StyleSheet([], "raster-default");
        var definition = new LayerDefinition
        {
            Id = "raster", Name = "raster", ResourceGroupId = "default",
            DataBinding = binding, AvailableStyles = ["raster-default"],
            DefaultStyleSheetId = "raster-default", Enabled = true
        };
        var sourceDefinition = new FileSourceDefinition { Id = "raster", Name = "raster", Uri = "synthetic" };
        var info = new SourceInfo { Srid = 4326, Extent = new ModelExtent(-10, -10, 10, 10), Format = "synthetic" };
        var provider = new PixelRasterProvider(info);
        var layer = new RuntimeLayer(definition, null, binding, [sheet], sheet, sourceDefinition,
            SourceOpenContext.ForFiles(), info, provider);
        var request = new RenderRequest([new RuntimeLayerSelection(layer, sheet, null, 0)], 1, viewport,
            4326, zoom, "image/png", transparent, "0x112233", 1, ImmutableDictionary<string, object>.Empty,
            CancellationToken.None);
        var renderer = new RenderService(new SkiaImageRenderBackend());
        await using var runtimeOutput = await renderer.RenderAsync(request);
        using var runtime = SKBitmap.Decode(runtimeOutput);
        Assert.NotNull(runtime);
        Assert.Equal(32, runtime.Width);
        Assert.Equal(32, runtime.Height);
        var expected = transparent ? new SKColor(0, 0, 0, 0) : new SKColor(17, 34, 51, 255);
        for (var y = 0; y < runtime.Height; y++)
            for (var x = 0; x < runtime.Width; x++)
                Assert.Equal(expected, runtime.GetPixel(x, y));
        Assert.Equal(1, provider.ReadCount);
    }

    private sealed class PixelRasterProvider(SourceInfo info) : ISourceProvider
    {
        public int ReadCount { get; private set; }
        public string ProviderId => "pixel-raster";
        public SourceDataKind DataKind => SourceDataKind.Raster;
        public Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
            CancellationToken cancellationToken) => Task.FromResult(info);
        public Task<ISourceReader> OpenAsync(SourceDefinition definition, SourceInfo sourceInfo,
            SourceOpenContext context, CancellationToken cancellationToken) =>
            Task.FromResult<ISourceReader>(new PixelRasterReader(this, sourceInfo));
        private sealed class PixelRasterReader(PixelRasterProvider owner, SourceInfo info) : IRasterReader
        {
            public SourceInfo Info => info;
            public Task<ImageData> ReadAsync(RasterReadRequest request, CancellationToken cancellationToken)
            {
                owner.ReadCount++;
                return Task.FromResult(CreateImage(255, 0, 0));
            }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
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
