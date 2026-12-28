using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using NetTopologySuite.Geometries;
using ZMap.Engine.Runtime;
using ZMap.Infrastructure;
using ZMap.Model;
using ZMap.Runtime;
using ZMap.TileGrid;

namespace ZMap.Engine.Capabilities;

/// <summary>根据已发布的运行时快照和后端能力构建 WMTS 能力文档。</summary>
public static class WmtsCapabilitiesBuilder
{
    /// <summary>使用快照当前发布的只读网格集构建 WMTS 1.0.0 能力文档。</summary>
    /// <param name="snapshot">已发布的运行时快照。</param>
    /// <param name="layers">已按权限和发布规则筛选出的可见图层。</param>
    /// <param name="groups">已按权限和发布规则筛选出的可见图层组。</param>
    /// <param name="formats">图片后端声明的可用格式。</param>
    /// <param name="serviceUrl">能力文档中的服务地址。</param>
    /// <returns>UTF-8 编码的能力文档字节。</returns>
    /// <exception cref="ArgumentNullException">必要参数为 null。</exception>
    public static byte[] Build(RuntimeSnapshot snapshot, IReadOnlyList<RuntimeLayer> layers,
        IReadOnlyList<RuntimeLayerGroup> groups, IReadOnlyList<string> formats, string serviceUrl)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return Build(snapshot, layers, groups, snapshot.GetGridSets(), formats, serviceUrl);
    }

    /// <summary>使用显式网格集构建 WMTS 1.0.0 能力文档。</summary>
    /// <param name="snapshot">已发布的运行时快照。</param>
    /// <param name="layers">已按权限和发布规则筛选出的可见图层。</param>
    /// <param name="groups">已按权限和发布规则筛选出的可见图层组。</param>
    /// <param name="grids">已发布的瓦片矩阵集。</param>
    /// <param name="formats">图片后端声明的可用格式。</param>
    /// <param name="serviceUrl">能力文档中的服务地址。</param>
    /// <returns>UTF-8 编码的能力文档字节。</returns>
    /// <exception cref="ArgumentNullException">必要参数为 null。</exception>
    public static byte[] Build(RuntimeSnapshot snapshot, IReadOnlyList<RuntimeLayer> layers,
        IReadOnlyList<RuntimeLayerGroup> groups, IReadOnlyList<GridSet> grids, IReadOnlyList<string> formats,
        string serviceUrl)
    {
        ArgumentNullException.ThrowIfNull(grids);
        return Build(snapshot, layers, groups,
            grids.Select(grid => new RuntimeGridSet(grid ?? throw new ArgumentNullException(nameof(grids))))
                .ToImmutableArray(), formats, serviceUrl);
    }

    private static byte[] Build(RuntimeSnapshot snapshot, IReadOnlyList<RuntimeLayer> layers,
        IReadOnlyList<RuntimeLayerGroup> groups, IReadOnlyList<RuntimeGridSet> grids, IReadOnlyList<string> formats,
        string serviceUrl)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(layers);
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentNullException.ThrowIfNull(grids);
        ArgumentNullException.ThrowIfNull(formats);
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceUrl);

        var ns = XNamespace.Get("http://www.opengis.net/wmts/1.0");
        var ows = XNamespace.Get("http://www.opengis.net/ows/1.1");
        var xlink = XNamespace.Get("http://www.w3.org/1999/xlink");
        var document = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement(ns + "Capabilities",
                new XAttribute(XNamespace.Xmlns + "ows", ows),
                new XAttribute(XNamespace.Xmlns + "xlink", xlink),
                new XAttribute("version", "1.0.0"),
                new XElement(ows + "ServiceIdentification",
                    new XElement(ows + "Title", "ZServer"),
                    new XElement(ows + "ServiceType", "OGC WMTS"),
                    new XElement(ows + "ServiceTypeVersion", "1.0.0")),
                new XElement(ows + "ServiceProvider",
                    new XElement(ows + "ProviderName", "ZServer"),
                    new XElement(ows + "ProviderSite", new XAttribute(xlink + "href", serviceUrl))),
                new XElement(ows + "OperationsMetadata",
                    CreateOperation(ows, xlink, "GetCapabilities", serviceUrl),
                    CreateOperation(ows, xlink, "GetTile", serviceUrl)),
                new XElement(ns + "Contents",
                    layers.Select(layer => CreateWmtsLayer(ns, ows, layer,
                        RuntimeLayerQueryService.AdvertisedLayerName(snapshot, layer), grids, formats)),
                    groups.Select(group => CreateWmtsGroup(ns, ows, group, grids, formats)),
                    grids.Select(grid => CreateTileMatrixSet(ns, ows, grid)))));
        return Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" + document);
    }

    private static XElement CreateWmtsLayer(XNamespace ns, XNamespace ows, RuntimeLayer layer, string requestName,
        IReadOnlyList<RuntimeGridSet> grids, IReadOnlyList<string> formats)
    {
        var element = new XElement(ns + "Layer",
            new XElement(ows + "Title", layer.Name));
        AddBoundingBoxes(element, ows, layer.Envelope, layer.SourceInfo.Srid);
        element.Add(new XElement(ows + "Identifier", requestName));
        foreach (var style in layer.AvailableStyles)
        {
            if (!RuntimeStyleCompatibility.IsApplicable(layer, style)) continue;
            element.Add(new XElement(ns + "Style",
                new XAttribute("isDefault", style == layer.DefaultStyleSheet ? "true" : "false"),
                new XElement(ows + "Title", style.Name ?? style.Id),
                new XElement(ows + "Identifier", style.Id)));
        }

        foreach (var format in formats)
        {
            element.Add(new XElement(ns + "Format", format));
        }

        foreach (var grid in grids.Where(x => x.Srid == layer.SourceInfo.Srid))
        {
            element.Add(new XElement(ns + "TileMatrixSetLink",
                new XElement(ns + "TileMatrixSet", grid.Name)));
        }

        return element;
    }

    private static XElement CreateOperation(XNamespace ows, XNamespace xlink, string name, string url) =>
        new(ows + "Operation", new XAttribute("name", name),
            new XElement(ows + "DCP", new XElement(ows + "HTTP",
                new XElement(ows + "Get", new XAttribute(xlink + "href", url)))));

    private static XElement CreateWmtsGroup(XNamespace ns, XNamespace ows, RuntimeLayerGroup group,
        IReadOnlyList<RuntimeGridSet> grids, IReadOnlyList<string> formats)
    {
        var element = new XElement(ns + "Layer",
            new XElement(ows + "Title", group.Name));
        AddBoundingBoxes(element, ows, group.Envelope,
            group.Layers.FirstOrDefault()?.SourceInfo.Srid);
        element.Add(new XElement(ows + "Identifier", group.RequestName));
        var styles = group.Layers.SelectMany(layer => layer.AvailableStyles.Where(style =>
                RuntimeStyleCompatibility.IsApplicable(layer, style)))
            .Select(style => style.Id).Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal).ToArray();
        for (var index = 0; index < styles.Length; index++)
            element.Add(new XElement(ns + "Style", new XAttribute("isDefault", index == 0 ? "true" : "false"),
                new XElement(ows + "Title", styles[index]), new XElement(ows + "Identifier", styles[index])));
        foreach (var format in formats) element.Add(new XElement(ns + "Format", format));
        foreach (var grid in grids.Where(grid => grid.Srid == group.Layers[0].SourceInfo.Srid))
            element.Add(new XElement(ns + "TileMatrixSetLink", new XElement(ns + "TileMatrixSet", grid.Name)));
        return element;
    }

    /// <summary>为 WMTS 图层写入源 CRS 和 WGS84 数据范围。</summary>
    /// <param name="element">待写入的 WMTS 图层元素。</param>
    /// <param name="ows">OWS 命名空间。</param>
    /// <param name="extent">图层或图层组范围。</param>
    /// <param name="srid">范围所属的 EPSG 标识。</param>
    private static void AddBoundingBoxes(XElement element, XNamespace ows, ModelExtent? extent, int? srid)
    {
        if (!extent.HasValue || !extent.Value.IsValid || !srid.HasValue)
        {
            return;
        }

        var source = extent.Value;
        var sourceEnvelope = new Envelope(source.MinX, source.MaxX, source.MinY, source.MaxY);
        element.Add(CreateBoundingBox(ows, sourceEnvelope, $"urn:ogc:def:crs:EPSG::{srid.Value}"));

        try
        {
            var wgs84 = sourceEnvelope.Transform(srid.Value, 4326);
            element.Add(CreateWgs84BoundingBox(ows, wgs84));
        }
        catch (ArgumentException)
        {
            // 未能解析源 CRS 时仍保留源坐标系范围，不能让能力文档整体不可用。
        }
    }

    private static XElement CreateBoundingBox(XNamespace ows, Envelope extent, string crs)
    {
        return new XElement(ows + "BoundingBox",
            new XAttribute("crs", crs),
            new XElement(ows + "LowerCorner", FormatCoordinate(extent.MinX, extent.MinY)),
            new XElement(ows + "UpperCorner", FormatCoordinate(extent.MaxX, extent.MaxY)));
    }

    private static XElement CreateWgs84BoundingBox(XNamespace ows, Envelope extent)
    {
        return new XElement(ows + "WGS84BoundingBox",
            new XElement(ows + "LowerCorner", FormatCoordinate(extent.MinX, extent.MinY)),
            new XElement(ows + "UpperCorner", FormatCoordinate(extent.MaxX, extent.MaxY)));
    }

    private static string FormatCoordinate(double x, double y)
    {
        return $"{x.ToString("R", CultureInfo.InvariantCulture)} " +
               $"{y.ToString("R", CultureInfo.InvariantCulture)}";
    }

    private static XElement CreateTileMatrixSet(XNamespace ns, XNamespace ows, RuntimeGridSet grid)
    {
        var extent = grid.Extent;
        var element = new XElement(ns + "TileMatrixSet",
            new XElement(ows + "Identifier", grid.Name),
            new XElement(ows + "SupportedCRS", $"urn:ogc:def:crs:EPSG::{grid.Srid}"));
        foreach (var matrix in grid.Matrices)
        {
            element.Add(new XElement(ns + "TileMatrix",
                new XElement(ows + "Identifier", matrix.Name),
                new XElement(ns + "ScaleDenominator", matrix.ScaleDenominator.ToString("R",
                    CultureInfo.InvariantCulture)),
                new XElement(ns + "TopLeftCorner",
                    $"{extent.MinX.ToString("R", CultureInfo.InvariantCulture)} " +
                    $"{extent.MaxY.ToString("R", CultureInfo.InvariantCulture)}"),
                new XElement(ns + "TileWidth", grid.TileWidth),
                new XElement(ns + "TileHeight", grid.TileHeight),
                new XElement(ns + "MatrixWidth", matrix.NumTilesWidth),
                new XElement(ns + "MatrixHeight", matrix.NumTilesHeight)));
        }

        return element;
    }
}
