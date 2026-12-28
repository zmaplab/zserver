using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using ZMap;
using ZMap.Engine.Capabilities;
using ZMap.Engine.Rendering;
using ZMap.Engine.Runtime;
using ZMap.Infrastructure;
using ZMap.Ogc;
using ZMap.Ogc.Wms;
using ZMap.Permission;
using ZServer.Protocol;

namespace ZServer.Runtime;

/// <summary>
/// WMS GetMap 到 RuntimeSnapshot/RenderService 的过渡入口。
/// </summary>
public sealed class RuntimeWmsRenderService
{
    private readonly RenderService _renderService;
    private readonly RuntimeRenderPreparation _preparation;
    private readonly RuntimePermissionQuery _permissionQuery;
    private readonly RuntimeLayerSelectionExecutor _selectionExecutor;

    /// <summary>创建运行时 WMS 渲染入口。</summary>
    /// <param name="snapshots">运行时快照管理器；不得为 null。</param>
    /// <param name="renderService">图像渲染服务；不得为 null。</param>
    /// <param name="permissionService">请求授权服务；不得为 null。</param>
    /// <param name="logger">用于记录渲染失败的日志器，可为空。</param>
    /// <exception cref="ArgumentNullException">必要依赖为 null。</exception>
    public RuntimeWmsRenderService(IRuntimeSnapshotManager snapshots, RenderService renderService,
        IPermissionService permissionService, ILogger<RuntimeWmsRenderService> logger = null)
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        _renderService = renderService ?? throw new ArgumentNullException(nameof(renderService));
        ArgumentNullException.ThrowIfNull(permissionService);
        _preparation = new RuntimeRenderPreparation(snapshots, renderService, logger);
        _permissionQuery = new RuntimePermissionQuery(permissionService);
        _selectionExecutor = new RuntimeLayerSelectionExecutor(_permissionQuery);
    }

    /// <summary>判断新运行时路径是否已有可用快照。</summary>
    public bool IsReady => _preparation.IsReady;

    /// <summary>生成 Runtime 图层、授权结果和后端格式对应的 WMS 能力文档。</summary>
    /// <param name="version">请求版本。</param>
    /// <param name="arguments">兼容 Orleans 调用的扩展参数。</param>
    /// <param name="cancellationToken">请求取消信号。</param>
    /// <returns>能力文档或协议错误。</returns>
    public Task<MapResult> GetCapabilitiesAsync(string version, IDictionary<string, object> arguments,
        CancellationToken cancellationToken = default)
    {
        return GetCapabilitiesAsync(WmsGrainCompatibility.ToCapabilitiesRequest(version, null, arguments),
            cancellationToken);
    }

    /// <summary>生成 Runtime 图层、授权结果和后端格式对应的 WMS 能力文档。</summary>
    /// <param name="request">强类型能力文档请求。</param>
    /// <param name="cancellationToken">请求取消信号。</param>
    /// <returns>能力文档或协议错误。</returns>
    public async Task<MapResult> GetCapabilitiesAsync(CapabilitiesRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!WmsVersion.TryNormalize(request.Version, out var normalizedVersion))
        {
            return new MapResult(Stream.Null, "InvalidVersion",
                "The requested WMS version is not supported.");
        }

        using var lease = _preparation.AcquireSnapshot();
        var query = _permissionQuery.Create(lease.Snapshot);
        var published = await query.GetPublishedTargetsAsync(ServiceType.WMS,
            cancellationToken: cancellationToken);
        var serviceUrl = !string.IsNullOrWhiteSpace(request.ServiceUrl) ? request.ServiceUrl : "/wms";
        var bytes = WmsCapabilitiesBuilder.Build(lease.Snapshot, published.Layers, published.Groups,
            _renderService.Capabilities.AdvertisedFormats, normalizedVersion, serviceUrl);
        return new MapResult(new MemoryStream(bytes), null, null);
    }

    /// <summary>
    /// 解析 WMS 参数、选择 RuntimeLayer 并调用 RenderService。
    /// </summary>
    public Task<MapResult> GetMapAsync(string layers, string styles, string srs, string bbox,
        int width, int height, string format, bool transparent, string bgColor, string formatOptions, string zFilter,
        IDictionary<string, object> arguments, CancellationToken cancellationToken = default)
    {
        return GetMapAsync(WmsGrainCompatibility.ToGetMapRequest(layers, styles, srs, bbox, width, height,
            format, transparent, bgColor, 0, formatOptions, zFilter, arguments), cancellationToken);
    }

    /// <summary>解析强类型 GetMap 请求、选择 RuntimeLayer 并调用 RenderService。</summary>
    /// <param name="request">强类型 GetMap 请求。</param>
    /// <param name="cancellationToken">请求取消信号。</param>
    /// <returns>编码流或协议错误。</returns>
    public async Task<MapResult> GetMapAsync(WmsGetMapRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await _preparation.ExecuteAsync(token => GetMapCoreAsync(request, token), cancellationToken);
    }

    // 参数校验、授权和渲染共享同一快照租约，失败由协议入口统一转换。
    private async Task<MapResult> GetMapCoreAsync(WmsGetMapRequest request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var validation = ParameterValidator.VerifyAndBuildWmsGetMapArguments(
            request.Layers, request.Srs, request.BoundingBox, request.Width, request.Height,
            request.Format, request.Styles, request.Filter, request.Version);
        if (!string.IsNullOrEmpty(validation.Code))
        {
            return new MapResult(Stream.Null, validation.Code, validation.Message);
        }

        var formatError = _preparation.ResolveFormat(request.Format, request.Transparent, out var mediaType);
        if (formatError != null)
        {
            return formatError;
        }

        using var lease = _preparation.AcquireSnapshot();
        var parameters = validation.Parameters;
        var targets = parameters.Layers.Select(target => string.IsNullOrWhiteSpace(target.ResourceGroup)
            ? target.Layer
            : target.ResourceGroup + ":" + target.Layer).ToList();
        var selected = await _selectionExecutor.ExecuteAsync(lease.Snapshot, targets,
            parameters.Styles, parameters.Filters, ServiceType.WMS, requireSelections: true,
            cancellationToken: cancellationToken);
        if (!selected.IsSuccess)
        {
            return selected.ToErrorResult();
        }

        cancellationToken.ThrowIfCancellationRequested();
        double scale;
        try
        {
            scale = WmsScale.Resolve(request.ScaleDenominator, parameters.Envelope, parameters.SRID,
                request.Width, request.Height, Utility.GetDpi(request.FormatOptions));
        }
        catch (ArgumentException)
        {
            return new MapResult(Stream.Null, "InternalError", "The request could not be completed.");
        }

        if (!double.IsFinite(scale) || scale <= 0)
            return new MapResult(Stream.Null, "InternalError", "The request could not be completed.");
        var renderRequest = _preparation.CreateRenderRequest(
            lease.Snapshot,
            selected.Selections,
            new Viewport
            {
                Extent = parameters.Envelope,
                Width = request.Width,
                Height = request.Height,
                Bordered = request.Bordered
            },
            parameters.SRID,
            new Zoom(scale, ZoomUnits.Scale),
            mediaType,
            request.Transparent,
            request.BackgroundColor,
            cancellationToken);
        var stream = await _renderService.RenderAsync(renderRequest);
        return new MapResult(stream, null, null, null, mediaType);
    }
}
