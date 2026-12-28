using System;
using System.Collections.Immutable;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using ZMap;
using ZMap.Engine.Rendering;
using ZMap.Engine.Runtime;
using ZMap.Ogc;

namespace ZServer.Runtime;

/// <summary>处理协议无关的格式校验、快照租约、渲染请求准备和异常转换。</summary>
internal sealed class RuntimeRenderPreparation
{
    private readonly IRuntimeSnapshotManager _snapshots;
    private readonly RenderService _renderService;
    private readonly ILogger _logger;

    /// <summary>创建运行时渲染准备组件。</summary>
    /// <param name="snapshots">运行时快照管理器；不得为 null。</param>
    /// <param name="renderService">图像渲染服务；不得为 null。</param>
    /// <param name="logger">用于记录渲染失败的日志器；可为空。</param>
    /// <exception cref="ArgumentNullException">必要依赖为 null。</exception>
    public RuntimeRenderPreparation(IRuntimeSnapshotManager snapshots, RenderService renderService, ILogger logger)
    {
        _snapshots = snapshots ?? throw new ArgumentNullException(nameof(snapshots));
        _renderService = renderService ?? throw new ArgumentNullException(nameof(renderService));
        _logger = logger;
    }

    /// <summary>当前 RuntimeSnapshot 是否可用于渲染。</summary>
    public bool IsReady => _snapshots.IsReady;

    /// <summary>获取当前快照租约；调用方负责释放。</summary>
    /// <returns>固定版本的快照租约。</returns>
    public RuntimeSnapshotLease AcquireSnapshot() => _snapshots.Acquire();

    /// <summary>验证并规范化请求格式；失败时返回协议错误。</summary>
    /// <param name="format">请求格式。</param>
    /// <param name="requireTransparentBackground">是否要求后端支持透明背景。</param>
    /// <param name="mediaType">成功时为规范化媒体类型，失败时为 null。</param>
    /// <returns>格式不受支持时的协议错误；成功时为 null。</returns>
    public MapResult ResolveFormat(string format, bool requireTransparentBackground, out string mediaType)
    {
        if (!ImageFormats.TryNormalize(format, out mediaType) ||
            !_renderService.Capabilities.SupportsFormat(mediaType) ||
            requireTransparentBackground && !_renderService.Capabilities.SupportsTransparentBackground(mediaType))
        {
            mediaType = null;
            return new MapResult(Stream.Null, "InvalidFormat", "The requested output format is not supported.");
        }

        return null;
    }

    /// <summary>判断图片后端是否支持指定媒体类型的透明背景。</summary>
    /// <param name="mediaType">规范化媒体类型。</param>
    /// <returns>支持透明背景时为 true。</returns>
    public bool SupportsTransparentBackground(string mediaType) =>
        _renderService.Capabilities.SupportsTransparentBackground(mediaType);

    /// <summary>创建绑定到同一个已租用快照的渲染请求。</summary>
    /// <param name="snapshot">本次请求租用的只读快照。</param>
    /// <param name="selections">已授权的图层选择。</param>
    /// <param name="viewport">输出视口。</param>
    /// <param name="srid">请求空间参考。</param>
    /// <param name="zoom">缩放参数。</param>
    /// <param name="mediaType">规范化输出媒体类型。</param>
    /// <param name="transparent">是否需要透明背景。</param>
    /// <param name="backgroundColor">背景色。</param>
    /// <param name="cancellationToken">请求取消信号。</param>
    /// <returns>由协议入口提交给渲染服务的请求。</returns>
    public RenderRequest CreateRenderRequest(
        RuntimeSnapshot snapshot,
        ImmutableArray<RuntimeLayerSelection> selections,
        Viewport viewport,
        int srid,
        Zoom zoom,
        string mediaType,
        bool transparent,
        string backgroundColor,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return new RenderRequest(
            selections,
            snapshot.Version,
            viewport,
            srid,
            zoom,
            mediaType,
            transparent,
            backgroundColor,
            cancellationToken)
        {
            ResourcePolicy = snapshot.StyleResourcePolicy
        };
    }

    /// <summary>执行渲染流程并统一处理取消和渲染异常转换。</summary>
    /// <param name="operation">实际渲染操作。</param>
    /// <param name="cancellationToken">请求取消信号。</param>
    /// <returns>渲染结果或脱敏后的协议错误。</returns>
    public async Task<MapResult> ExecuteAsync(Func<CancellationToken, Task<MapResult>> operation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            return await operation(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return RuntimeRenderFailure.Create(exception, _logger);
        }
    }
}
