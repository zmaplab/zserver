using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using ZMap.Engine.Runtime;
using ZMap.Ogc.Wms;
using ZMap.Runtime;

namespace ZMap.Engine.Capabilities;

/// <summary>根据已发布的运行时快照和后端能力构建 WMS 能力文档。</summary>
public static class WmsCapabilitiesBuilder
{
    /// <summary>构建 WMS 1.1.1 或 1.3.0 能力文档。</summary>
    /// <param name="snapshot">已发布的运行时快照。</param>
    /// <param name="layers">已按权限和发布规则筛选出的可见图层。</param>
    /// <param name="groups">已按权限和发布规则筛选出的可见图层组。</param>
    /// <param name="formats">图片后端声明的可用格式。</param>
    /// <param name="version">已规范化的 WMS 版本。</param>
    /// <param name="serviceUrl">能力文档中的服务地址。</param>
    /// <returns>UTF-8 编码的能力文档字节。</returns>
    /// <exception cref="ArgumentNullException">必要参数为 null。</exception>
    public static byte[] Build(RuntimeSnapshot snapshot, IReadOnlyList<RuntimeLayer> layers,
        IReadOnlyList<RuntimeLayerGroup> groups, IEnumerable<string> formats, string version, string serviceUrl)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(layers);
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentNullException.ThrowIfNull(formats);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceUrl);

        var wmsNamespace = WmsVersion.Is130(version)
            ? XNamespace.Get("http://www.opengis.net/wms")
            : XNamespace.None;
        XElement Element(string name, params object[] content) =>
            new(wmsNamespace == XNamespace.None ? XName.Get(name) : wmsNamespace + name, content);
        var xlink = XNamespace.Get("http://www.w3.org/1999/xlink");
        var document = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            Element(WmsVersion.Is130(version) ? "WMS_Capabilities" : "WMT_MS_Capabilities",
                new XAttribute("version", version),
                new XAttribute(XNamespace.Xmlns + "xlink", xlink),
                Element("Service",
                    Element("Name", "OGC:WMS"),
                    Element("Title", "ZServer"),
                    Element("OnlineResource", new XAttribute(xlink + "type", "simple"),
                        new XAttribute(xlink + "href", serviceUrl))),
                Element("Capability",
                    Element("Request",
                        Element("GetCapabilities",
                            Element("Format", "application/vnd.ogc.wms_xml")),
                        Element("GetMap",
                            formats.Select(format => Element("Format", format))),
                        Element("GetFeatureInfo", Element("Format", "application/json"))),
                    Element("Exception", Element("Format", "application/vnd.ogc.se_xml")),
                    Element("Layer",
                        Element("Title", "ZServer"),
                        layers.Select(layer => CreateWmsLayerElement(layer,
                            RuntimeLayerQueryService.AdvertisedLayerName(snapshot, layer),
                            wmsNamespace)),
                        groups.Select(group => CreateWmsGroupElement(group,
                            group.Layers[0].SourceInfo.Srid!.Value, wmsNamespace))))));
        if (WmsVersion.Is130(version))
        {
            document.Root.Add(new XAttribute(XNamespace.Xmlns + "xsi",
                "http://www.w3.org/2001/XMLSchema-instance"));
        }

        return Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" + document);
    }

    private static XElement CreateWmsLayerElement(RuntimeLayer layer, string requestName,
        XNamespace wmsNamespace = null)
    {
        var element = new XElement(wmsNamespace == null ? XName.Get("Layer") : wmsNamespace + "Layer",
            new XAttribute("queryable", layer.Queryable ? "1" : "0"),
            new XElement(wmsNamespace == null ? XName.Get("Name") : wmsNamespace + "Name", requestName),
            new XElement(wmsNamespace == null ? XName.Get("Title") : wmsNamespace + "Title", layer.Name));
        if (layer.SourceInfo.Srid is { } srid)
        {
            element.Add(new XElement(wmsNamespace == null ? XName.Get("SRS") : wmsNamespace + "CRS",
                $"EPSG:{srid}"));
        }

        foreach (var style in layer.AvailableStyles)
        {
            if (!RuntimeStyleCompatibility.IsApplicable(layer, style)) continue;
            element.Add(new XElement(wmsNamespace == null ? XName.Get("Style") : wmsNamespace + "Style",
                new XElement(wmsNamespace == null ? XName.Get("Name") : wmsNamespace + "Name", style.Id),
                new XElement(wmsNamespace == null ? XName.Get("Title") : wmsNamespace + "Title",
                    style.Name ?? style.Id)));
        }

        return element;
    }

    private static XElement CreateWmsGroupElement(RuntimeLayerGroup group, int srid,
        XNamespace wmsNamespace = null)
    {
        var layerName = wmsNamespace == null ? XName.Get("Layer") : wmsNamespace + "Layer";
        var name = wmsNamespace == null ? XName.Get("Name") : wmsNamespace + "Name";
        var title = wmsNamespace == null ? XName.Get("Title") : wmsNamespace + "Title";
        var crs = wmsNamespace == null ? XName.Get("SRS") : wmsNamespace + "CRS";
        var style = wmsNamespace == null ? XName.Get("Style") : wmsNamespace + "Style";
        return new XElement(layerName,
            new XAttribute("queryable", "0"),
            new XElement(name, group.RequestName),
            new XElement(title, group.Name),
            new XElement(crs, $"EPSG:{srid}"),
            group.Layers.SelectMany(layer => layer.AvailableStyles.Where(candidate =>
                    RuntimeStyleCompatibility.IsApplicable(layer, candidate)))
                .Select(candidate => candidate.Id).Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.Ordinal)
                .Select(id => new XElement(style, new XElement(name, id), new XElement(title, id))),
            group.Layers.Select(layer => CreateWmsLayerElement(layer, layer.Name, wmsNamespace)));
    }
}
