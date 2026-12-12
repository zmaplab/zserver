using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text;
using System.Xml.Linq;
using ZMap;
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

    /// <summary>创建运行时 WMS 渲染入口。</summary>
    public RuntimeWmsRenderService(RuntimeSnapshots snapshots, RenderService renderService,
        IPermissionService permissionService)
    {
        _snapshots = snapshots ?? throw new ArgumentNullException(nameof(snapshots));
        _renderService = renderService ?? throw new ArgumentNullException(nameof(renderService));
        _permissionService = permissionService ?? throw new ArgumentNullException(nameof(permissionService));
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
                await _permissionService.EnforceAsync("read", layer.Name, PolicyEffect.Allow))
            {
                visible.Add(layer);
            }
        }

        var xlink = XNamespace.Get("http://www.w3.org/1999/xlink");
        var document = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement("WMT_MS_Capabilities",
                new XAttribute("version", "1.1.1"),
                new XAttribute(XNamespace.Xmlns + "xlink", xlink),
                new XElement("Service",
                    new XElement("Name", "OGC:WMS"),
                    new XElement("Title", "ZServer")),
                new XElement("Capability",
                    new XElement("Request",
                        new XElement("GetCapabilities",
                            new XElement("Format", "application/vnd.ogc.wms_xml")),
                        new XElement("GetMap",
                            _renderService.Capabilities.AdvertisedFormats.Select(x =>
                                new XElement("Format", x))),
                        new XElement("GetFeatureInfo", new XElement("Format", "application/json"))),
                    new XElement("Layer",
                        new XElement("Title", "ZServer"),
                        visible.Select(CreateWmsLayerElement)))));
        var bytes = Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
                                           document.ToString());
        return new MapResult(new MemoryStream(bytes), null, null);
    }

    /// <summary>
    /// 解析 WMS 参数、选择 RuntimeLayer 并调用 RenderService。
    /// </summary>
    public async Task<MapResult> GetMapAsync(string layers, string styles, string srs, string bbox,
        int width, int height, string format, bool transparent, string bgColor, string zFilter,
        IDictionary<string, object> arguments, CancellationToken cancellationToken = default)
    {
        var validation = ParameterValidator.VerifyAndBuildWmsGetMapArguments(
            layers, srs, bbox, width, height, format, styles, zFilter);
        if (!string.IsNullOrEmpty(validation.Code))
        {
            return new MapResult(Stream.Null, validation.Code, validation.Message);
        }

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
        var selected = new List<RuntimeLayerSelection>();
        for (var i = 0; i < targets.Count; i++)
        {
            var style = parameters.Styles.ElementAtOrDefault(i);
            var filter = parameters.Filters.ElementAtOrDefault(i);
            var selection = await query.SelectAsync(
                [targets[i]],
                ServiceType.WMS,
                style,
                filter);
            selected.AddRange(selection.Selections);
        }

        var requestSelections = selected.ToImmutableArray();
        if (requestSelections.Length == 0)
        {
            return new MapResult(Stream.Null, "LayerNotDefined", "No authorized layers were selected.");
        }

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
            new Zoom(1, ZoomUnits.Scale),
            format,
            transparent,
            bgColor,
            1,
            ImmutableDictionary<string, object>.Empty,
            cancellationToken);
        var stream = await _renderService.RenderAsync(request);
        return new MapResult(stream, null, null, null, format);
    }

    private static XElement CreateWmsLayerElement(RuntimeLayer layer)
    {
        var element = new XElement("Layer",
            new XAttribute("queryable", layer.Queryable ? "1" : "0"),
            new XElement("Name", layer.RequestName),
            new XElement("Title", layer.Name));
        if (layer.SourceInfo.Srid is { } srid)
        {
            element.Add(new XElement("SRS", $"EPSG:{srid}"));
        }

        foreach (var style in layer.AvailableStyles)
        {
            element.Add(new XElement("Style",
                new XElement("Name", style.Id),
                new XElement("Title", style.Name ?? style.Id)));
        }

        return element;
    }
}
