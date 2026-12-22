using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using NetTopologySuite.Geometries;
using ProjNet.CoordinateSystems;
using SkiaSharp;
using ZMap.Infrastructure;
using ZMap.Source;
using ZMap.Style;

namespace ZMap.Renderer.SkiaSharp;

/// <summary>
/// SkiaSharp 请求级图形目标。位图、画布和编码流由单次请求独占。
/// </summary>
internal class SkiaGraphicsService : IDisposable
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

        if (Create(style) is IRasterRender<SKCanvas> renderer)
        {
            renderer.Render(_canvas, geometry, extent, Width, Height, image, context);
        }
    }

    /// <inheritdoc />
    public void Render(Envelope extent, Envelope geometry, ImageData image, RasterSymbolizer style, ExpressionContext context,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Render(extent, geometry, image, style, context);
    }

    // 逐输出像素反变换到源范围；临时位图只覆盖源影像投影到输出画布的相交区域。
    internal void RenderProjected(Envelope viewport, Envelope sourceExtent, CoordinateSystem sourceCrs,
        CoordinateSystem targetCrs, ImageData image, RasterSymbolizer symbolizer, ExpressionContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewport);
        ArgumentNullException.ThrowIfNull(sourceExtent);
        ArgumentNullException.ThrowIfNull(sourceCrs);
        ArgumentNullException.ThrowIfNull(targetCrs);
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(symbolizer);
        cancellationToken.ThrowIfCancellationRequested();
        if (viewport.IsNull || !double.IsFinite(viewport.MinX) || !double.IsFinite(viewport.MaxX) ||
            !double.IsFinite(viewport.MinY) || !double.IsFinite(viewport.MaxY) ||
            viewport.Width <= 0 || viewport.Height <= 0)
            throw new ArgumentException("Viewport extent must be finite and nonempty.", nameof(viewport));
        if (sourceExtent.IsNull || !double.IsFinite(sourceExtent.MinX) || !double.IsFinite(sourceExtent.MaxX) ||
            !double.IsFinite(sourceExtent.MinY) || !double.IsFinite(sourceExtent.MaxY) ||
            sourceExtent.Width <= 0 || sourceExtent.Height <= 0)
            throw new ArgumentException("Source raster extent must be nonempty.", nameof(sourceExtent));
        var inverse = CoordinateReferenceSystem.CreateTransformation(targetCrs, sourceCrs)
            ?? throw new NotSupportedException("Raster coordinate transformation is unavailable.");
        var projected = sourceExtent.Transform(sourceCrs, targetCrs);
        if (!double.IsFinite(projected.MinX) || !double.IsFinite(projected.MaxX) ||
            !double.IsFinite(projected.MinY) || !double.IsFinite(projected.MaxY))
            throw new ArgumentException("Projected raster extent is not finite.", nameof(sourceExtent));
        var intersection = projected.Intersection(viewport);
        if (intersection.IsNull || intersection.Width <= 0 || intersection.Height <= 0) return;

        var minX = Math.Clamp((int)Math.Floor((intersection.MinX - viewport.MinX) / viewport.Width * Width), 0, Width);
        var maxX = Math.Clamp((int)Math.Ceiling((intersection.MaxX - viewport.MinX) / viewport.Width * Width), 0, Width);
        var minY = Math.Clamp((int)Math.Floor((viewport.MaxY - intersection.MaxY) / viewport.Height * Height), 0, Height);
        var maxY = Math.Clamp((int)Math.Ceiling((viewport.MaxY - intersection.MinY) / viewport.Height * Height), 0, Height);
        if (minX >= maxX || minY >= maxY) return;

        using var source = DecodeRaster(image);
        using var projectedPixels = new SKBitmap(maxX - minX, maxY - minY, SKColorType.Rgba8888, SKAlphaType.Premul);
        projectedPixels.Erase(SKColors.Transparent);
        for (var y = minY; y < maxY; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var targetY = viewport.MaxY - (y + 0.5) * viewport.Height / Height;
            for (var x = minX; x < maxX; x++)
            {
                var targetX = viewport.MinX + (x + 0.5) * viewport.Width / Width;
                var (sourceX, sourceY) = inverse.MathTransform.Transform(targetX, targetY);
                if (!double.IsFinite(sourceX) || !double.IsFinite(sourceY) ||
                    sourceX < sourceExtent.MinX || sourceX >= sourceExtent.MaxX ||
                    sourceY <= sourceExtent.MinY || sourceY > sourceExtent.MaxY)
                    continue;
                var sx = (int)((sourceX - sourceExtent.MinX) / sourceExtent.Width * source.Width);
                var sy = (int)((sourceExtent.MaxY - sourceY) / sourceExtent.Height * source.Height);
                if (sx >= 0 && sx < source.Width && sy >= 0 && sy < source.Height)
                    projectedPixels.SetPixel(x - minX, y - minY, source.GetPixel(sx, sy));
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        using var paint = new RasterRender(symbolizer).CreateProjectedPaint(context);
        _canvas.DrawBitmap(projectedPixels, minX, minY, paint);
    }

    // 像素缓冲使用既有渲染器的 RGBA8888、预乘 alpha 约定；编码图片由 Skia 解码。
    private static SKBitmap DecodeRaster(ImageData image)
    {
        if (image.Type == ImageDataType.Image && image.Data is byte[] encoded)
            return SKBitmap.Decode(encoded) ?? throw new ArgumentException("Raster image could not be decoded.");
        if (image.Type != ImageDataType.Pixels || image.Width <= 0 || image.Height <= 0)
            throw new ArgumentException("Raster pixels and dimensions are invalid.");
        var length = checked(image.Width * image.Height);
        if (image.Data is not byte[] && image.Data is not int[])
            throw new ArgumentException("Raster pixel buffer type is unsupported.");
        if ((image.Data is byte[] bytes && bytes.Length != checked(length * 4)) ||
            (image.Data is int[] integers && integers.Length != length))
            throw new ArgumentException("Raster pixel buffer length does not match its dimensions.");
        var bitmap = new SKBitmap(image.Width, image.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        try
        {
            if (image.Data is byte[] data) Marshal.Copy(data, 0, bitmap.GetPixels(), data.Length);
            else if (image.Data is int[] pixels) Marshal.Copy(pixels, 0, bitmap.GetPixels(), pixels.Length);
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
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
        if (symbolizer.Kind != SymbolizerKind.Vector || Create(symbolizer) is not IVectorRenderer<SKCanvas> renderer)
            throw new NotSupportedException($"Skia vector symbolizer '{symbolizer.GetType().Name}' is unsupported.");
        renderer.Render(_canvas, geometry, extent, Width, Height, context);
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
        // 画布持有位图的绘制状态；先释放画布再释放位图，避免位图先于画布失效。
        _canvas.Dispose();
        _bitmap.Dispose();
    }

    private IRenderer Create(Symbolizer style)
    {
        return style switch
        {
            ResourceFillSymbolizer resourceFillStyle => new ResourceFillRenderer(resourceFillStyle),
            FillSymbolizer fillStyle => new FillRenderer(fillStyle),
            LineSymbolizer lineStyle => new LineRenderer(lineStyle),
            TextSymbolizer textStyle => new TextRenderer(textStyle),
            MarkerSymbolizer symbolStyle => new SymbolRenderer(symbolStyle),
            RasterSymbolizer rasterStyle => new RasterRender(rasterStyle),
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
