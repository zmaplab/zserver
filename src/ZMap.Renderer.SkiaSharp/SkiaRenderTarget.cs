using System;
using System.IO;
using System.Threading;
using NetTopologySuite.Geometries;
using ZMap.Rendering;
using ZMap.Source;

namespace ZMap.Renderer.SkiaSharp;

/// <summary>请求独占的 Skia 绘制和编码目标；所有绘制输入均为引擎已求值参数。</summary>
internal sealed class SkiaRenderTarget : IRenderTarget, IProjectedRasterTarget
{
    private readonly SkiaGraphicsService _graphics;
    private readonly Envelope _extent;
    private int _disposed;

    internal SkiaRenderTarget(SkiaGraphicsService graphics, RenderTargetDescriptor descriptor)
    {
        _graphics = graphics ?? throw new ArgumentNullException(nameof(graphics));
        _extent = new Envelope(
            descriptor.Extent.MinX,
            descriptor.Extent.MaxX,
            descriptor.Extent.MinY,
            descriptor.Extent.MaxY);
    }

    /// <inheritdoc />
    public void Draw(Geometry geometry, EvaluatedSymbolizer symbolizer, CancellationToken cancellationToken)
    {
        _graphics.RenderEvaluated(_extent, geometry, symbolizer, cancellationToken);
    }

    /// <inheritdoc />
    public void DrawRaster(Envelope extent, Envelope geometry, ImageData image,
        EvaluatedRasterSymbolizer symbolizer, CancellationToken cancellationToken)
    {
        _graphics.RenderEvaluated(extent, geometry, image, symbolizer, cancellationToken);
    }

    /// <inheritdoc />
    public void DrawProjectedRaster(Envelope sourceExtent,
        ProjNet.CoordinateSystems.CoordinateSystem sourceCrs,
        ProjNet.CoordinateSystems.CoordinateSystem targetCrs, ImageData image,
        EvaluatedRasterSymbolizer symbolizer, CancellationToken cancellationToken)
    {
        _graphics.RenderProjectedEvaluated(_extent, sourceExtent, sourceCrs, targetCrs, image,
            symbolizer, cancellationToken);
    }

    public Stream Encode(string format, bool bordered, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return _graphics.GetImage(format, bordered, cancellationToken);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _graphics.Dispose();
        }
    }
}
