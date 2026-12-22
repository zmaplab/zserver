using System;
using System.Runtime.InteropServices;
using NetTopologySuite.Geometries;
using SkiaSharp;
using ZMap.Renderer.SkiaSharp.Utilities;
using ZMap.Source;
using ZMap.Style;

namespace ZMap.Renderer.SkiaSharp;

public class RasterRender(RasterSymbolizer style) : SkiaRenderer, IRasterRender<SKCanvas>
{
    protected override SKPaint CreatePaint(ExpressionContext context)
    {
        var expressionContext = context ?? new ExpressionContext();
        if ((style.HueRotate?.Evaluate(expressionContext) ?? 0) != 0 ||
            (style.BrightnessMin?.Evaluate(expressionContext) ?? 0) != 0 ||
            (style.BrightnessMax?.Evaluate(expressionContext) ?? 1) != 1 ||
            (style.Saturation?.Evaluate(expressionContext) ?? 0) != 0 ||
            (style.Contrast?.Evaluate(expressionContext) ?? 0) != 0)
            throw new UnsupportedRenderingEffectException("Raster color adjustments are not supported.");
        var opacity = style.Opacity?.Evaluate(expressionContext, 1) ?? 1;
        if (!float.IsFinite(opacity) || opacity < 0 || opacity > 1)
            throw new UnsupportedRenderingEffectException(
                $"Raster opacity must be between 0 and 1, but was '{opacity}'.");
        return new SKPaint { Color = SKColors.White.WithAlpha((byte)Math.Round(opacity * 255)) };
    }

    internal SKPaint CreateProjectedPaint(ExpressionContext context) => CreatePaint(context);

    public void Render(SKCanvas graphics, Envelope geometry, Envelope extent, int width, int height, ImageData image)
    {
        Render(graphics, geometry, extent, width, height, image, new ExpressionContext());
    }

    /// <inheritdoc />
    public void Render(SKCanvas graphics, Envelope geometry, Envelope extent, int width, int height, ImageData image,
        ExpressionContext context)
    {
        // var origin = YBaseToggle
        //     ? [Extent.MinX, Extent.MinY]
        //     : new[] { Extent.MinX, Extent.MaxY };
        //
        var points = CoordinateTransformUtility.WordToExtent(extent, width, height,
        [
            new Coordinate(geometry.MinX, geometry.MinY),
            new Coordinate(geometry.MinX, geometry.MaxY),
            new Coordinate(geometry.MaxX, geometry.MinY),
            new Coordinate(geometry.MaxX, geometry.MaxY),
        ]);
        var min = points[1];
        var max = points[2];
        min = new SKPoint((float)Math.Round(min.X), (float)Math.Round(min.Y));
        max = new SKPoint((float)Math.Round(max.X), (float)Math.Round(max.Y));

        var destRect = SKRect.Create((int)min.X, (int)min.Y, (int)(max.X - min.X), (int)(max.Y - min.Y));
        using var paint = CreatePaint(context);

        switch (image.Type)
        {
            case ImageDataType.Image:
            {
                using var skiaImage = SKImage.FromEncodedData((byte[])image.Data);
                graphics.DrawImage(skiaImage, SKRect.Create(0, 0, skiaImage.Width, skiaImage.Height), destRect, paint);
                break;
            }
            case ImageDataType.Pixels:
            {
                //保存当前画布状态
                // graphics.Save();

                var handle = GCHandle.Alloc(image.Data, GCHandleType.Pinned);

                try
                {
                    using var skiaImage =
                        SKImage.FromPixels(
                            new SKImageInfo(image.Width, image.Height, SKColorType.Rgba8888, SKAlphaType.Premul),
                            handle.AddrOfPinnedObject());
                    graphics.DrawImage(skiaImage, SKRect.Create(0, 0, image.Width, image.Height), destRect, paint);
                }
                finally
                {
                    handle.Free();
                }

                break;
            }
            default:
            {
                throw new NotSupportedException($"不支持的影像数据类型：{image.Type}");
            }
        }

        //var skiaImage = SKBitmap.Decode(image);
        // if (skiaImage.Width != width || skiaImage.Height != height)
        // {
        //     using var bitmap = new SKBitmap(width, height);
        //     using var canvas = new SKCanvas(bitmap);
        //     canvas.Scale((float)width / skiaImage.Width, (float)height / skiaImage.Height);
        //     canvas.DrawBitmap(skiaImage, 0, 0);
        //     canvas.Flush();
        //     skiaImage = bitmap;
        // }

        // SKBitmap newBitmap = new SKBitmap(skiaImage.Width, skiaImage.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        // // 遍历每个像素
        // for (int y = 0; y < skiaImage.Height; y++)
        // {
        //     for (int x = 0; x < skiaImage.Width; x++)
        //     {
        //         var color = skiaImage.GetPixel(x, y);
        //
        //         // 判断是否为白色像素（这里简单以RGB值都为255判断，可根据实际需求调整）
        //         if (color.Red == 255 && color.Green == 255 && color.Blue == 255)
        //         {
        //             // 设置为透明
        //             newBitmap.SetPixel(x, y, new SKColor(0, 0, 0, 0));
        //         }
        //         else
        //         {
        //             newBitmap.SetPixel(x, y, color);
        //         }
        //     }
        // }

        // using var skiaImage2 = SKImage.FromBitmap(skiaImage);
        // graphics.RotateDegrees(180);
        // graphics.DrawImage(skiaImage, SKRect.Create(0, 0, width, height), destRect, paint);
        //  graphics.RotateDegrees(-180);
    }

    public override string ToString()
    {
        return $"{style}";
    }
}
