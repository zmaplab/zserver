using System;
using System.IO;
using System.Threading;
using NetTopologySuite.Geometries;
using SkiaSharp;
using Xunit;
using ZMap;
using ZMap.Model;
using ZMap.Rendering;
using ZMap.Renderer.SkiaSharp;
using ZMap.Renderer.SkiaSharp.Internal;
using ZMap.Source;
using ZMap.Style;

namespace ZServer.Tests;

/// <summary>
/// 验证 V2 已求值参数直接进入 Skia 绘制路径（不回炉旧样式），以及共享效果校验与资源策略。
/// </summary>
public class SkiaEvaluatedRendererTests
{
    private static readonly Envelope Extent = new(0, 10, 0, 10);

    /// <summary>已求值线参数直接绘制并保留颜色。</summary>
    [Fact]
    public void EvaluatedLineDrawsWithoutLegacySymbolizer()
    {
        var geometry = new GeometryFactory().CreateLineString(new[]
        {
            new Coordinate(2, 5),
            new Coordinate(8, 5)
        });
        using var target = CreateTarget();
        var evaluatedTarget = Assert.IsAssignableFrom<IEvaluatedRenderTarget>(target);
        evaluatedTarget.Draw(geometry, new EvaluatedLineSymbolizer(
            "#ff0000", 1f, 2, Array.Empty<float>(), 0, null, null, null, default,
            0, 0, 0, 0, null), CancellationToken.None);
        using var bitmap = Encode(target);

        var pixel = bitmap.GetPixel(16, 16);
        Assert.Equal(255, pixel.Red);
        Assert.Equal(0, pixel.Green);
        Assert.Equal(0, pixel.Blue);
    }

    /// <summary>已求值文字使用默认零 RadiusOpacity 可画；非零未开放效果仍明确拒绝。</summary>
    [Fact]
    public void EvaluatedTextDrawsDefaultAndRejectsUnsupportedEffects()
    {
        var point = new GeometryFactory().CreatePoint(new Coordinate(5, 5));
        using var target = CreateTarget();
        var evaluatedTarget = Assert.IsAssignableFrom<IEvaluatedRenderTarget>(target);
        var text = new EvaluatedTextSymbolizer(
            "Label", "#000000", null, 1, null, 1, 0, null, 0, new[] { "sans-serif" },
            24, null, null, null, 0, TextTransform.None, null, 2);

        evaluatedTarget.Draw(point, text, CancellationToken.None);
        using var bitmap = Encode(target);
        Assert.Contains(bitmap.Pixels, color => color.Alpha > 0);

        var radius = text with { Radius = 3 };
        Assert.Throws<UnsupportedRenderingEffectException>(() =>
            evaluatedTarget.Draw(point, radius, CancellationToken.None));
    }

    /// <summary>已求值资源填充走统一资源加载与根目录策略，并输出纹理颜色。</summary>
    [Fact]
    public void EvaluatedResourceFillHonorsPolicyAndDrawsImage()
    {
        var root = Path.Combine(AppContext.BaseDirectory, $"skia-resource-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "fill.png");
        try
        {
            using (var image = new SKBitmap(2, 2))
            using (var canvas = new SKCanvas(image))
            using (var stream = File.Create(path))
            {
                canvas.Clear(SKColors.Red);
                using var data = image.Encode(SKEncodedImageFormat.Png, 100);
                data.SaveTo(stream);
            }

            Assert.True(File.Exists(path));
            using (var probe = SKBitmap.Decode(path))
            {
                Assert.NotNull(probe);
            }
            var geometry = new GeometryFactory().ToGeometry(Extent);
            using var target = CreateTarget(new SourceFilePolicy([root]));
            var evaluatedTarget = Assert.IsAssignableFrom<IEvaluatedRenderTarget>(target);
            evaluatedTarget.Draw(geometry, new EvaluatedFillSymbolizer(
                "#ffffff", 1f, true, null, null, null, new Uri(path).AbsoluteUri, true),
                CancellationToken.None);
            using var bitmap = Encode(target);
            Assert.Equal(SKColors.Red, bitmap.GetPixel(16, 16));

            using var outsideTarget = CreateTarget(new SourceFilePolicy([Path.Combine(root, "other")]));
            var denied = Assert.IsAssignableFrom<IEvaluatedRenderTarget>(outsideTarget);
            Assert.Throws<ArgumentException>(() =>
                denied.Draw(geometry, new EvaluatedFillSymbolizer(
                    "#ffffff", 1f, true, null, null, null, new Uri(path).AbsoluteUri, true),
                    CancellationToken.None));
        }
        finally
        {
            File.Delete(path);
            Directory.Delete(root, true);
        }
    }

    /// <summary>栅格与标记录色调整/旋转属于未开放效果，在已求值直绘路径保持一致拒绝。</summary>
    [Fact]
    public void EvaluatedRasterAndMarkerRejectUnsupportedEffects()
    {
        using var target = CreateTarget();
        var evaluatedTarget = Assert.IsAssignableFrom<IEvaluatedRenderTarget>(target);
        var point = new GeometryFactory().CreatePoint(new Coordinate(5, 5));
        Assert.Throws<UnsupportedRenderingEffectException>(() =>
            evaluatedTarget.Draw(point, new EvaluatedMarkerSymbolizer(8, null, 1, 15), CancellationToken.None));
        Assert.Throws<UnsupportedRenderingEffectException>(() =>
            evaluatedTarget.DrawRaster(Extent, new Envelope(0, 10, 0, 10),
                new ImageData(new byte[] { 255, 0, 0, 255 }, ImageDataType.Pixels, 1, 1),
                new EvaluatedRasterSymbolizer(1, 45, 0, 1, 0, 0), CancellationToken.None));
    }

    /// <summary>已求值标记和栅格直绘路径输出预期颜色与透明度。</summary>
    [Fact]
    public void EvaluatedMarkerAndRasterDrawExpectedPixels()
    {
        var point = new GeometryFactory().CreatePoint(new Coordinate(5, 5));
        using var target = CreateTarget();
        var evaluatedTarget = Assert.IsAssignableFrom<IEvaluatedRenderTarget>(target);
        evaluatedTarget.Draw(point, new EvaluatedMarkerSymbolizer(16, null, 0.5f, 0),
            CancellationToken.None);
        using (var bitmap = Encode(target))
        {
            var pixel = bitmap.GetPixel(16, 16);
            Assert.Equal(255, pixel.Red);
            Assert.InRange(pixel.Alpha, 127, 128);
        }

        using var rasterTarget = CreateTarget();
        var raster = Assert.IsAssignableFrom<IEvaluatedRenderTarget>(rasterTarget);
        raster.DrawRaster(Extent, Extent,
            new ImageData(new byte[] { 255, 0, 0, 255 }, ImageDataType.Pixels, 1, 1),
            new EvaluatedRasterSymbolizer(1, 0, 0, 1, 0, 0), CancellationToken.None);
        using var rasterBitmap = Encode(rasterTarget);
        Assert.Equal(SKColors.Red, rasterBitmap.GetPixel(16, 16));
    }

    /// <summary>
    /// 渲染目标之间复用位图/画布：归还的缓冲必须以当前背景重新清空，且重复释放不会重复归还。
    /// </summary>
    [Fact]
    public void ReusedRenderBufferClearsPreviousPixelsAndSupportsIdempotentDispose()
    {
        var geometry = new GeometryFactory().ToGeometry(Extent);
        var red = new EvaluatedFillSymbolizer("#ff0000", 1f, true, null, null, null, null, false);
        using (var target = CreateTarget())
        {
            var evaluated = Assert.IsAssignableFrom<IEvaluatedRenderTarget>(target);
            evaluated.Draw(geometry, red, CancellationToken.None);
            using var bitmap = Encode(target);
            Assert.Equal(new SKColor(255, 0, 0, 255), bitmap.GetPixel(16, 16));
        }

        using (var target = CreateTarget())
        {
            using var bitmap = Encode(target);
            Assert.All(bitmap.Pixels, pixel => Assert.Equal(0, pixel.Alpha));
        }

        var first = new SkiaGraphicsService(16, 16, SKColors.Red);
        first.Dispose();
        first.Dispose();
        using var second = new SkiaGraphicsService(16, 16, SKColors.White);
        using var stream = second.GetImage("image/png");
        using var cleared = SKBitmap.Decode(stream);
        Assert.Equal(SKColors.White, cleared.GetPixel(8, 8));
    }

    /// <summary>
    /// 同一目标连续绘制不同填充、虚线后再画实线时，复用的画笔、路径和投影点缓冲不能残留旧状态。
    /// </summary>
    [Fact]
    public void ReusedDrawingScratchDoesNotLeakPathOrPaintState()
    {
        var factory = new GeometryFactory();
        var left = factory.ToGeometry(new Envelope(0, 5, 0, 10));
        var right = factory.ToGeometry(new Envelope(5, 10, 0, 10));
        var line = factory.CreateLineString(new[] { new Coordinate(0, 5), new Coordinate(10, 5) });
        using var target = CreateTarget();
        var evaluated = Assert.IsAssignableFrom<IEvaluatedRenderTarget>(target);
        evaluated.Draw(left, new EvaluatedFillSymbolizer("#ff0000", 1f, true, null, null, null, null, false),
            CancellationToken.None);
        evaluated.Draw(right, new EvaluatedFillSymbolizer("#00ff00", 1f, true, null, null, null, null, false),
            CancellationToken.None);

        var dashed = new EvaluatedLineSymbolizer("#0000ff", 1f, 4, new[] { 2f, 2f }, 0, null, null, null,
            default, 0, 0, 0, 0, null);
        evaluated.Draw(line, dashed, CancellationToken.None);
        evaluated.Draw(line, dashed with { Color = "#ff00ff", Width = 2, DashArray = Array.Empty<float>() },
            CancellationToken.None);
        using var bitmap = Encode(target);

        Assert.Equal(new SKColor(255, 0, 0, 255), bitmap.GetPixel(8, 8));
        Assert.Equal(new SKColor(0, 255, 0, 255), bitmap.GetPixel(24, 8));
        // y=5 映射到画布 y=16；后绘制的实线必须覆盖虚线，不能残留 PathEffect。
        foreach (var x in new[] { 4, 10, 16, 22, 28 })
        {
            Assert.Equal(new SKColor(255, 0, 255, 255), bitmap.GetPixel(x, 16));
        }
    }

    /// <summary>缓冲池按尺寸复用同一目标并恢复画布矩阵、清空旧像素。</summary>
    [Fact]
    public void RenderBufferPoolReusesSameSizeBufferAndResetsCanvas()
    {
        var pool = new SkiaRenderBufferPool();
        var buffer = pool.Rent(8, 8);
        Assert.Equal(1, buffer.Canvas.SaveCount);
        buffer.Canvas.Clear(SKColors.Red);
        buffer.Canvas.Translate(3, 2);
        pool.Return(buffer);

        var reused = pool.Rent(8, 8);
        Assert.Same(buffer, reused);
        Assert.Equal(SKMatrix.Identity, reused.Canvas.TotalMatrix);
        reused.Canvas.Clear(SKColors.Transparent);
        Assert.Equal(0, reused.Bitmap.GetPixel(0, 0).Alpha);
        pool.Return(reused);

        var differentSize = pool.Rent(8, 4);
        Assert.NotSame(buffer, differentSize);
        pool.Return(differentSize);
    }

    private static IRenderTarget CreateTarget(SourceFilePolicy policy = null)
    {
        return new SkiaImageRenderBackend().CreateTarget(new RenderTargetDescriptor(
            32, 32, new ModelExtent(0, 0, 10, 10), true, null)
        {
            ResourcePolicy = policy
        });
    }

    private static SKBitmap Encode(IRenderTarget target)
    {
        using var stream = target.Encode("image/png", false, CancellationToken.None);
        return SKBitmap.Decode(stream);
    }
}
