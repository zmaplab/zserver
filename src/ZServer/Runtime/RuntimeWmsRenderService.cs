using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text;
using System.Xml.Linq;
using Microsoft.Extensions.Logging;
using ZMap;
using ZMap.Infrastructure;
using ZMap.Ogc;
using ZMap.Ogc.Wms;
using ZMap.Permission;
using ZMap.Runtime;
using ZServer.Rendering;

namespace ZServer.Runtime;

/// <summary>
/// WMS GetMap 到 RuntimeSnapshot/RenderService 的过渡入口。
/// </summary>
public sealed class RuntimeWmsRenderService
{
    private readonly RuntimeSnapshots _snapshots;
    private readonly RenderService _renderService;
    private readonly IPermissionService _permissionService;
    private readonly ILogger<RuntimeWmsRenderService> _logger;

    /// <summary>创建运行时 WMS 渲染入口。</summary>
    /// <param name="snapshots">运行时快照管理器；不得为 null。</param>
    /// <param name="renderService">图像渲染服务；不得为 null。</param>
    /// <param name="permissionService">请求授权服务；不得为 null。</param>
    /// <param name="logger">用于记录渲染失败的日志器，可为空。</param>
    /// <exception cref="ArgumentNullException">必要依赖为 null。</exception>
    public RuntimeWmsRenderService(RuntimeSnapshots snapshots, RenderService renderService,
        IPermissionService permissionService, ILogger<RuntimeWmsRenderService> logger = null)
    {
        _snapshots = snapshots ?? throw new ArgumentNullException(nameof(snapshots));
        _renderService = renderService ?? throw new ArgumentNullException(nameof(renderService));
        _permissionService = permissionService ?? throw new ArgumentNullException(nameof(permissionService));
        _logger = logger;
    }

    /// <summary>判断新运行时路径是否已有可用快照。</summary>
    public bool IsReady => _snapshots.IsReady;

    /// <summary>生成 Runtime 图层、授权结果和后端格式对应的 WMS 能力文档。</summary>
    public async Task<MapResult> GetCapabilitiesAsync(string version,
        IDictionary<string, object> arguments, CancellationToken cancellationToken = default)
    {
        using var lease = _snapshots.Acquire();
        var visible = new List<RuntimeLayer>();
        foreach (var layer in lease.Snapshot.Layers.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (layer.Enabled && layer.IsPublishedFor(ServiceType.WMS) &&
                RuntimeStyleCompatibility.IsApplicable(layer, layer.DefaultStyleSheet) &&
                await _permissionService.EnforceAsync("read", layer.AuthorizationResourceId, PolicyEffect.Allow))
            {
                visible.Add(layer);
            }
        }
        var visibleGroups = new List<XElement>();
        foreach (var group in lease.Snapshot.Groups.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!group.Enabled || !group.IsPublishedFor(ServiceType.WMS) || group.Layers.IsDefaultOrEmpty ||
                lease.Snapshot.Layers.Values.Any(layer => layer.Name == group.RequestName) ||
                !await _permissionService.EnforceAsync("read", group.RequestName, PolicyEffect.Allow))
                continue;
            var commonSrid = group.Layers[0].SourceInfo.Srid;
            if (!commonSrid.HasValue || group.Layers.Any(layer =>
                    !layer.Enabled || !layer.IsPublishedFor(ServiceType.WMS) || layer.SourceInfo.Srid != commonSrid ||
                    !RuntimeStyleCompatibility.IsApplicable(layer, layer.DefaultStyleSheet)))
                continue;
            var authorized = true;
            foreach (var member in group.Layers)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (await _permissionService.EnforceAsync("read", member.AuthorizationResourceId, PolicyEffect.Allow))
                    continue;
                authorized = false;
                break;
            }
            if (authorized) visibleGroups.Add(CreateWmsGroupElement(group, commonSrid.Value));
        }

        var xlink = XNamespace.Get("http://www.w3.org/1999/xlink");
        var serviceUrl = arguments != null && arguments.TryGetValue("ServiceUrl", out var value) &&
                         value is string url && !string.IsNullOrWhiteSpace(url) ? url : "/wms";
        var document = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement("WMT_MS_Capabilities",
                new XAttribute("version", "1.1.1"),
                new XAttribute(XNamespace.Xmlns + "xlink", xlink),
                new XElement("Service",
                    new XElement("Name", "OGC:WMS"),
                    new XElement("Title", "ZServer"),
                    new XElement("OnlineResource", new XAttribute(xlink + "type", "simple"),
                        new XAttribute(xlink + "href", serviceUrl))),
                new XElement("Capability",
                    new XElement("Request",
                        new XElement("GetCapabilities",
                            new XElement("Format", "application/vnd.ogc.wms_xml")),
                        new XElement("GetMap",
                            _renderService.Capabilities.AdvertisedFormats.Select(x =>
                                new XElement("Format", x))),
                        new XElement("GetFeatureInfo", new XElement("Format", "application/json"))),
                    new XElement("Exception", new XElement("Format", "application/vnd.ogc.se_xml")),
                    new XElement("Layer",
                        new XElement("Title", "ZServer"),
                        visible.Select(layer => CreateWmsLayerElement(layer,
                            RuntimeLayerQueryService.AdvertisedLayerName(lease.Snapshot, layer))),
                        visibleGroups))));
        var bytes = Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
                                           document.ToString());
        return new MapResult(new MemoryStream(bytes), null, null);
    }

    /// <summary>
    /// 解析 WMS 参数、选择 RuntimeLayer 并调用 RenderService。
    /// </summary>
    public async Task<MapResult> GetMapAsync(string layers, string styles, string srs, string bbox,
        int width, int height, string format, bool transparent, string bgColor, string formatOptions, string zFilter,
        IDictionary<string, object> arguments, CancellationToken cancellationToken = default)
    {
        try
        {
            return await GetMapCoreAsync(layers, styles, srs, bbox, width, height, format, transparent,
                bgColor, formatOptions, zFilter, arguments, cancellationToken);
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

    // 参数校验、授权和渲染共享同一快照租约，失败由协议入口统一转换。
    private async Task<MapResult> GetMapCoreAsync(string layers, string styles, string srs, string bbox,
        int width, int height, string format, bool transparent, string bgColor, string formatOptions, string zFilter,
        IDictionary<string, object> arguments, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var validation = ParameterValidator.VerifyAndBuildWmsGetMapArguments(
            layers, srs, bbox, width, height, format, styles, zFilter);
        if (!string.IsNullOrEmpty(validation.Code))
        {
            return new MapResult(Stream.Null, validation.Code, validation.Message);
        }
        if (!ImageFormats.TryNormalize(format, out var mediaType) ||
            !_renderService.Capabilities.SupportsFormat(mediaType) ||
            transparent && !_renderService.Capabilities.SupportsTransparentBackground(mediaType))
            return new MapResult(Stream.Null, "InvalidFormat", "The requested output format is not supported.");

        using var lease = _snapshots.Acquire();
        var parameters = validation.Parameters;
        var targets = new List<string>();
        foreach (var target in parameters.Layers)
        {
            targets.Add(string.IsNullOrWhiteSpace(target.ResourceGroup)
                ? target.Layer
                : target.ResourceGroup + ":" + target.Layer);
        }

        var query = new RuntimeLayerQueryService(lease.Snapshot,
            async (kind, resource) => await _permissionService.EnforceAsync(
                "read", resource, PolicyEffect.Allow));
        ImmutableArray<RuntimeLayerSelection> requestSelections;
        try
        {
            var requests = targets.Select((target, index) => new RuntimeLayerTarget(target,
                parameters.Styles.ElementAtOrDefault(index), parameters.Filters.ElementAtOrDefault(index))).ToArray();
            requestSelections = (await query.SelectTargetsAsync(requests, ServiceType.WMS)).Selections;
        }
        catch (RuntimeSelectionException exception)
        {
            return new MapResult(Stream.Null, exception.Code, exception.Message);
        }

        if (requestSelections.Length == 0)
        {
            return new MapResult(Stream.Null, "LayerNotDefined", "No authorized layers were selected.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        double scale;
        try
        {
            scale = WmsScale.Resolve(arguments, parameters.Envelope, parameters.SRID, width, height,
                Utility.GetDpi(formatOptions));
        }
        catch (ArgumentException)
        {
            return new MapResult(Stream.Null, "InternalError", "The request could not be completed.");
        }
        if (!double.IsFinite(scale) || scale <= 0)
            return new MapResult(Stream.Null, "InternalError", "The request could not be completed.");
        var request = new RenderRequest(
            requestSelections,
            lease.Snapshot.Version,
            new Viewport
            {
                Extent = parameters.Envelope,
                Width = width,
                Height = height,
                Transparent = transparent,
                BackgroundColor = bgColor,
                Bordered = arguments != null &&
                           arguments.TryGetValue("Bordered", out var bordered) &&
                           bordered is true
            },
            parameters.SRID,
            new Zoom(scale, ZoomUnits.Scale),
            mediaType,
            transparent,
            bgColor,
            1,
            ImmutableDictionary<string, object>.Empty,
            cancellationToken);
        var stream = await _renderService.RenderAsync(request);
        return new MapResult(stream, null, null, null, mediaType);
    }

    private static XElement CreateWmsLayerElement(RuntimeLayer layer, string requestName)
    {
        var element = new XElement("Layer",
            new XAttribute("queryable", layer.Queryable ? "1" : "0"),
            new XElement("Name", requestName),
            new XElement("Title", layer.Name));
        if (layer.SourceInfo.Srid is { } srid)
        {
            element.Add(new XElement("SRS", $"EPSG:{srid}"));
        }

        foreach (var style in layer.AvailableStyles)
        {
            if (!RuntimeStyleCompatibility.IsApplicable(layer, style)) continue;
            element.Add(new XElement("Style",
                new XElement("Name", style.Id),
                new XElement("Title", style.Name ?? style.Id)));
        }

        return element;
    }

    private static XElement CreateWmsGroupElement(RuntimeLayerGroup group, int srid)
    {
        return new XElement("Layer",
            new XAttribute("queryable", group.Queryable ? "1" : "0"),
            new XElement("Name", group.RequestName),
            new XElement("Title", group.Name),
            new XElement("SRS", $"EPSG:{srid}"),
            group.Layers.SelectMany(layer => layer.AvailableStyles.Where(style =>
                    RuntimeStyleCompatibility.IsApplicable(layer, style)))
                .Select(style => style.Id).Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.Ordinal)
                .Select(id => new XElement("Style", new XElement("Name", id), new XElement("Title", id))),
            group.Layers.Select(layer => CreateWmsLayerElement(layer, layer.Name)));
    }
}
