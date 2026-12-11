using System.Net.Http;
using System.Threading;

namespace ZMap;

/// <summary>
/// 图层
/// </summary>
public partial class Layer : IVisibleLimit
{
    private static readonly Lazy<ILogger> Logger = new(Log.CreateLogger<Layer>());
    private readonly List<StyleSheet> _alternativeStyles = [];
    private List<StyleSheet> _configuredStyles;
    private string _configuredDefaultStyleId;
    private StyleSheet _requestStyleSheet;

    /// <summary>
    /// 图层名称
    /// </summary>
    public string Name { get; set; }

    /// <summary>
    /// 资源组标识
    /// </summary>
    public string ResourceId { get; set; }

    /// <summary>
    /// 资源组
    /// </summary>
    public ResourceGroup ResourceGroup { get; set; }

    /// <summary>
    /// 最小可视缩放
    /// </summary>
    public double MinZoom { get; set; }

    /// <summary>
    /// 最大可视缩放
    /// </summary>
    public double MaxZoom { get; set; }

    /// <summary>
    /// 缩放单位
    /// </summary>
    public ZoomUnits ZoomUnit { get; set; }

    /// <summary>
    /// 样式
    /// </summary>
    public List<StyleGroup> StyleGroups { get; set; }

    /// <summary>本次请求选中的样式表；为空时使用发布默认样式。</summary>
    public StyleSheet RequestStyleSheet => _requestStyleSheet;

    /// <summary>由既有样式组按顺序组成的默认样式表。</summary>
    public StyleSheet DefaultStyleSheet => _requestStyleSheet
        ?? _configuredStyles?.First(x => x.Id == _configuredDefaultStyleId)
        ?? new StyleSheet(StyleGroups.Cast<object>(), DefaultStyleSheetId, Name);

    /// <summary>旧样式组组合后的默认发布标识。</summary>
    public string DefaultStyleSheetId => _configuredDefaultStyleId ?? $"{Name}-default";

    /// <summary>按发布顺序列出默认样式和显式添加的备选样式。</summary>
    public IReadOnlyList<StyleSheet> AvailableStyles => _configuredStyles != null
        ? _configuredStyles.AsReadOnly() : [DefaultStyleSheet, .. _alternativeStyles];

    /// <summary>按引用顺序发布显式样式，并指定其中唯一的默认项。</summary>
    /// <param name="styles">按发布顺序排列的样式表。</param>
    /// <param name="defaultId">必须出现在列表中的默认样式标识。</param>
    /// <exception cref="ArgumentException">样式为空、标识重复或默认项不存在。</exception>
    public void ConfigureStyles(IEnumerable<StyleSheet> styles, string defaultId)
    {
        ArgumentNullException.ThrowIfNull(styles);
        var items = styles.ToList();
        if (items.Count == 0 || items.Any(x => x == null || string.IsNullOrWhiteSpace(x.Id)) ||
            items.Select(x => x.Id).Distinct(StringComparer.Ordinal).Count() != items.Count ||
            !items.Any(x => string.Equals(x.Id, defaultId, StringComparison.Ordinal)))
            throw new ArgumentException("Published styles require unique IDs and a published default.");
        _configuredStyles = items;
        _configuredDefaultStyleId = defaultId;
        StyleGroups = items.First(x => x.Id == defaultId).Rules.Select(x => x.ToLegacy()).ToList();
        _alternativeStyles.Clear();
    }

    /// <summary>发布一个具有独立标识的备选样式表。</summary>
    /// <param name="styleSheet">样式表，其标识必须非空且在图层内唯一。</param>
    /// <exception cref="ArgumentNullException">样式表为 null。</exception>
    /// <exception cref="ArgumentException">标识为空或与已发布的样式重复。</exception>
    public void PublishStyle(StyleSheet styleSheet)
    {
        ArgumentNullException.ThrowIfNull(styleSheet);
        if (string.IsNullOrWhiteSpace(styleSheet.Id) ||
            AvailableStyles.Any(x => string.Equals(x.Id, styleSheet.Id, StringComparison.Ordinal)))
            throw new ArgumentException("Style sheet ID must be non-empty and unique within the layer.", nameof(styleSheet));
        if (_configuredStyles != null)
            _configuredStyles.Add(styleSheet);
        else
            _alternativeStyles.Add(styleSheet);
    }

    /// <summary>
    /// 是否启用
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// 显示范围(一般由数据源覆盖范围决定)
    /// </summary>
    public Envelope Envelope { get; set; }

    /// <summary>
    /// 栅格缓冲
    /// </summary>
    public List<GridBuffer> Buffers { get; set; }

    /// <summary>
    /// 数据源
    /// </summary>
    public ISource Source { get; set; }

    /// <summary>
    /// 空间标识符
    /// </summary>
    public int Srid => Source.Srid;

    /// <summary>
    /// 投影
    /// </summary>
    public CoordinateSystem CoordinateSystem => Source.CoordinateSystem;

    /// <summary>
    /// 
    /// </summary>
    public HashSet<ServiceType> Services { get; set; }

    /// <summary>
    /// 过滤条件
    /// </summary>
    public string Filter { get; set; }

    /// <summary>
    /// HttpClient 工厂
    /// </summary>
    public IHttpClientFactory HttpClientFactory { get; set; }

    public Layer(ResourceGroup resourceGroup, HashSet<ServiceType> services, string name,
        ISource source, List<StyleGroup> styleGroups,
        Envelope envelope = null, bool enabled = true)
    {
        if (string.IsNullOrEmpty(name))
        {
            throw new ArgumentNullException(nameof(name), "图层名称不能为空");
        }

        Name = name;
        Enabled = enabled;
        ResourceGroup = resourceGroup;
        ResourceId = resourceGroup?.Id ?? Name;
        Services = services;
        Source = source ?? throw new ArgumentNullException(nameof(source), "图层数据源不能为空");
        // 若用户未指定显示范围， 则使用数据源的范围
        // 注意： 用户可能会配错坐标系， 图层的坐标系和数据源的坐标系必须一致
        Envelope = envelope ?? source.Envelope;
        StyleGroups = styleGroups ?? [];
    }

    public void SetStyle(StyleGroup styleGroup)
    {
        ArgumentNullException.ThrowIfNull(styleGroup);
        _configuredStyles = null;
        _configuredDefaultStyleId = null;
        _requestStyleSheet = null;
        _alternativeStyles.Clear();
        StyleGroups = [styleGroup];
    }

    /// <summary>在当前请求副本上选择已发布样式，不修改共享发布对象。</summary>
    /// <param name="styleSheet">已发布样式表；须非空且属于本图层发布列表。</param>
    /// <exception cref="ArgumentNullException">样式表为空。</exception>
    /// <exception cref="ArgumentException">样式未在本图层发布。</exception>
    public void SelectStyleSheet(StyleSheet styleSheet)
    {
        ArgumentNullException.ThrowIfNull(styleSheet);
        if (string.IsNullOrWhiteSpace(styleSheet.Id) ||
            !AvailableStyles.Any(x => string.Equals(x.Id, styleSheet.Id, StringComparison.Ordinal)))
            throw new ArgumentException("The style sheet is not published by this layer.", nameof(styleSheet));
        _requestStyleSheet = styleSheet;
        // 可见性预检与按需配置的瓦片/栅格路径读取 StyleGroups，因此同步到本次请求副本。
        StyleGroups = styleSheet.Rules.Select(x => x.ToLegacy()).ToList();
    }

    public Task LoadAsync()
    {
        return LoadAsync(CancellationToken.None);
    }

    /// <summary>加载数据源，并把请求取消信号传递给支持取消的驱动。</summary>
    /// <param name="cancellationToken">请求取消信号。</param>
    /// <returns>加载任务。</returns>
    /// <exception cref="OperationCanceledException">请求已取消。</exception>
    public Task LoadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Source is IRemoteHttpSource remoteHttpSource)
            remoteHttpSource.HttpClientFactory = HttpClientFactory;
        return Source.LoadAsync(cancellationToken);
    }

    /// <summary>在请求级上下文中渲染本图层。</summary>
    /// <param name="context">请求独占的图形目标、视口、缩放和取消信号，不能为 null。</param>
    /// <returns>渲染任务；取消或异常时由调用方释放上下文资源。</returns>
    /// <exception cref="ArgumentNullException">context 为 null。</exception>
    /// <exception cref="OperationCanceledException">请求已取消。</exception>
    public async Task RenderAsync(RenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var graphicsService = context.GraphicsService;
        var viewport = context.Viewport;
        var viewportSrid = context.Srid;
        var zoom = context.Zoom;
        var cancellationToken = context.CancellationToken;
        cancellationToken.ThrowIfCancellationRequested();

        // 图层未启用或者不在显示级别
        if (!Enabled || !this.IsVisible(zoom))
        {
            return;
        }

        // 数据源为空: 在构造中检测了
        // 没有样式: 在构造中检测了
        // 所有的样式都不可显示，则不需要渲染，提前退出，避免数据查询开销
        if (StyleGroups.Count > 0 && !StyleGroups.Any(x => x.IsVisible(zoom)))
        {
            return;
        }

        // 由前端的 SRID 的 extent 转换成数据源的 extent
        // 先转换成数据源的 SRID 数据， 才能做相交判断是否超出数据范围
        var viewportCoordinateSystem = CoordinateReferenceSystem.Get(viewportSrid);
        if (viewportCoordinateSystem == null)
        {
            throw new ArgumentException($"不支持的坐标系: {viewportSrid}");
        }

        var sourceCoordinateSystem = CoordinateSystem ?? CoordinateReferenceSystem.Get(Srid);
        if (sourceCoordinateSystem == null)
        {
            throw new ArgumentException($"不支持的坐标系: {Srid}");
        }

        var viewportExtent = viewport.Extent;
        // 将视窗的范围转换成数据源的范围
        var dataSourceExtent = viewportExtent.Transform(viewportCoordinateSystem, sourceCoordinateSystem);

        // 不在当前图层的范围内，不需要渲染
        if (Envelope != null && !Envelope.Intersects(dataSourceExtent))
        {
            return;
        }

        // if (EnvironmentVariables.EnableSensitiveDataLogging)
        // {
        //     if (srid != Srid)
        //     {
        //         Log.Logger.LogInformation(
        //             $"From viewport extent {viewport.Extent.MinX},{viewport.Extent.MinY},{viewport.Extent.MaxX},{viewport.Extent.MaxY} {srid} to {extent.MinX},{extent.MinY},{extent.MaxX},{extent.MaxY} {Srid}");
        //     }
        // }

        var environments = new Dictionary<string, dynamic>
        {
            { Defaults.WmsScaleKey, zoom.Value }
        };

        if (Source is IRemoteHttpSource remoteHttpSource)
        {
            remoteHttpSource.HttpClientFactory = HttpClientFactory;
        }

        switch (Source)
        {
            case IVectorSource vectorSource:
            {
                await RenderAsync(context, vectorSource, viewportExtent, viewportSrid, dataSourceExtent, environments);
                break;
            }
            case ITiledSource tiledSource:
            {
                await RenderAsync(context, tiledSource, viewportExtent, viewportSrid, dataSourceExtent);
                break;
            }
            case IRasterSource rasterSource:
            {
                await RenderAsync(context, rasterSource, dataSourceExtent);
                break;
            }
        }
    }

    /// <summary>使用指定图形目标渲染本图层；图形目标仍由调用方释放。</summary>
    /// <param name="graphicsService">请求独占的图形目标。</param>
    /// <param name="viewport">输出视口。</param>
    /// <param name="viewportSrid">输出坐标系 EPSG 编号。</param>
    /// <param name="zoom">缩放级别或比例尺。</param>
    /// <param name="cancellationToken">请求取消信号。</param>
    /// <returns>渲染任务。</returns>
    /// <exception cref="OperationCanceledException">请求已取消。</exception>
    public Task RenderAsync(IGraphicsService graphicsService, Viewport viewport, int viewportSrid, Zoom zoom,
        CancellationToken cancellationToken)
    {
        // 兼容入口：不接管调用方图形目标的所有权，但把取消信号传给读取和绘制。
        var context = new RenderContext(graphicsService, viewport, viewportSrid, zoom, cancellationToken);
        return RenderAsync(context);
    }

    /// <summary>使用指定图形目标渲染本图层；图形目标仍由调用方释放。</summary>
    /// <param name="graphicsService">请求独占的图形目标。</param>
    /// <param name="viewport">输出视口。</param>
    /// <param name="viewportSrid">输出坐标系 EPSG 编号。</param>
    /// <param name="zoom">缩放级别或比例尺。</param>
    /// <returns>渲染任务。</returns>
    public Task RenderAsync(IGraphicsService graphicsService, Viewport viewport, int viewportSrid, Zoom zoom)
    {
        // 兼容入口：不接管调用方图形目标的所有权，也不提供取消信号。
        var context = new RenderContext(graphicsService, viewport, viewportSrid, zoom);
        return RenderAsync(context);
    }

    public Layer Clone()
    {
        var styleGroups = new List<StyleGroup>();
        foreach (var styleGroup in StyleGroups)
        {
            styleGroups.Add(styleGroup.Clone());
        }

        var source = Source.Clone();
        try
        {
            var layer = new Layer(ResourceGroup, Services, Name, source, styleGroups, Envelope)
            {
                ResourceId = ResourceId,
                MinZoom = MinZoom,
                MaxZoom = MaxZoom,
                ZoomUnit = ZoomUnit,
                Enabled = Enabled,
                Buffers = Buffers
            };
            foreach (var sheet in _alternativeStyles)
                layer.PublishStyle(new StyleSheet(sheet.Rules.Select(rule => rule.Clone()),
                    sheet.Id, sheet.Name, sheet.Description));
            if (_configuredStyles != null)
                layer.ConfigureStyles(_configuredStyles.Select(sheet => new StyleSheet(
                    sheet.Rules.Select(rule => rule.Clone()), sheet.Id, sheet.Name, sheet.Description)),
                    _configuredDefaultStyleId);
            return layer;
        }
        catch
        {
            ResourceDisposal.DisposeSafely(source);
            throw;
        }
    }

    // public void ClearEnvironments()
    // {
    //     _environments?.Clear();
    // }

    public override string ToString()
    {
        return ResourceGroup == null ? Name : $"{ResourceGroup.Name}:{Name}";
    }
}
