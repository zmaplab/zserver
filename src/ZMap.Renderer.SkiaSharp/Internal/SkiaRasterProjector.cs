using System;
using System.Runtime.InteropServices;
using System.Threading;
using NetTopologySuite.Geometries;
using ProjNet.CoordinateSystems;
using SkiaSharp;
using ZMap.Infrastructure;
using ZMap.Rendering;
using ZMap.Source;

namespace ZMap.Renderer.SkiaSharp.Internal;

/// <summary>
/// 将源范围栅格按输出像素中心反向投影到目标视口。与画布生命周期和样式求值解耦，
/// 便于按像素映射单独测试与后续性能优化。
/// </summary>
internal static class SkiaRasterProjector
{
    /// <summary>按输出像素中心反向投影并绘制源栅格。</summary>
    public static void Project(SKCanvas canvas, int width, int height, Envelope viewport,
        Envelope sourceExtent, CoordinateSystem sourceCrs, CoordinateSystem targetCrs, ImageData image,
        EvaluatedRasterSymbolizer symbolizer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(viewport);
        ArgumentNullException.ThrowIfNull(sourceExtent);
        ArgumentNullException.ThrowIfNull(sourceCrs);
        ArgumentNullException.ThrowIfNull(targetCrs);
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(symbolizer);
        cancellationToken.ThrowIfCancellationRequested();
        if (viewport.IsNull || !double.IsFinite(viewport.MinX) || !double.IsFinite(viewport.MaxX) ||
            !double.IsFinite(viewport.MinY) || !double.IsFinite(viewport.MaxY) ||
            width <= 0 || height <= 0 || viewport.Width <= 0 || viewport.Height <= 0)
        {
            throw new ArgumentException("Viewport extent must be finite and nonempty.", nameof(viewport));
        }

        if (sourceExtent.IsNull || !double.IsFinite(sourceExtent.MinX) || !double.IsFinite(sourceExtent.MaxX) ||
            !double.IsFinite(sourceExtent.MinY) || !double.IsFinite(sourceExtent.MaxY) ||
            sourceExtent.Width <= 0 || sourceExtent.Height <= 0)
        {
            throw new ArgumentException("Source raster extent must be nonempty.", nameof(sourceExtent));
        }

        using var paint = SkiaPaintBuilder.CreateRasterPaint(symbolizer.Opacity,
            symbolizer.HueRotate, symbolizer.BrightnessMin, symbolizer.BrightnessMax,
            symbolizer.Saturation, symbolizer.Contrast);

        var inverse = CoordinateReferenceSystem.CreateTransformation(targetCrs, sourceCrs)
                      ?? throw new NotSupportedException("Raster coordinate transformation is unavailable.");
        var projected = sourceExtent.Transform(sourceCrs, targetCrs);
        if (!double.IsFinite(projected.MinX) || !double.IsFinite(projected.MaxX) ||
            !double.IsFinite(projected.MinY) || !double.IsFinite(projected.MaxY))
        {
            throw new ArgumentException("Projected raster extent is not finite.", nameof(sourceExtent));
        }

        var intersection = projected.Intersection(viewport);
        if (intersection.IsNull || intersection.Width <= 0 || intersection.Height <= 0)
        {
            return;
        }

        var minX = Math.Clamp((int)Math.Floor((intersection.MinX - viewport.MinX) / viewport.Width * width), 0,
            width);
        var maxX = Math.Clamp((int)Math.Ceiling((intersection.MaxX - viewport.MinX) / viewport.Width * width), 0,
            width);
        var minY = Math.Clamp((int)Math.Floor((viewport.MaxY - intersection.MaxY) / viewport.Height * height), 0,
            height);
        var maxY = Math.Clamp((int)Math.Ceiling((viewport.MaxY - intersection.MinY) / viewport.Height * height), 0,
            height);
        if (minX >= maxX || minY >= maxY)
        {
            return;
        }

        using var source = DecodeRaster(image);
        using var projectedPixels = new SKBitmap(maxX - minX, maxY - minY, SKColorType.Rgba8888,
            SKAlphaType.Premul);
        projectedPixels.Erase(SKColors.Transparent);
        for (var y = minY; y < maxY; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var targetY = viewport.MaxY - (y + 0.5) * viewport.Height / height;
            for (var x = minX; x < maxX; x++)
            {
                var targetX = viewport.MinX + (x + 0.5) * viewport.Width / width;
                var (sourceX, sourceY) = inverse.MathTransform.Transform(targetX, targetY);
                if (!double.IsFinite(sourceX) || !double.IsFinite(sourceY) ||
                    sourceX < sourceExtent.MinX || sourceX >= sourceExtent.MaxX ||
                    sourceY <= sourceExtent.MinY || sourceY > sourceExtent.MaxY)
                {
                    continue;
                }

                var sx = (int)((sourceX - sourceExtent.MinX) / sourceExtent.Width * source.Width);
                var sy = (int)((sourceExtent.MaxY - sourceY) / sourceExtent.Height * source.Height);
                if (sx >= 0 && sx < source.Width && sy >= 0 && sy < source.Height)
                {
                    projectedPixels.SetPixel(x - minX, y - minY, source.GetPixel(sx, sy));
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        canvas.DrawBitmap(projectedPixels, minX, minY, paint);
    }

    // 像素缓冲使用既有渲染器的 RGBA8888、预乘 alpha 约定；编码图片由 Skia 解码。
    private static SKBitmap DecodeRaster(ImageData image)
    {
        if (image.Type == ImageDataType.Image && image.Data is byte[] encoded)
        {
            return SKBitmap.Decode(encoded) ??
                   throw new ArgumentException("Raster image could not be decoded.");
        }

        if (image.Type != ImageDataType.Pixels || image.Width <= 0 || image.Height <= 0)
        {
            throw new ArgumentException("Raster pixels and dimensions are invalid.");
        }

        var length = checked(image.Width * image.Height);
        if (image.Data is not byte[] && image.Data is not int[])
        {
            throw new ArgumentException("Raster pixel buffer type is unsupported.");
        }

        if (image.Data is byte[] bytes && bytes.Length != checked(length * 4) ||
            image.Data is int[] integers && integers.Length != length)
        {
            throw new ArgumentException("Raster pixel buffer length does not match its dimensions.");
        }

        var bitmap = new SKBitmap(image.Width, image.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        try
        {
            if (image.Data is byte[] data)
            {
                Marshal.Copy(data, 0, bitmap.GetPixels(), data.Length);
            }
            else if (image.Data is int[] pixels)
            {
                Marshal.Copy(pixels, 0, bitmap.GetPixels(), pixels.Length);
            }

            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }
}
