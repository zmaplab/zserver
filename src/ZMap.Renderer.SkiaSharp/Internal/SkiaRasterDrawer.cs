using System;
using System.Runtime.InteropServices;
using NetTopologySuite.Geometries;
using SkiaSharp;
using ZMap.Renderer.SkiaSharp.Utilities;
using ZMap.Source;

namespace ZMap.Renderer.SkiaSharp.Internal;

/// <summary>
/// 栅格图片在输出视口中的绘制。旧样式渲染器与已求值渲染路径共用同一实现。
/// </summary>
internal static class SkiaRasterDrawer
{
    /// <summary>将已解码图片或像素缓冲按输出几何范围绘制到画布。</summary>
    public static void DrawImage(SKCanvas canvas, Envelope geometry, Envelope extent, int width, int height,
        ImageData image, SKPaint paint)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(geometry);
        ArgumentNullException.ThrowIfNull(extent);
        ArgumentNullException.ThrowIfNull(paint);
        if (image == null)
        {
            return;
        }

        var points = CoordinateTransformUtility.WordToExtent(extent, width, height,
        [
            new Coordinate(geometry.MinX, geometry.MinY),
            new Coordinate(geometry.MinX, geometry.MaxY),
            new Coordinate(geometry.MaxX, geometry.MinY),
            new Coordinate(geometry.MaxX, geometry.MaxY)
        ]);
        var min = points[1];
        var max = points[2];
        min = new SKPoint((float)Math.Round(min.X), (float)Math.Round(min.Y));
        max = new SKPoint((float)Math.Round(max.X), (float)Math.Round(max.Y));
        var destRect = SKRect.Create((int)min.X, (int)min.Y, (int)(max.X - min.X), (int)(max.Y - min.Y));

        switch (image.Type)
        {
            case ImageDataType.Image:
            {
                using var skiaImage = SKImage.FromEncodedData((byte[])image.Data);
                canvas.DrawImage(skiaImage, SKRect.Create(0, 0, skiaImage.Width, skiaImage.Height), destRect,
                    paint);
                break;
            }
            case ImageDataType.Pixels:
            {
                var handle = GCHandle.Alloc(image.Data, GCHandleType.Pinned);
                try
                {
                    using var skiaImage = SKImage.FromPixels(
                        new SKImageInfo(image.Width, image.Height, SKColorType.Rgba8888, SKAlphaType.Premul),
                        handle.AddrOfPinnedObject());
                    canvas.DrawImage(skiaImage, SKRect.Create(0, 0, image.Width, image.Height), destRect, paint);
                }
                finally
                {
                    handle.Free();
                }

                break;
            }
            default:
                throw new NotSupportedException($"不支持的影像数据类型：{image.Type}");
        }
    }
}
