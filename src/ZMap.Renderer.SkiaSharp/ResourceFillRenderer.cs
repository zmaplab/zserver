using System;
using SkiaSharp;
using ZMap.Infrastructure;
using ZMap.Renderer.SkiaSharp.Internal;
using ZMap.Source;
using ZMap.Style;

namespace ZMap.Renderer.SkiaSharp;

public class ResourceFillRenderer : FillRenderer, IDisposable
{
    private readonly SkiaResourceLoader _resources;
    private readonly bool _ownsResources;

    public ResourceFillRenderer(ResourceFillSymbolizer style, SourceFilePolicy resourcePolicy = null,
        long snapshotVersion = 0, ResourceCache<string, SKImage> images = null) : base(style)
    {
        _resources = new SkiaResourceLoader(resourcePolicy, snapshotVersion, images);
        _ownsResources = true;
    }

    internal ResourceFillRenderer(ResourceFillSymbolizer style, SkiaResourceLoader resources) : base(style)
    {
        _resources = resources ?? throw new ArgumentNullException(nameof(resources));
        _ownsResources = false;
    }

    protected override SKPaint CreatePaint(ExpressionContext context)
    {
        var style = (ResourceFillSymbolizer)Style;
        if (style is SpriteFillSymbolizer)
        {
            throw new UnsupportedRenderingEffectException("Sprite fill rendering is not supported.");
        }

        var uri = style.Uri?.Evaluate(context);
        if (string.IsNullOrEmpty(uri) || !Uri.TryCreate(uri, UriKind.Absolute, out var parsed))
        {
            throw new InvalidOperationException("Invalid resource fill URI.");
        }

        var opacity = style.Opacity?.Evaluate(context, 1) ?? 1;
        var color = style.Color?.Evaluate(context, "#000000") ?? "#000000";
        return _resources.CreateResourceFillPaint(parsed.AbsoluteUri, color, opacity, Style.Antialias);
    }

    public void Dispose()
    {
        if (_ownsResources)
        {
            _resources.Dispose();
        }
    }
}
