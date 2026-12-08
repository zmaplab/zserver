using System.Threading;

namespace ZMap;

/// <summary>
/// 每个地图实例需要设置
/// GridSet
/// 1. 渲染是当前地图的级别、GridSet通过级别、行列号获取对应的区域
/// 如果图层数据是矢量数据，则可以直接获取对应区域的矢量后进行样式渲染
/// 如果图层是栅格、瓦片数据，则需要根据区域重新算出相交的瓦片、然后获取瓦片数据进行渲染
/// </summary>
public class Map
{
    private readonly List<Layer> _layers = new();
    private IGraphicsServiceProvider _graphicsServiceProvider;
    private Zoom _zoom;
    private int _srid;
    public IReadOnlyCollection<Layer> Layers => _layers;
    public string Id { get; private set; }

    public Map SetZoom(Zoom zoom)
    {
        _zoom = zoom;
        return this;
    }

    public Map SetSrid(int srid)
    {
        _srid = srid;
        return this;
    }

    public Map SetId(string id)
    {
        Id = id;
        return this;
    }

    public Map SetGraphicsContextFactory(IGraphicsServiceProvider graphicsServiceProvider)
    {
        _graphicsServiceProvider = graphicsServiceProvider;
        return this;
    }

    /// <summary>加载并加入本次请求的图层；取消时不再加载后续图层。</summary>
    /// <param name="layers">请求级图层副本，不能为 null。</param>
    /// <param name="cancellationToken">请求取消信号。</param>
    /// <returns>当前 Map，便于链式调用。</returns>
    /// <exception cref="ArgumentNullException">layers 为 null。</exception>
    /// <exception cref="OperationCanceledException">请求已取消。</exception>
    public async Task<Map> AddLayers(IEnumerable<Layer> layers, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(layers);
        foreach (var layer in layers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await layer.LoadAsync(cancellationToken);
            _layers.Add(layer);
        }

        return this;
    }

    /// <summary>
    /// 获取指定区域的图片
    /// 只传渲染区域，而不使用 tile 的原因是，即便 matrixSet 名称一样，并不能保证是一致的。
    /// </summary>
    /// <param name="viewport">请求的渲染范围与尺寸；Extent 必须有效，宽高必须为正且不超过渲染上限。</param>
    /// <param name="imageFormat">输出图像格式；会先规范化历史别名，再校验当前后端能力。</param>
    /// <param name="cancellationToken">请求取消信号；取消时释放图形目标且不返回成功图像。</param>
    /// <returns>非空且非零字节的图像流；调用方负责释放。</returns>
    /// <exception cref="ArgumentNullException">viewport 为空。</exception>
    /// <exception cref="ArgumentException">viewport 范围为空或无效、尺寸非正或超过渲染上限。</exception>
    /// <exception cref="InvalidOperationException">未配置图形服务、创建失败或返回空图像。</exception>
    /// <exception cref="ImageFormatNotSupportedException">输出格式无法规范化或未被当前图片后端支持。</exception>
    /// <exception cref="OperationCanceledException">请求已取消。</exception>
    public async Task<Stream> GetImageAsync(Viewport viewport, string imageFormat,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(viewport);
        if (viewport.Extent == null || viewport.Extent.IsNull)
        {
            throw new ArgumentException("A valid viewport extent is required.", nameof(viewport));
        }

        // 超大画布会在原生内存中分配 bitmap；HTTP 入口之外也必须拒绝，避免后台任务绕过参数校验。
        RenderLimits.ValidateSize(viewport.Width, viewport.Height, nameof(viewport));

        if (_graphicsServiceProvider == null)
        {
            throw new InvalidOperationException("A graphics service provider is required.");
        }

        // 先规范化历史别名，再按后端能力显式拒绝格式；未知参数不会被静默忽略。
        if (!ImageFormats.TryNormalize(imageFormat, out var mediaType))
        {
            throw new ImageFormatNotSupportedException(imageFormat, _graphicsServiceProvider.GetCapabilities());
        }

        // 能力校验和编码器必须使用同一个规范化媒体类型，Content-Type 才能与实际字节一致。
        var capabilities = _graphicsServiceProvider.GetCapabilities();
        if (!capabilities.SupportsFormat(mediaType))
        {
            throw new ImageFormatNotSupportedException(imageFormat, capabilities);
        }

        if (viewport.Transparent && !capabilities.SupportsTransparentBackground(mediaType))
        {
            // JPEG/BMP 等格式无法表达 alpha，透明请求必须显式失败，不能输出黑底成功图片。
            throw new ImageFormatNotSupportedException(imageFormat, capabilities);
        }

        cancellationToken.ThrowIfCancellationRequested();

        var graphicsService =
            _graphicsServiceProvider.Create(viewport.Width, viewport.Height, viewport) ??
            throw new InvalidOperationException("The graphics service could not be created.");

        // 上下文拥有本次请求的画布；成功输出流的所有权在返回时转移给调用方。
        using var context = new RenderContext(graphicsService, viewport, _srid, _zoom, cancellationToken,
            ownsGraphicsService: true);

        graphicsService.TraceIdentifier = Id;

        // 图层倒序渲染， 才不会被覆盖
        for (var i = _layers.Count - 1; i >= 0; --i)
        {
            context.ThrowIfCancellationRequested();
            var layer = _layers[i];
            await layer.RenderAsync(context);
        }

        context.ThrowIfCancellationRequested();
        var image = graphicsService.GetImage(mediaType, viewport.Bordered, cancellationToken);
        if (image == null || ReferenceEquals(image, Stream.Null) || image.CanSeek && image.Length == 0)
        {
            // 编码流可能持有原生编码缓冲，失败时也必须释放。
            image?.Dispose();
            throw new InvalidOperationException("The graphics service returned no image data.");
        }

        if (cancellationToken.IsCancellationRequested)
        {
            await image.DisposeAsync();
            cancellationToken.ThrowIfCancellationRequested();
        }

        return image;
    }
}
