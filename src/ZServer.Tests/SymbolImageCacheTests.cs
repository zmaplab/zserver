using System;
using System.IO;
using System.Threading.Tasks;
using NetTopologySuite.Geometries;
using SkiaSharp;
using Xunit;
using ZMap;
using ZMap.Infrastructure;
using ZMap.Renderer.SkiaSharp;
using ZMap.Style;

namespace ZServer.Tests;

/// <summary>验证符号图片的错误报告、重试及位图租约生命周期。</summary>
public class SymbolImageCacheTests
{
    /// <summary>图片不存在或无法解码时报告错误，文件修复后重新加载。</summary>
    [Fact]
    public void MissingAndInvalidImagesCanBeRetried()
    {
        var path = Path.Combine(Path.GetTempPath(), $"zserver-symbol-{Guid.NewGuid():N}.png");
        try
        {
            var uri = new CSharpExpressionV2<string>(_ => new Uri(path).AbsoluteUri);
            var size = new CSharpExpressionV2<int?>(_ => 16);
            var renderer = new SymbolRenderer(new MarkerSymbolizer { Uri = uri, Size = size });

            Assert.Throws<InvalidOperationException>(() => Draw(renderer));
            File.WriteAllText(path, "invalid image");
            Assert.Throws<InvalidOperationException>(() => Draw(renderer));
            using (var image = new SKBitmap(2, 2))
            using (var canvas = new SKCanvas(image))
            using (var stream = File.Create(path))
            {
                canvas.Clear(SKColors.Red);
                using var data = image.Encode(SKEncodedImageFormat.Png, 100);
                data.SaveTo(stream);
            }

            Assert.Equal(SKColors.Red, Draw(renderer));
            File.WriteAllText(path, "changed after caching");
            Assert.Equal(SKColors.Red, Draw(renderer));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>并发淘汰时，活动位图租约仍可绘制并在释放后销毁。</summary>
    [Fact]
    public async Task EvictionKeepsActiveBitmapUsable()
    {
        using var cache = new ResourceCache<string, SKBitmap>(1, TimeSpan.FromMinutes(1));
        using var lease = cache.Acquire("first", _ => new SKBitmap(2, 2));
        var bitmap = lease.Resource;
        await Task.Run(() =>
        {
            using var other = cache.Acquire("second", _ => new SKBitmap(2, 2));
        });
        using (var target = new SKBitmap(4, 4))
        using (var canvas = new SKCanvas(target))
        {
            canvas.DrawBitmap(bitmap, 0, 0);
        }
        Assert.NotEqual(IntPtr.Zero, bitmap.Handle);
        lease.Dispose();
        Assert.Equal(IntPtr.Zero, bitmap.Handle);
    }

    private static SKColor Draw(SymbolRenderer renderer)
    {
        using var bitmap = new SKBitmap(32, 32);
        using var canvas = new SKCanvas(bitmap);
        renderer.Render(canvas, new Point(0, 0), new Envelope(-1, 1, -1, 1), 32, 32,
            new Feature(new Point(0, 0), null));
        return bitmap.GetPixel(16, 16);
    }
}
