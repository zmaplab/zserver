using System;
using System.IO;
using System.Threading;
using NetTopologySuite.Geometries;
using SkiaSharp;
using ZMap.Source;
using ZMap.Style;

namespace ZMap.Renderer.SkiaSharp;

/// <summary>
/// SkiaSharp 请求级图形目标。位图、画布和编码流由单次请求独占。
/// </summary>
public class SkiaGraphicsService : IGraphicsService
{
    private readonly SKBitmap _bitmap;
    private readonly SKCanvas _canvas;

    /// <summary>创建一个透明背景的图形目标，保持既有直接构造行为。</summary>
    /// <param name="width">输出宽度。</param>
    /// <param name="height">输出高度。</param>
    public SkiaGraphicsService(int width, int height)
    {
        _bitmap = new SKBitmap(width, height);
        _canvas = new SKCanvas(_bitmap);
        Width = width;
        Height = height;
    }

    /// <summary>创建一个使用指定初始背景色的图形目标。</summary>
    /// <param name="width">输出宽度。</param>
    /// <param name="height">输出高度。</param>
    /// <param name="background">初始背景；透明表示保留 alpha。</param>
    public SkiaGraphicsService(int width, int height, SKColor background)
        : this(width, height)
    {
        _canvas.Clear(background);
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

    public void Render(Envelope extent, Envelope geometry, ImageData image, RasterStyle style)
    {
        Render(extent, geometry, image, style, new ExpressionContext());
    }

    /// <inheritdoc />
    public void Render(Envelope extent, Envelope geometry, ImageData image, RasterStyle style, ExpressionContext context)
    {
        if (image == null || image.IsEmpty)
        {
            return;
        }

        if (Create(style) is IRasterRender<SKCanvas> renderer)
        {
            renderer.Render(_canvas, geometry, extent, Width, Height, image, context);
        }
    }

    /// <inheritdoc />
    public void Render(Envelope extent, Envelope geometry, ImageData image, RasterStyle style, ExpressionContext context,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Render(extent, geometry, image, style, context);
    }

    public void Render(Envelope extent, Geometry geometry, VectorStyle style, ExpressionContext context)
    {
        if (Create(style) is IVectorRenderer<SKCanvas> renderer)
        {
            renderer.Render(_canvas, geometry, extent, Width, Height, context);
        }
    }

    /// <inheritdoc />
    public void Render(Envelope extent, Geometry geometry, VectorStyle style, ExpressionContext context,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Render(extent, geometry, style, context);
    }

    /// <summary>
    /// 使用 Feature 渲染矢量数据的兼容入口。
    /// </summary>
    /// <param name="extent">渲染范围。</param>
    /// <param name="geometry">待渲染几何对象。</param>
    /// <param name="style">矢量样式。</param>
    /// <param name="feature">当前空间要素。</param>
    public void Render(Envelope extent, Geometry geometry, VectorStyle style, Feature feature)
    {
        Render(extent, geometry, style, new ExpressionContext(feature));
    }

    public void Dispose()
    {
        // 画布持有位图的绘制状态；先释放画布再释放位图，避免位图先于画布失效。
        _canvas.Dispose();
        _bitmap.Dispose();
    }

    private IRenderer Create<TStyle>(TStyle style) where TStyle : Style.Style
    {
        return style switch
        {
            ResourceFillStyle resourceFillStyle => new ResourceFillRenderer(resourceFillStyle),
            FillStyle fillStyle => new FillRenderer(fillStyle),
            LineStyle lineStyle => new LineRenderer(lineStyle),
            TextStyle textStyle => new TextRenderer(textStyle),
            SymbolStyle symbolStyle => new SymbolRenderer(symbolStyle),
            RasterStyle rasterStyle => new RasterRender(rasterStyle),
            // 未知样式说明发布期校验与后端实现不一致，属于内部错误而不是客户端请求错误。
            _ => throw new NotSupportedException($"不支持的样式: {style.GetType().Name}")
        };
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
