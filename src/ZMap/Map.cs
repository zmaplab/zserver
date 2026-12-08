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

    public async Task<Map> AddLayers(IEnumerable<Layer> layers)
    {
        foreach (var layer in layers)
        {
            await layer.LoadAsync();
            _layers.Add(layer);
        }

        return this;
    }

    /// <summary>
    /// 获取指定区域的图片
    /// 只传渲染区域，而不使用 tile 的原因是，即便 matrixSet 名称一样，并不能保证是一致的。
    /// </summary>
    /// <param name="viewport">请求的渲染范围与尺寸；Extent 必须有效。</param>
    /// <param name="imageFormat">输出图像格式。</param>
    /// <returns>非空且非零字节的图像流；调用方负责释放。</returns>
    /// <exception cref="ArgumentNullException">viewport 为空。</exception>
    /// <exception cref="ArgumentException">viewport 范围为空或无效。</exception>
    /// <exception cref="InvalidOperationException">未配置图形服务、创建失败或返回空图像。</exception>
    public async Task<Stream> GetImageAsync(Viewport viewport, string imageFormat)
    {
        ArgumentNullException.ThrowIfNull(viewport);
        if (viewport.Extent == null || viewport.Extent.IsNull)
        {
            throw new ArgumentException("A valid viewport extent is required.", nameof(viewport));
        }

        if (_graphicsServiceProvider == null)
        {
            throw new InvalidOperationException("A graphics service provider is required.");
        }

        using var graphicsService =
            _graphicsServiceProvider.Create(viewport.Width, viewport.Height) ??
            throw new InvalidOperationException("The graphics service could not be created.");

        graphicsService.TraceIdentifier = Id;

        // 图层倒序渲染， 才不会被覆盖
        for (var i = _layers.Count - 1; i >= 0; --i)
        {
            var layer = _layers[i];
            await layer.RenderAsync(graphicsService, viewport, _srid, _zoom);
        }

        var image = graphicsService.GetImage(imageFormat, viewport.Bordered);
        if (image == null || ReferenceEquals(image, Stream.Null) || image.CanSeek && image.Length == 0)
        {
            throw new InvalidOperationException("The graphics service returned no image data.");
        }

        return image;
    }
}