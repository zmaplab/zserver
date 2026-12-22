using System;
using System.IO;
using SkiaSharp;
using ZMap.Extensions;
using ZMap.Infrastructure;
using ZMap.Renderer.SkiaSharp.Extensions;
using ZMap.Renderer.SkiaSharp.Utilities;
using ZMap.Style;

namespace ZMap.Renderer.SkiaSharp;

public class ResourceFillRenderer(ResourceFillSymbolizer style) : FillRenderer(style)
{
    private static readonly ResourceCache<string, SKImage> Images = new(128, TimeSpan.FromMinutes(30));
    private static readonly SKPathEffect Times1 = SKPathEffect.Create2DLine(1,
        SKMatrix.CreateSkew(10, 10).Concat(SKMatrix.CreateRotationDegrees(45)));

    private static readonly SKPathEffect Times2 = SKPathEffect.Create2DLine(1,
        SKMatrix.CreateSkew(10, 10).Concat(SKMatrix.CreateRotationDegrees(135)));

    private static readonly SKPathEffect Times = SKPathEffect.CreateSum(Times1, Times2);

    protected override SKPaint CreatePaint(ExpressionContext context)
    {
        var style = (ResourceFillSymbolizer)Style;
        if (style is SpriteFillSymbolizer)
            throw new UnsupportedRenderingEffectException("Sprite fill rendering is not supported.");

        var uri = style.Uri?.Evaluate(context);
        if (string.IsNullOrEmpty(uri) || !Uri.TryCreate(uri, UriKind.Absolute, out var u))
        {
            throw new InvalidOperationException($"Invalid resource fill URI '{uri}'.");
        }

        SKPaint paint;

        var opacity = style.Opacity?.Evaluate(context, 1) ?? 1;
        var color = style.Color?.Evaluate(context, "#000000") ?? "#000000";
        var antialias = Style.Antialias;
        switch (u.Scheme)
        {
            case "file":
            {
                var path = u.GetPath();
                if (!File.Exists(path))
                    throw new FileNotFoundException("Resource fill image not found.", path);
                paint = GetDefaultPaint(color, opacity, antialias);
                try
                {
                    using var imageLease = Images.Acquire(path, static imagePath =>
                    {
                        using var bitmap = SKBitmap.Decode(imagePath);
                        return bitmap == null
                            ? throw new InvalidOperationException($"无法解码填充图片 {imagePath}")
                            : SKImage.FromBitmap(bitmap);
                    });
                    using var shader = SKShader.CreateImage(
                        imageLease.Resource,
                        SKShaderTileMode.Repeat,
                        SKShaderTileMode.Repeat);
                    paint.Shader = shader;
                }
                catch
                {
                    paint.Dispose();
                    throw;
                }

                break;
            }
            case "shape":
            {
                if (u.DnsSafeHost != "times")
                    throw new NotSupportedException($"Unsupported resource shape '{u.DnsSafeHost}'.");
                paint = GetDefaultPaint(color, opacity, antialias);
                paint.PathEffect = Times;

                break;
            }
            default:
            {
                throw new NotSupportedException($"Unsupported resource URI scheme '{u.Scheme}'.");
            }
        }

        return paint;
    }

    private SKPaint GetDefaultPaint(string color, float opacity, bool antialias)
    {
        var paint = new SKPaint
        {
            Style = SKPaintStyle.Fill,
            IsAntialias = antialias,
            Color = ColorUtility.GetColor(color, opacity)
        };
        return paint;
    }
}
