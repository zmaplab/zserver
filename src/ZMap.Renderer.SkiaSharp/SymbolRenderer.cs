using System;
using System.IO;
using Microsoft.Extensions.Logging;
using NetTopologySuite.Geometries;
using SkiaSharp;
using ZMap.Extensions;
using ZMap.Infrastructure;
using ZMap.Renderer.SkiaSharp.Utilities;
using ZMap.Style;

namespace ZMap.Renderer.SkiaSharp;

public class SymbolRenderer(MarkerSymbolizer style) : SkiaRenderer, ISymbolRenderer<SKCanvas>
{
    private static readonly SKBitmap DefaultImage;
    private static readonly ResourceCache<string, SKBitmap> Images = new(128, TimeSpan.FromMinutes(30));

    static SymbolRenderer()
    {
        // 创建32×23大小的SKBitmap，使用32位RGBA格式
        DefaultImage = new SKBitmap(32, 32, SKColorType.Rgba8888, SKAlphaType.Premul);

        // 填充白色（ARGB均为最大值）
        using var canvas = new SKCanvas(DefaultImage);
        // 设置白色画笔
        using SKPaint paint = new SKPaint();
        paint.Color = SKColors.White;
        // 绘制填充整个位图的矩形
        canvas.DrawRect(0, 0, DefaultImage.Width, DefaultImage.Height, paint);
    }

    public override void Render(SKCanvas graphics, Geometry geometry, Envelope extent, int width, int height,
        ExpressionContext context)
    {
        //   *---    top     ---*
        //   |                  |
        //   left   center    right 
        //   |                  |
        //   *---   bottom   ---*

        var interiorPoint = geometry.InteriorPoint;
        var centroid = new Coordinate(interiorPoint.X, interiorPoint.Y);

        // comment by lewis at 20240522
        // 不能过滤， 有一些越界的矢量也必须绘制
        // if (!extent.Contains(centroid))
        // {
        //     return;
        // }

        var half = (style.Size?.Evaluate(context, 14) ?? 14) / 2;

        var centroidPoint = CoordinateTransformUtility.WordToExtent(extent,
            width, height, centroid);

        var left = centroidPoint.X - half;
        var top = centroidPoint.Y - half;
        var right = centroidPoint.X + half;
        var bottom = centroidPoint.Y + half;

        // comment: 通过前端 gutter/buffer 计算来处理边界问题

        // if (left < 0)
        // {
        //     right += Math.Abs(left);
        //     left = 0;
        // }
        //
        // if (top < 0)
        // {
        //     bottom += Math.Abs(top);
        //     top = 0;
        // }
        //
        // if (right > width)
        // {
        //     left -= right - width;
        //     right = width;
        // }
        //
        // if (bottom > height)
        // {
        //     top -= bottom - height;
        //     bottom = height;
        // }

        var rect = new SKRect(left, top, right, bottom);

        var uri = style.Uri?.Evaluate(context);
        using var lease = AcquireImage(uri);
        using var paint = new SKPaint();
        graphics.DrawBitmap(lease?.Resource ?? DefaultImage, rect, paint);
    }

    private ResourceCache<string, SKBitmap>.ResourceLease<SKBitmap> AcquireImage(string uri)
    {
        if (string.IsNullOrEmpty(uri) || !Uri.TryCreate(uri, UriKind.Absolute, out var u))
        {
            if (string.IsNullOrEmpty(uri))
                return null;
            throw new InvalidOperationException($"Invalid image URI '{uri}'.");
        }

        if (u.Scheme != Uri.UriSchemeFile)
        {
            throw new NotSupportedException($"Unsupported image URI scheme '{u.Scheme}'.");
        }

        try
        {
            return Images.Acquire(uri, _ =>
            {
                var path = u.GetPath();
                if (!File.Exists(path))
                {
                    throw new InvalidImageException();
                }

                Logger.Value.LogDebug("Load image from file: {Path}", path);
                return SKBitmap.Decode(path) ?? throw new InvalidImageException();
            });
        }
        catch (Exception ex) when (ex is InvalidImageException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"Unable to load symbol image '{uri}'.", ex);
        }
    }

    private sealed class InvalidImageException : Exception;

    protected override SKPaint CreatePaint(ExpressionContext context)
    {
        return null;
    }
}
