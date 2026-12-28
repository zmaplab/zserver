using System;
using System.IO;
using System.Threading;
using NetTopologySuite.Geometries;
using ProjNet.CoordinateSystems;
using SkiaSharp;
using ZMap.Renderer.SkiaSharp.Internal;
using ZMap.Rendering;
using ZMap.Source;
using ZMap.Style;

namespace ZMap.Renderer.SkiaSharp;

/// <summary>
/// SkiaSharp 请求级图形目标。位图与画布按尺寸租用并复用，绘制状态和编码流由单次请求独占。
/// </summary>
internal class SkiaGraphicsService : IDisposable
{
    private readonly SkiaRenderBuffer _buffer;
    private readonly SKBitmap _bitmap;
    private readonly SKCanvas _canvas;
    private readonly SkiaDrawingScratch _scratch;
    private readonly SkiaResourceLoader _resources;
    private int _disposed;

    /// <summary>创建一个透明背景的图形目标，保持既有直接构造行为。</summary>
    /// <param name="width">输出宽度。</param>
    /// <param name="height">输出高度。</param>
    public SkiaGraphicsService(int width, int height, SourceFilePolicy resourcePolicy = null,
        long snapshotVersion = 0)
        : this(width, height, SKColors.Transparent, resourcePolicy, snapshotVersion)
    {
    }

    /// <summary>创建一个使用指定初始背景色的图形目标。</summary>
    /// <param name="width">输出宽度。</param>
    /// <param name="height">输出高度。</param>
    /// <param name="background">初始背景；透明表示保留 alpha。</param>
    /// <param name="resourceRoots">本地样式资源允许根目录。</param>
    public SkiaGraphicsService(int width, int height, SKColor background,
        SourceFilePolicy resourcePolicy = null, long snapshotVersion = 0)
    {
        _buffer = SkiaRenderBufferPool.Shared.Rent(width, height);
        SkiaResourceLoader resources = null;
        try
        {
            resources = new SkiaResourceLoader(resourcePolicy, snapshotVersion);
            _resources = resources;
            _bitmap = _buffer.Bitmap;
            _canvas = _buffer.Canvas;
            _scratch = _buffer.Scratch;
            Width = width;
            Height = height;
            // 复用缓冲可能保留上一次请求的像素，必须按当前请求背景完整清空。
            _canvas.Clear(background);
        }
        catch
        {
            resources?.Dispose();
            SkiaRenderBufferPool.Shared.Return(_buffer);
            throw;
        }
    }

    public string TraceIdentifier { get; set; }
    public int Width { get; }
    public int Height { get; }

    public Stream GetImage(string imageFormat, bool bordered = false)
    {
        if (bordered)
        {
            // 每次请求独享画笔，避免并发边框绘制共享可变 SKPaint。
            using var borderPaint = new SKPaint
            {
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1,
                Color = SKColors.Brown.WithAlpha(byte.MaxValue)
            };
            _canvas.DrawRect(new SKRect(0, 0, Width, Height), borderPaint);
        }

        _canvas.Flush();
        var data = _bitmap.Encode(GetImageFormat(imageFormat), 90);
        if (data == null)
        {
            throw new InvalidOperationException($"SkiaSharp could not encode the image as '{imageFormat}'.");
        }

        // 让返回的流接管 SKData：成功时由调用方释放流即释放编码缓冲，
        // 取消/异常分支释放流同样会确定性释放，不会泄漏原生内存。
        return data.AsStream(streamDisposesData: true);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Skia 的同步编码本身不可中断；取消只在编码前后观察，已编码的缓冲在取消时立即释放。
    /// </remarks>
    public Stream GetImage(string imageFormat, bool bordered, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var stream = GetImage(imageFormat, bordered);
        if (cancellationToken.IsCancellationRequested)
        {
            stream.Dispose();
        }

        cancellationToken.ThrowIfCancellationRequested();
        return stream;
    }

    public void Render(Envelope extent, Envelope geometry, ImageData image, RasterSymbolizer style)
    {
        Render(extent, geometry, image, style, new ExpressionContext());
    }

    /// <inheritdoc />
    public void Render(Envelope extent, Envelope geometry, ImageData image, RasterSymbolizer style, ExpressionContext context)
    {
        if (image == null || image.IsEmpty)
        {
            return;
        }

        new RasterRender(style).Render(_canvas, geometry, extent, Width, Height, image, context);
    }

    /// <inheritdoc />
    public void Render(Envelope extent, Envelope geometry, ImageData image, RasterSymbolizer style, ExpressionContext context,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Render(extent, geometry, image, style, context);
    }

    /// <summary>通过兼容入口绘制旧矢量样式。</summary>
    /// <param name="extent">非空输出范围。</param>
    /// <param name="geometry">非空待绘制几何。</param>
    /// <param name="style">非空旧矢量样式。</param>
    /// <param name="context">非空样式表达式上下文。</param>
    /// <exception cref="ArgumentNullException">范围、几何、样式或上下文为空。</exception>
    /// <exception cref="NotSupportedException">样式不受 Skia 支持。</exception>
    public void Render(Envelope extent, Geometry geometry, Symbolizer style, ExpressionContext context)
    {
        RenderSymbolizer(extent, geometry, style, context, CancellationToken.None);
    }

    /// <inheritdoc />
    public void Render(Envelope extent, Geometry geometry, Symbolizer style, ExpressionContext context,
        CancellationToken cancellationToken)
    {
        RenderSymbolizer(extent, geometry, style, context, cancellationToken);
    }

    /// <summary>使用 V2 符号器绘制矢量几何，不支持的类型明确拒绝。</summary>
    /// <param name="extent">非空输出范围。</param>
    /// <param name="geometry">非空待绘制几何。</param>
    /// <param name="symbolizer">非空矢量符号器。</param>
    /// <param name="context">非空样式表达式上下文。</param>
    /// <param name="cancellationToken">绘制前检查的取消信号。</param>
    /// <exception cref="ArgumentNullException">范围、几何、符号器或上下文为空。</exception>
    /// <exception cref="NotSupportedException">符号器不是受支持的矢量类型。</exception>
    /// <exception cref="OperationCanceledException">绘制前请求已取消。</exception>
    internal void RenderSymbolizer(Envelope extent, Geometry geometry, Symbolizer symbolizer,
        ExpressionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(extent);
        ArgumentNullException.ThrowIfNull(geometry);
        ArgumentNullException.ThrowIfNull(symbolizer);
        ArgumentNullException.ThrowIfNull(context);
        if (symbolizer.Kind != SymbolizerKind.Vector)
        {
            throw new NotSupportedException($"Skia vector symbolizer '{symbolizer.GetType().Name}' is unsupported.");
        }

        switch (symbolizer)
        {
            case ResourceFillSymbolizer resourceFill:
            {
                using var renderer = new ResourceFillRenderer(resourceFill, _resources);
                renderer.Render(_canvas, geometry, extent, Width, Height, context, _scratch.Geometry);
                break;
            }
            case FillSymbolizer fill:
                new FillRenderer(fill).Render(_canvas, geometry, extent, Width, Height, context,
                    _scratch.Geometry);
                break;
            case LineSymbolizer line:
                new LineRenderer(line).Render(_canvas, geometry, extent, Width, Height, context,
                    _scratch.Geometry);
                break;
            case TextSymbolizer text:
                new TextRenderer(text).Render(_canvas, geometry, extent, Width, Height, context);
                break;
            case MarkerSymbolizer marker:
            {
                using var renderer = new SymbolRenderer(marker, _resources);
                renderer.Render(_canvas, geometry, extent, Width, Height, context);
                break;
            }
            default:
                throw new NotSupportedException(
                    $"Skia vector symbolizer '{symbolizer.GetType().Name}' is unsupported.");
        }
    }

    internal void RenderEvaluated(Envelope extent, Geometry geometry, EvaluatedSymbolizer evaluated,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(extent);
        ArgumentNullException.ThrowIfNull(geometry);
        ArgumentNullException.ThrowIfNull(evaluated);
        cancellationToken.ThrowIfCancellationRequested();
        switch (evaluated)
        {
            case EvaluatedFillSymbolizer fill:
                SkiaEvaluatedDrawer.DrawFill(_canvas, geometry, extent, Width, Height, fill, _resources,
                    _scratch);
                break;
            case EvaluatedLineSymbolizer line:
                SkiaEvaluatedDrawer.DrawLine(_canvas, geometry, extent, Width, Height, line, _scratch);
                break;
            case EvaluatedTextSymbolizer text:
                SkiaEvaluatedDrawer.DrawText(_canvas, geometry, extent, Width, Height, text, _scratch);
                break;
            case EvaluatedMarkerSymbolizer marker:
                SkiaEvaluatedDrawer.DrawMarker(_canvas, geometry, extent, Width, Height, marker, _resources,
                    _scratch);
                break;
            default:
                throw new NotSupportedException("The evaluated symbolizer type is not supported by Skia.");
        }
    }

    internal void RenderEvaluated(Envelope extent, Envelope geometry, ImageData image,
        EvaluatedRasterSymbolizer evaluated, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(extent);
        ArgumentNullException.ThrowIfNull(geometry);
        ArgumentNullException.ThrowIfNull(evaluated);
        cancellationToken.ThrowIfCancellationRequested();
        SkiaEvaluatedDrawer.DrawRaster(_canvas, geometry, extent, Width, Height, image, evaluated);
    }

    internal void RenderProjectedEvaluated(Envelope viewport, Envelope sourceExtent,
        CoordinateSystem sourceCrs, CoordinateSystem targetCrs, ImageData image,
        EvaluatedRasterSymbolizer evaluated, CancellationToken cancellationToken)
    {
        SkiaRasterProjector.Project(_canvas, Width, Height, viewport, sourceExtent, sourceCrs, targetCrs,
            image, evaluated, cancellationToken);
    }

    /// <summary>
    /// 使用 Feature 渲染矢量数据的兼容入口。
    /// </summary>
    /// <param name="extent">渲染范围。</param>
    /// <param name="geometry">待渲染几何对象。</param>
    /// <param name="style">矢量样式。</param>
    /// <param name="feature">当前空间要素。</param>
    public void Render(Envelope extent, Geometry geometry, Symbolizer style, Feature feature)
    {
        Render(extent, geometry, style, new ExpressionContext(feature));
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            _resources.Dispose();
        }
        finally
        {
            SkiaRenderBufferPool.Shared.Return(_buffer);
        }
    }

    /// <summary>把受支持的媒体类型映射到 Skia 编码器；未知格式显式失败而不是回退 PNG。</summary>
    /// <param name="format">已规范化的请求媒体类型。</param>
    /// <returns>对应的 Skia 编码格式。</returns>
    /// <exception cref="NotSupportedException">格式为空或未被当前后端支持。</exception>
    private static SKEncodedImageFormat GetImageFormat(string format)
    {
        return format?.Trim().ToLowerInvariant() switch
        {
            ImageFormats.Png => SKEncodedImageFormat.Png,
            ImageFormats.Jpeg => SKEncodedImageFormat.Jpeg,
            ImageFormats.Webp => SKEncodedImageFormat.Webp,
            _ => throw new NotSupportedException($"The image format '{format}' is not supported by SkiaSharp.")
        };
    }
}
