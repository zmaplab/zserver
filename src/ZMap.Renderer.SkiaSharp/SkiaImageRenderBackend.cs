using System;
using System.IO;
using System.Threading;
using NetTopologySuite.Geometries;
using ZMap.Rendering;
using ZMap.Source;
using ZMap.Style;

namespace ZMap.Renderer.SkiaSharp;

/// <summary>
/// SkiaSharp 图片后端适配器，将后端无关目标委托给现有 GraphicsService。
/// </summary>
public sealed class SkiaImageRenderBackend : IImageRenderBackend
{
    private readonly IGraphicsServiceProvider _provider;

    /// <summary>创建 Skia 图片后端。</summary>
    /// <param name="provider">现有图形服务工厂。</param>
    public SkiaImageRenderBackend(IGraphicsServiceProvider provider)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
    }

    /// <summary>稳定后端标识。</summary>
    public string Id => "skia";

    /// <summary>Skia 输出能力。</summary>
    public ImageBackendCapabilities Capabilities => _provider.GetCapabilities();

    /// <summary>判断 Skia 是否支持格式和透明组合。</summary>
    public bool CanEncode(string format, bool transparent)
    {
        return Capabilities.SupportsFormat(format) &&
               (!transparent || Capabilities.SupportsTransparentBackground(format));
    }

    /// <summary>创建请求独占 Skia 目标。</summary>
    public IRenderTarget CreateTarget(RenderTargetDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        var viewport = new Viewport
        {
            Width = descriptor.Width,
            Height = descriptor.Height,
            Extent = new NetTopologySuite.Geometries.Envelope(
                descriptor.Extent.MinX,
                descriptor.Extent.MaxX,
                descriptor.Extent.MinY,
                descriptor.Extent.MaxY),
            Transparent = descriptor.Transparent,
            BackgroundColor = descriptor.BackgroundColor
        };
        return new SkiaRenderTarget(_provider.Create(descriptor.Width, descriptor.Height, viewport), descriptor);
    }
}

/// <summary>请求独占的现有 Skia GraphicsService 包装。</summary>
internal sealed class SkiaRenderTarget : IRenderTarget
{
    private readonly IGraphicsService _graphics;
    private readonly NetTopologySuite.Geometries.Envelope _extent;
    private int _disposed;

    internal SkiaRenderTarget(IGraphicsService graphics, RenderTargetDescriptor descriptor)
    {
        _graphics = graphics ?? throw new ArgumentNullException(nameof(graphics));
        _extent = new NetTopologySuite.Geometries.Envelope(
            descriptor.Extent.MinX,
            descriptor.Extent.MaxX,
            descriptor.Extent.MinY,
            descriptor.Extent.MaxY);
    }

    public void Draw(Geometry geometry, Symbolizer symbolizer, ExpressionContext context,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (symbolizer is not VectorStyle vector)
        {
            throw new NotSupportedException($"Skia vector symbolizer '{symbolizer.GetType().Name}' is unsupported.");
        }

        _graphics.Render(_extent, geometry,
            vector,
            context,
            cancellationToken);
    }

    public void DrawRaster(Envelope extent, Envelope geometry, ImageData image, RasterSymbolizer symbolizer,
        ExpressionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _graphics.Render(extent, geometry, image, symbolizer, context, cancellationToken);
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
