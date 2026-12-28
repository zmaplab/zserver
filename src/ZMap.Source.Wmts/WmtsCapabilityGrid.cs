using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using NetTopologySuite.Geometries;
using ProjNet.CoordinateSystems;
using ZMap.Infrastructure;
using ZMap.Model;
using ZMap.TileGrid;
namespace ZMap.Source.Wmts;

/// <summary>将远端 WMTS 能力文档中指定的图层与矩阵集转换为可定位的源网格。</summary>
internal static class WmtsCapabilityGrid
{
    /// <summary>解析并验证单图层引用的源网格；不支持的矩阵结构显式拒绝。</summary>
    /// <param name="xml">受大小限制的能力文档。</param>
    /// <param name="sourceId">数据源标识，用于错误字段路径。</param>
    /// <param name="layerId">配置的图层标识；为空时仅接受唯一图层。</param>
    /// <param name="matrixSetId">配置的矩阵集标识；为空时仅接受唯一矩阵集。</param>
    /// <param name="styleId">配置的远端样式；为空时不验证样式。</param>
    /// <param name="format">配置的远端格式；为空时不验证格式。</param>
    /// <returns>已验证的网格、坐标系和覆盖范围。</returns>
    /// <exception cref="ModelValidationException">文档无法安全转换成当前网格模型。</exception>
    internal static (GridSet GridSet, CoordinateSystem CoordinateSystem, Envelope Extent) Parse(
        string xml, string sourceId, string layerId, string matrixSetId, string styleId, string format)
    {
        var path = $"sources.{sourceId}";
        XDocument document;
        try
        {
            using var input = new StringReader(xml);
            using var reader = XmlReader.Create(input, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 16 * 1024 * 1024
            });
            document = XDocument.Load(reader);
        }
        catch (XmlException)
        {
            throw Invalid($"{path}.provider", "invalid WMTS capability document.");
        }
        var contents = Child(document.Root, "Contents")
            ?? throw Invalid($"{path}.provider", "WMTS capability contents are missing.");
        var layers = contents.Elements().Where(element => element.Name.LocalName == "Layer").ToArray();
        var layer = Select(layers, layerId, $"{path}.layer");
        if (!string.IsNullOrWhiteSpace(styleId) && !layer.Elements()
                .Where(element => element.Name.LocalName == "Style")
                .Any(element => string.Equals(Text(element, "Identifier"), styleId, StringComparison.Ordinal)))
            throw Invalid($"{path}.style", "the configured style is not advertised by the selected layer.");
        if (!string.IsNullOrWhiteSpace(format) && !layer.Elements()
                .Where(element => element.Name.LocalName == "Format")
                .Any(element => string.Equals(element.Value.Trim(), format, StringComparison.OrdinalIgnoreCase)))
            throw Invalid($"{path}.format", "the configured format is not advertised by the selected layer.");
        var matrices = contents.Elements().Where(element => element.Name.LocalName == "TileMatrixSet").ToArray();
        var matrixSet = Select(matrices, matrixSetId, $"{path}.matrixSet");
        var selectedId = Text(matrixSet, "Identifier");
        var links = layer.Elements().Where(element => element.Name.LocalName == "TileMatrixSetLink" &&
            string.Equals(Text(element, "TileMatrixSet"), selectedId, StringComparison.Ordinal)).ToArray();
        if (links.Length != 1)
            throw Invalid($"{path}.matrixSet", "the configured layer does not link to the selected matrix set.");
        // 当前 GridSet 没有逐级行列限制，忽略该信息会请求矩阵中不属于图层的瓦片。
        if (Child(links[0], "TileMatrixSetLimits") != null)
            throw Invalid($"{path}.matrixSet", "per-matrix tile limits are not supported.");

        var crsText = Text(matrixSet, "SupportedCRS");
        var epsg = ParseEpsg(crsText, $"{path}.matrixSet");
        var crs = CoordinateReferenceSystem.Get(epsg)
            ?? throw Invalid($"{path}.matrixSet", "the matrix coordinate system is unsupported.");
        if (epsg is not (4326 or 3857))
            throw Invalid($"{path}.matrixSet", "only EPSG:4326 and EPSG:3857 source grids are supported.");
        var tileMatrices = matrixSet.Elements().Where(element => element.Name.LocalName == "TileMatrix").ToArray();
        if (tileMatrices.Length == 0) throw Invalid($"{path}.matrixSet", "the matrix set has no matrices.");

        var gridSet = new GridSet
        {
            Name = selectedId, SRID = epsg, YBaseToggle = false, YCoordinateFirst = epsg == 4326,
            PixelSize = GridSetFactory.DefaultPixelSizeMeter,
            MetersPerUnit = epsg == 4326 ? GridSetFactory.Epsg4326ToMeters : GridSetFactory.Epsg3857ToMeters
        };
        var originX = 0d;
        var originY = 0d;
        var maxX = double.NegativeInfinity;
        var minY = double.PositiveInfinity;
        for (var index = 0; index < tileMatrices.Length; index++)
        {
            var matrix = tileMatrices[index];
            var name = Text(matrix, "Identifier");
            if (string.IsNullOrWhiteSpace(name) || name is "." or ".." ||
                name.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not '_' and not '-' and not '.'))
                throw Invalid($"{path}.matrixSet", "a matrix identifier cannot be represented safely.");
            var width = PositiveInt(matrix, "TileWidth", path);
            var height = PositiveInt(matrix, "TileHeight", path);
            var columns = PositiveInt(matrix, "MatrixWidth", path);
            var rows = PositiveInt(matrix, "MatrixHeight", path);
            if (index == 0) { gridSet.TileWidth = width; gridSet.TileHeight = height; }
            if (width != gridSet.TileWidth || height != gridSet.TileHeight)
                throw Invalid($"{path}.matrixSet", "matrices with different tile sizes are not supported.");
            var scale = PositiveDouble(matrix, "ScaleDenominator", path);
            var resolution = scale * gridSet.PixelSize / gridSet.MetersPerUnit;
            var corner = (Text(matrix, "TopLeftCorner") ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            if (corner.Length != 2 || !double.TryParse(corner[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var first) ||
                !double.TryParse(corner[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var second) ||
                !double.IsFinite(first) || !double.IsFinite(second))
                throw Invalid($"{path}.matrixSet", "matrix top-left coordinate is invalid or missing.");
            var x = epsg == 4326 ? second : first;
            var y = epsg == 4326 ? first : second;
            if (index > 0 && (Math.Abs(originX - x) > 1e-8 || Math.Abs(originY - y) > 1e-8))
                throw Invalid($"{path}.matrixSet", "matrices with different origins are not supported.");
            originX = x;
            originY = y;
            maxX = Math.Max(maxX, x + columns * (double)width * resolution);
            minY = Math.Min(minY, y - rows * (double)height * resolution);
            if (!double.IsFinite(maxX) || !double.IsFinite(minY) || !double.IsFinite(resolution) || resolution <= 0)
                throw Invalid($"{path}.matrixSet", "matrix extent or resolution is invalid.");
            try
            {
                gridSet.AppendGrid(new Grid(index)
                {
                    Name = name, Resolution = resolution, ScaleDenominator = scale,
                    NumTilesWidth = columns, NumTilesHeight = rows
                });
            }
            catch (ArgumentException)
            {
                throw Invalid($"{path}.matrixSet", "matrix identifiers and scales must be unique.");
            }
        }
        var extent = new Envelope(originX, maxX, minY, originY);
        gridSet.Extent = extent;
        return (gridSet, crs, extent);
    }

    private static XElement Child(XElement parent, string name) =>
        parent?.Elements().FirstOrDefault(element => element.Name.LocalName == name);

    private static string Text(XElement parent, string name) => Child(parent, name)?.Value.Trim();

    private static XElement Select(XElement[] elements, string identifier, string path)
    {
        var matches = string.IsNullOrWhiteSpace(identifier) ? elements :
            elements.Where(element => string.Equals(Text(element, "Identifier"), identifier, StringComparison.Ordinal)).ToArray();
        if (matches.Length != 1 || string.IsNullOrWhiteSpace(Text(matches[0], "Identifier")))
            throw Invalid(path, "the requested item is missing or ambiguous.");
        return matches[0];
    }

    private static int ParseEpsg(string value, string path)
    {
        if (string.IsNullOrWhiteSpace(value) ||
            !(value.StartsWith("EPSG:", StringComparison.OrdinalIgnoreCase) ||
              value.StartsWith("urn:ogc:def:crs:EPSG:", StringComparison.OrdinalIgnoreCase) ||
              value.StartsWith("http://www.opengis.net/def/crs/EPSG/", StringComparison.OrdinalIgnoreCase) ||
              value.StartsWith("https://www.opengis.net/def/crs/EPSG/", StringComparison.OrdinalIgnoreCase)))
            throw Invalid(path, "matrix CRS must identify an EPSG coordinate system.");
        var index = Math.Max(value.LastIndexOf(':'), value.LastIndexOf('/'));
        if (!int.TryParse(value[(index + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var result))
            throw Invalid(path, "matrix CRS identifier is invalid.");
        return result == 900913 ? 3857 : result;
    }

    private static int PositiveInt(XElement element, string name, string path) =>
        int.TryParse(Text(element, name), NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0
            ? value : throw Invalid($"{path}.matrixSet", $"matrix {name} must be a positive integer.");

    private static double PositiveDouble(XElement element, string name, string path) =>
        double.TryParse(Text(element, name), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) &&
        double.IsFinite(value) && value > 0
            ? value : throw Invalid($"{path}.matrixSet", $"matrix {name} must be positive and finite.");

    private static ModelValidationException Invalid(string path, string message) => new(path, "unsupported", message);
}