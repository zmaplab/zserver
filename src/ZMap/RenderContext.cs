using System.Threading;

namespace ZMap;

/// <summary>
/// 一次图片渲染调用的请求级上下文，包含请求独占的图形目标、视口、坐标系、缩放和取消信号。
/// 该对象不能跨请求复用；读取会话、临时缓冲和输出流由本次渲染流程显式创建和释放。
/// </summary>
/// <remarks>
/// 上下文不依赖 <c>IServiceProvider</c> 或 <c>HttpContext</c>，Grain、后台任务和 HTTP 入口
/// 均通过显式参数构造。公开构造函数不拥有 <see cref="GraphicsService"/>，调用方仍负责释放；
/// <see cref="Map"/> 内部使用拥有目标的构造函数并在渲染结束后释放。
/// </remarks>
public sealed class RenderContext : IDisposable
{
    private readonly bool _ownsGraphicsService;
    private int _disposed;

    /// <summary>创建一个不接管图形目标所有权的请求上下文。</summary>
    /// <param name="graphicsService">本次请求独占的图形目标，不能为 null。</param>
    /// <param name="viewport">输出视口，Extent 必须有效。</param>
    /// <param name="srid">输出坐标系 EPSG 编号。</param>
    /// <param name="zoom">本次请求的缩放级别或比例尺。</param>
    /// <param name="cancellationToken">请求取消信号；由入口显式传入，不能依赖 HttpContext 隐式读取。</param>
    /// <exception cref="ArgumentNullException">graphicsService 或 viewport 为 null。</exception>
    public RenderContext(IGraphicsService graphicsService, Viewport viewport, int srid, Zoom zoom,
        CancellationToken cancellationToken = default)
        : this(graphicsService, viewport, srid, zoom, cancellationToken, ownsGraphicsService: false)
    {
    }

    internal RenderContext(IGraphicsService graphicsService, Viewport viewport, int srid, Zoom zoom,
        CancellationToken cancellationToken, bool ownsGraphicsService)
    {
        GraphicsService = graphicsService ?? throw new ArgumentNullException(nameof(graphicsService));
        Viewport = viewport ?? throw new ArgumentNullException(nameof(viewport));
        Srid = srid;
        Zoom = zoom;
        CancellationToken = cancellationToken;
        _ownsGraphicsService = ownsGraphicsService;
    }

    /// <summary>本次请求独占的图形目标；同一目标不得被并发渲染共享。</summary>
    public IGraphicsService GraphicsService { get; }

    /// <summary>输出视口和尺寸。</summary>
    public Viewport Viewport { get; }

    /// <summary>输出坐标系 EPSG 编号。</summary>
    public int Srid { get; }

    /// <summary>本次请求的缩放级别或比例尺。</summary>
    public Zoom Zoom { get; }

    /// <summary>请求取消信号，读取、绘制、编码和输出阶段共享。</summary>
    public CancellationToken CancellationToken { get; }

    /// <summary>在渲染阶段检查取消并抛出 <see cref="OperationCanceledException"/>。</summary>
    /// <exception cref="OperationCanceledException">请求已取消。</exception>
    public void ThrowIfCancellationRequested() => CancellationToken.ThrowIfCancellationRequested();

    /// <summary>仅在上下文拥有图形目标时释放它；成功返回的输出流所有权不随上下文释放。</summary>
    public void Dispose()
    {
        if (!_ownsGraphicsService || Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        GraphicsService.Dispose();
    }
}
