using System;
using System.IO;
using System.Threading;
using NetTopologySuite.Geometries;
using ZMap.Infrastructure;
using ZMap.Rendering;
using ZMap.Source;
using ZMap.Style;

namespace ZMap.Renderer.SkiaSharp;

/// <summary>
/// SkiaSharp 图片后端，为每次请求创建独占的 Skia 渲染目标。
/// </summary>
public sealed class SkiaImageRenderBackend : IImageRenderBackend
{
    /// <summary>稳定后端标识。</summary>
    public string Id => "skia";

    /// <summary>Skia 输出能力。</summary>
    public ImageBackendCapabilities Capabilities => SkiaBackendDefaults.Capabilities;

    /// <summary>判断 Skia 是否支持格式和透明组合。</summary>
    public bool CanEncode(string format, bool transparent)
    {
        return Capabilities.SupportsFormat(format) &&
               (!transparent || Capabilities.SupportsTransparentBackground(format));
    }

    /// <summary>创建请求独占 Skia 目标。</summary>
    /// <param name="descriptor">非空的输出尺寸、范围和背景描述。</param>
    /// <returns>调用方负责释放的渲染目标。</returns>
    /// <exception cref="ArgumentNullException">描述为空。</exception>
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
        var graphics = new SkiaGraphicsService(descriptor.Width, descriptor.Height,
            SkiaBackendDefaults.ResolveBackground(viewport));
        try
        {
            return new SkiaRenderTarget(graphics, descriptor);
        }
        catch
        {
            ResourceDisposal.DisposeSafely(graphics);
            throw;
        }
    }
}

/// <summary>请求独占的 Skia 绘制和编码目标。</summary>
internal sealed class SkiaRenderTarget : IRenderTarget, IProjectedRasterTarget
{
    private readonly SkiaGraphicsService _graphics;
    private readonly NetTopologySuite.Geometries.Envelope _extent;
    private int _disposed;

    internal SkiaRenderTarget(SkiaGraphicsService graphics, RenderTargetDescriptor descriptor)
    {
        _graphics = graphics ?? throw new ArgumentNullException(nameof(graphics));
        _extent = new NetTopologySuite.Geometries.Envelope(
            descriptor.Extent.MinX,
            descriptor.Extent.MaxX,
            descriptor.Extent.MinY,
            descriptor.Extent.MaxY);
    }

    /// <summary>绘制单个矢量几何及其符号器。</summary>
    /// <param name="geometry">非空待绘制几何。</param>
    /// <param name="symbolizer">非空且受 Skia 支持的矢量符号器。</param>
    /// <param name="context">非空样式表达式上下文。</param>
    /// <param name="cancellationToken">绘制前检查的取消信号。</param>
    /// <exception cref="ArgumentNullException">几何、符号器或上下文为空。</exception>
    /// <exception cref="NotSupportedException">符号器不受 Skia 支持。</exception>
    /// <exception cref="OperationCanceledException">绘制前已取消。</exception>
    public void Draw(Geometry geometry, Symbolizer symbolizer, ExpressionContext context,
        CancellationToken cancellationToken)
    {
        _graphics.RenderSymbolizer(_extent, geometry, symbolizer, context, cancellationToken);
    }

    public void DrawRaster(Envelope extent, Envelope geometry, ImageData image, RasterSymbolizer symbolizer,
        ExpressionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _graphics.Render(extent, geometry, image, symbolizer, context, cancellationToken);
    }

    /// <inheritdoc />
    public void DrawProjectedRaster(Envelope sourceExtent,
        ProjNet.CoordinateSystems.CoordinateSystem sourceCrs,
        ProjNet.CoordinateSystems.CoordinateSystem targetCrs, ImageData image, RasterSymbolizer symbolizer,
        ExpressionContext context, CancellationToken cancellationToken)
    {
        _graphics.RenderProjected(_extent, sourceExtent, sourceCrs, targetCrs, image, symbolizer, context,
            cancellationToken);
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
