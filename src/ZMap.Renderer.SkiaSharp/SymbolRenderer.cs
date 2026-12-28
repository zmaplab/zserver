using System;
using NetTopologySuite.Geometries;
using SkiaSharp;
using ZMap.Infrastructure;
using ZMap.Renderer.SkiaSharp.Internal;
using ZMap.Renderer.SkiaSharp.Utilities;
using ZMap.Source;
using ZMap.Style;

namespace ZMap.Renderer.SkiaSharp;

public class SymbolRenderer : SkiaRenderer, IDisposable
{
    private readonly MarkerSymbolizer _style;
    private readonly SkiaResourceLoader _resources;
    private readonly bool _ownsResources;

    public SymbolRenderer(MarkerSymbolizer style, SourceFilePolicy resourcePolicy = null,
        long snapshotVersion = 0, ResourceCache<string, SKBitmap> images = null)
        : this(style, new SkiaResourceLoader(resourcePolicy, snapshotVersion, symbolImages: images), true)
    {
    }

    internal SymbolRenderer(MarkerSymbolizer style, SkiaResourceLoader resources)
        : this(style, resources, false)
    {
    }

    private SymbolRenderer(MarkerSymbolizer style, SkiaResourceLoader resources, bool ownsResources)
    {
        _style = style ?? throw new ArgumentNullException(nameof(style));
        _resources = resources ?? throw new ArgumentNullException(nameof(resources));
        _ownsResources = ownsResources;
    }

    public override void Render(SKCanvas graphics, Geometry geometry, Envelope extent, int width, int height,
        ExpressionContext context)
    {
        var interiorPoint = geometry.InteriorPoint;
        var centroid = new Coordinate(interiorPoint.X, interiorPoint.Y);

        var size = _style.Size?.Evaluate(context, 14) ?? 14;
        var rotation = _style.Rotation?.Evaluate(context, 0) ?? 0;
        if (size <= 0 || !float.IsFinite(rotation))
        {
            throw new UnsupportedRenderingEffectException("Marker size or rotation is invalid.");
        }

        if (rotation != 0)
        {
            throw new UnsupportedRenderingEffectException("Marker rotation is not supported.");
        }

        var half = size / 2f;
        var centroidPoint = CoordinateTransformUtility.WordToExtent(extent, width, height, centroid);
        var rect = new SKRect(centroidPoint.X - half, centroidPoint.Y - half, centroidPoint.X + half,
            centroidPoint.Y + half);
        var uri = _style.Uri?.Evaluate(context);
        using var lease = _resources.AcquireSymbolBitmap(uri);
        using var paint = new SKPaint
        {
            Color = ColorUtility.GetColor("#ffffffff", _style.Opacity?.Evaluate(context, 1) ?? 1)
        };
        graphics.DrawBitmap(lease?.Resource ?? SkiaResourceLoader.DefaultMarkerBitmap, rect, paint);
    }

    public void Dispose()
    {
        if (_ownsResources)
        {
            _resources.Dispose();
        }
    }

    protected override SKPaint CreatePaint(ExpressionContext context)
    {
        return null;
    }
}
