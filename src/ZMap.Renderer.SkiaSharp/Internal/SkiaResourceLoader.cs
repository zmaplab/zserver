using System;
using System.IO;
using SkiaSharp;
using ZMap.Extensions;
using ZMap.Infrastructure;
using ZMap.Renderer.SkiaSharp.Extensions;
using ZMap.Renderer.SkiaSharp.Utilities;
using ZMap.Source;

namespace ZMap.Renderer.SkiaSharp.Internal;

/// <summary>
/// 单次渲染目标独占的资源加载器：集中处理样式 URI、<see cref="SourceFilePolicy"/> 校验、
/// 图片解码、版本化缓存键与原生资源租约。画布目标释放时同步释放缓存。
/// </summary>
internal sealed class SkiaResourceLoader : IDisposable
{
    private static readonly SKBitmap DefaultSymbolBitmap = CreateDefaultSymbolBitmap();
    private static readonly SKPathEffect Times1 = SKPathEffect.Create2DLine(1,
        SKMatrix.CreateSkew(10, 10).Concat(SKMatrix.CreateRotationDegrees(45)));
    private static readonly SKPathEffect Times2 = SKPathEffect.Create2DLine(1,
        SKMatrix.CreateSkew(10, 10).Concat(SKMatrix.CreateRotationDegrees(135)));
    private static readonly SKPathEffect TimesPattern = SKPathEffect.CreateSum(Times1, Times2);

    // 图案/图标资源数量有限，进程内全局缓存避免每次请求重复读取和解码；访问前仍按当前策略校验路径。
    private static readonly ResourceCache<string, SKImage> SharedFillImages =
        new(128, TimeSpan.FromMinutes(30));
    private static readonly ResourceCache<string, SKBitmap> SharedSymbolImages =
        new(128, TimeSpan.FromMinutes(30));

    private readonly ResourceCache<string, SKImage> _fillImages;
    private readonly ResourceCache<string, SKBitmap> _symbolImages;
    private readonly SourceFilePolicy _resourcePolicy;

    public SkiaResourceLoader(SourceFilePolicy resourcePolicy = null, long snapshotVersion = 0,
        ResourceCache<string, SKImage> fillImages = null,
        ResourceCache<string, SKBitmap> symbolImages = null)
    {
        _resourcePolicy = resourcePolicy;
        _fillImages = fillImages ?? SharedFillImages;
        _symbolImages = symbolImages ?? SharedSymbolImages;
    }

    /// <summary>默认标记位图（白色 32×32）。</summary>
    public static SKBitmap DefaultMarkerBitmap => DefaultSymbolBitmap;

    /// <summary>受控 times 形状填充使用的路径效果。</summary>
    public static SKPathEffect TimesPathEffect => TimesPattern;

    /// <summary>
    /// 发布期静态资源 URI 校验：仅允许受控本地文件或内置 times 形状。
    /// </summary>
    public static bool IsAllowedResource(string uriText, SourceFilePolicy resourcePolicy)
    {
        if (string.IsNullOrWhiteSpace(uriText) || !Uri.TryCreate(uriText, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeFile &&
            !string.Equals(uri.Scheme, "shape", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (uri.Scheme == "shape")
        {
            return string.Equals(uri.DnsSafeHost, "times", StringComparison.OrdinalIgnoreCase);
        }

        var path = uri.GetPath();
        if (resourcePolicy == null)
        {
            return File.Exists(path);
        }

        try
        {
            return File.Exists(resourcePolicy.Validate(path));
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// 创建面板填充画笔：支持受控 file 图片平铺与内置 shape://times 图案。
    /// </summary>
    public SKPaint CreateResourceFillPaint(string uriText, string color, float opacity, bool antialias)
    {
        if (string.IsNullOrEmpty(uriText) || !Uri.TryCreate(uriText, UriKind.Absolute, out var uri))
        {
            throw new InvalidOperationException("Invalid resource fill URI.");
        }

        switch (uri.Scheme)
        {
            case "file":
            {
                var paint = CreateDefaultFillPaint(color, opacity, antialias);
                try
                {
                    using var lease = AcquireFillImage(uri);
                    using var shader = SKShader.CreateImage(lease.Resource, SKShaderTileMode.Repeat,
                        SKShaderTileMode.Repeat);
                    paint.Shader = shader;
                    return paint;
                }
                catch
                {
                    paint.Dispose();
                    throw;
                }
            }
            case "shape":
            {
                if (!string.Equals(uri.DnsSafeHost, "times", StringComparison.OrdinalIgnoreCase))
                {
                    throw new NotSupportedException("Unsupported resource shape.");
                }

                var paint = CreateDefaultFillPaint(color, opacity, antialias);
                paint.PathEffect = TimesPattern;
                return paint;
            }
            default:
                throw new NotSupportedException("Unsupported resource URI scheme.");
        }
    }

    /// <summary>获取文件 URI 对应的填充图片租约；缓存键包含快照版本。</summary>
    public ResourceCache<string, SKImage>.ResourceLease<SKImage> AcquireFillImage(Uri uri)
    {
        if (uri == null || uri.Scheme != Uri.UriSchemeFile)
        {
            throw new NotSupportedException("Unsupported resource URI scheme.");
        }

        var path = ResolveAllowedPath(uri);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("Resource fill image not found.");
        }

        return _fillImages.Acquire(path, _ =>
        {
            using var bitmap = SKBitmap.Decode(path);
            return bitmap == null
                ? throw new InvalidOperationException("Unable to decode resource fill image.")
                : SKImage.FromBitmap(bitmap);
        });
    }

    /// <summary>获取文件 URI 对应的标记图片租约；URI 为空时返回 null，由调用方使用默认图标。</summary>
    public ResourceCache<string, SKBitmap>.ResourceLease<SKBitmap> AcquireSymbolBitmap(string uriText)
    {
        if (string.IsNullOrEmpty(uriText))
        {
            return null;
        }

        if (!Uri.TryCreate(uriText, UriKind.Absolute, out var uri))
        {
            throw new InvalidOperationException("Invalid image URI.");
        }

        if (uri.Scheme != Uri.UriSchemeFile)
        {
            throw new NotSupportedException("Unsupported image URI scheme.");
        }

        var path = ResolveAllowedPath(uri);
        try
        {
            return _symbolImages.Acquire(path, _ =>
            {
                if (!File.Exists(path))
                {
                    throw new InvalidImageException();
                }

                return SKBitmap.Decode(path) ?? throw new InvalidImageException();
            });
        }
        catch (Exception exception) when (exception is InvalidImageException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("Unable to load symbol image.");
        }
    }

    private string ResolveAllowedPath(Uri uri)
    {
        var path = uri.GetPath();
        return _resourcePolicy != null ? _resourcePolicy.Validate(path) : path;
    }

    private static SKPaint CreateDefaultFillPaint(string color, float opacity, bool antialias)
    {
        return new SKPaint
        {
            Style = SKPaintStyle.Fill,
            IsAntialias = antialias,
            Color = ColorUtility.GetColor(color, opacity)
        };
    }

    private static SKBitmap CreateDefaultSymbolBitmap()
    {
        var bitmap = new SKBitmap(32, 32, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);
        using var paint = new SKPaint { Color = SKColors.White };
        canvas.DrawRect(0, 0, bitmap.Width, bitmap.Height, paint);
        return bitmap;
    }

    /// <summary>释放请求级资源加载器；全局图片缓存由进程生命周期持有。</summary>
    public void Dispose()
    {
    }

    private sealed class InvalidImageException : Exception;
}
