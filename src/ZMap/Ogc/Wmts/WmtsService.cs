using System.Net.Http;
using System.Xml.Linq;
using ZMap.TileGrid;

namespace ZMap.Ogc.Wmts;

public class WmtsService(
    IGraphicsServiceProvider graphicsServiceProvider,
    ILayerQueryService layerQueryService,
    IPermissionService permissionService,
    IHttpClientFactory httpClientFactory,
    IGridSetStore gridSetStore)
{
    private static readonly Lazy<ILogger> Logger = new(Log.CreateLogger<WmtsService>());
    private const string InternalErrorMessage = "The request could not be completed.";

    /// <summary>生成仅包含已发布且已授权目标的 WMTS 1.0.0 能力文档。</summary>
    /// <param name="version">请求版本；首版输出 1.0.0 兼容文档。</param>
    /// <param name="format">请求格式；仅用于诊断。</param>
    /// <param name="arguments">请求扩展参数。</param>
    /// <returns>XML 能力文档或协议错误；未授权目标不会出现在文档中。</returns>
    public async ValueTask<MapResult> GetCapabilitiesAsync(string version, string format,
        IDictionary<string, object> arguments)
    {
        var traceIdentifier = arguments.GetTraceIdentifier();
        try
        {
            var targets = await layerQueryService.GetPublishedTargetsAsync(ServiceType.WMTS, traceIdentifier);
            var authorized = new List<LayerCapability>();
            foreach (var target in targets)
            {
                if (await IsAuthorizedAsync(target, traceIdentifier))
                {
                    authorized.Add(target);
                }
            }

            var gridSets = await gridSetStore.GetAllAsync();
            var advertised = authorized
                .Where(target => target.Srids.Count > 0 && gridSets.Any(grid => target.Srids.Contains(grid.SRID)))
                .ToList();
            var ns = XNamespace.Get("http://www.opengis.net/wmts/1.0");
            var ows = XNamespace.Get("http://www.opengis.net/ows/1.1");
            var xlink = XNamespace.Get("http://www.w3.org/1999/xlink");
            var serviceUrl = GetServiceUrl(arguments, "/wmts");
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
                        new XElement(ows + "ProviderSite",
                            new XAttribute(xlink + "href", serviceUrl))),
                    new XElement(ows + "OperationsMetadata",
                        CreateOperation(ows, xlink, "GetCapabilities", serviceUrl),
                        CreateOperation(ows, xlink, "GetTile", serviceUrl)),
                    new XElement(ns + "Contents",
                        advertised.Select(target => CreateLayerElement(ns, ows, target, gridSets)),
                        gridSets.Select(gridSet => CreateTileMatrixSetElement(ns, ows, gridSet)))));
            var bytes = Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
                                             document.ToString());
            return new MapResult(new MemoryStream(bytes), null, null);
        }
        catch (Exception exception)
        {
            Logger.Value.LogError(exception, "[{TraceIdentifier}] 生成 WMTS 能力文档失败", traceIdentifier);
            return new MapResult(Stream.Null, "InternalError", "Capabilities generation failed.");
        }
    }

    private static XElement CreateOperation(XNamespace ows, XNamespace xlink, string name, string serviceUrl)
        => new(ows + "Operation",
            new XAttribute("name", name),
            new XElement(ows + "DCP",
                new XElement(ows + "HTTP",
                    new XElement(ows + "Get",
                        new XAttribute(xlink + "href", serviceUrl)))));

    private static string GetServiceUrl(IDictionary<string, object> arguments, string fallback)
        => arguments != null && arguments.TryGetValue("ServiceUrl", out var value) &&
           value is string url && !string.IsNullOrWhiteSpace(url)
            ? url
            : fallback;

    private async ValueTask<bool> IsAuthorizedAsync(LayerCapability target, string traceIdentifier)
    {
        try
        {
            if (target.Members.Count == 0)
            {
                return await permissionService.EnforceAsync("read", target.ResourceId, PolicyEffect.Allow);
            }

            foreach (var member in target.Members)
            {
                if (!await permissionService.EnforceAsync("read", member.ResourceId, PolicyEffect.Allow))
                {
                    Logger.Value.LogDebug("[{TraceIdentifier}] WMTS 能力文档忽略未完全授权的图层组",
                        traceIdentifier);
                    return false;
                }
            }

            return true;
        }
        catch (Exception exception)
        {
            Logger.Value.LogWarning("[{TraceIdentifier}] WMTS 能力文档授权失败：{ExceptionType}", traceIdentifier,
                exception.GetType().Name);
            return false;
        }
    }

    private static XElement CreateLayerElement(XNamespace ns, XNamespace ows, LayerCapability target,
        IReadOnlyList<GridSet> gridSets)
    {
        var element = new XElement(ns + "Layer",
            new XElement(ows + "Title", target.Name),
            new XElement(ows + "Identifier", target.RequestName));
        var index = 0;
        // 按发布顺序列出样式，首个样式作为默认项。
        foreach (var style in target.StyleIds)
        {
            element.Add(new XElement(ns + "Style",
                new XAttribute("isDefault", index == 0 ? "true" : "false"),
                new XElement(ows + "Title", style),
                new XElement(ows + "Identifier", style)));
            index++;
        }

        element.Add(new XElement(ns + "Format", "image/png"));
        // 只链接目标明确支持的 SRID；空集合不回退为全部网格集。
        foreach (var gridSet in gridSets)
        {
            if (!target.Srids.Contains(gridSet.SRID))
            {
                continue;
            }

            element.Add(new XElement(ns + "TileMatrixSetLink",
                new XElement(ns + "TileMatrixSet", gridSet.Name)));
        }

        return element;
    }

    private static XElement CreateTileMatrixSetElement(XNamespace ns, XNamespace ows, GridSet gridSet)
    {
        var element = new XElement(ns + "TileMatrixSet",
            new XElement(ows + "Identifier", gridSet.Name),
            new XElement(ows + "SupportedCRS", $"urn:ogc:def:crs:EPSG::{gridSet.SRID}"));
        // 按索引顺序输出矩阵，保持与 TileRow 约定一致。
        foreach (var grid in gridSet.GridLevels.Values.OrderBy(x => x.Index))
        {
            element.Add(new XElement(ns + "TileMatrix",
                new XElement(ows + "Identifier", grid.Name),
                new XElement(ns + "ScaleDenominator", grid.ScaleDenominator.ToString("R",
                    System.Globalization.CultureInfo.InvariantCulture)),
                new XElement(ns + "TopLeftCorner",
                    $"{gridSet.Extent.MinX.ToString("R", System.Globalization.CultureInfo.InvariantCulture)} {gridSet.Extent.MaxY.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}"),
                new XElement(ns + "TileWidth", gridSet.TileWidth),
                new XElement(ns + "TileHeight", gridSet.TileHeight),
                new XElement(ns + "MatrixWidth", grid.NumTilesWidth),
                new XElement(ns + "MatrixHeight", grid.NumTilesHeight)));
        }

        return element;
    }

    public async ValueTask<MapResult> GetTileAsync(string layers, string styles,
        string format,
        string tileMatrixSet, string tileMatrix, int tileRow,
        int tileCol, string zFilter, IDictionary<string, object> arguments)
    {
        var traceIdentifier = arguments.GetTraceIdentifier();
        string displayUrl = null;
        LayerSelectionResult selection = null;

        try
        {
            if (string.IsNullOrEmpty(layers))
            {
                displayUrl = GetTileDisplayUrl(traceIdentifier, layers, styles, format, tileMatrixSet, tileMatrix,
                    tileRow, tileCol);
                Logger.Value.LogError("{Url}, no layers have been requested", displayUrl);
                return new MapResult(Stream.Null, "LayerNotDefined", "No layers have been requested");
            }

            if (string.IsNullOrEmpty(tileMatrixSet))
            {
                displayUrl = GetTileDisplayUrl(traceIdentifier, layers, styles, format, tileMatrixSet, tileMatrix,
                    tileRow, tileCol);
                Logger.Value.LogError("{Url}, no tile matrix set requested", displayUrl);
                return new MapResult(Stream.Null, "InvalidTileMatrixSet", "No tile matrix set requested");
            }

            var gridSet = await gridSetStore.FindAsync(tileMatrixSet);

            if (gridSet == null)
            {
                displayUrl = GetTileDisplayUrl(traceIdentifier, layers, styles, format, tileMatrixSet, tileMatrix,
                    tileRow, tileCol);
                Logger.Value.LogError("{Url}, could not find tile matrix set", displayUrl);
                return new MapResult(Stream.Null, "TileMatrixSetNotDefined",
                    $"Could not find tile matrix set {tileMatrixSet}");
            }

            var bordered = arguments.TryGetValue("Bordered", out var b) && (bool)b;
            var version = arguments.TryGetValue("ConfigurationVersion", out var v) ? v as string : null;
            var tuple = Utility.GetWmtsPath(layers, zFilter, format, tileMatrixSet, tileMatrix, tileRow, tileCol,
                bordered, styles, version);
            if (string.IsNullOrEmpty(tuple.FullPath))
            {
                displayUrl = GetTileDisplayUrl(traceIdentifier, layers, styles, format, tileMatrixSet, tileMatrix,
                    tileRow, tileCol);
                Logger.Value.LogError("{Url}, wmts key is empty", displayUrl);
                return new MapResult(Stream.Null, "WMTSKeyIsEmpty",
                    "wmts key is empty");
            }

            var folder = Path.GetDirectoryName(tuple.FullPath);
            // TODO: 优化减小磁盘 IO
            if (folder != null && !Directory.Exists(folder))
            {
                Directory.CreateDirectory(folder);
            }

            var gridSetEnvelope = gridSet.GetEnvelope(tileMatrix, tileCol, tileRow);
            if (gridSetEnvelope == null)
            {
                displayUrl = GetTileDisplayUrl(traceIdentifier, layers, styles, format, tileMatrixSet, tileMatrix,
                    tileRow, tileCol);
                Logger.Value.LogError("{Url}, could not get envelope from grid set", displayUrl);
                return new MapResult(Stream.Null, "TileMatrixNotDefined",
                    "Could not find the requested tile matrix");
            }

            var layerNames = layers.Split(',', StringSplitOptions.RemoveEmptyEntries);
            // 样式与过滤列表保留空项，使空项与对应目标对齐并回退默认值，与 WMS 行为一致。
            var filterList = string.IsNullOrEmpty(zFilter)
                ? []
                : zFilter.Split(';', StringSplitOptions.None);
            if (filterList.Length > 0 && filterList.Length != layerNames.Length)
            {
                return new MapResult(Stream.Null, "FilterDefinedError", "filter count not match layer count");
            }

            var styleList = string.IsNullOrEmpty(styles)
                ? []
                : styles.Split(';', StringSplitOptions.None);
            if (styleList.Length > 0 && styleList.Length != layerNames.Length)
            {
                return new MapResult(Stream.Null, "StyleDefinedError", "style count not match layer count");
            }

            var layerQueries = new List<LayerQuery>();

            for (var i = 0; i < layerNames.Length; i++)
            {
                var layerName = layerNames[i];
                var parts = layerName.Split(':', StringSplitOptions.RemoveEmptyEntries);
                switch (parts.Length)
                {
                    case 2:
                        layerQueries.Add(new LayerQuery(parts[0], parts[1], styleList.ElementAtOrDefault(i),
                            filterList.ElementAtOrDefault(i)));
                        break;
                    case 1:
                        layerQueries.Add(new LayerQuery(null, parts[0], styleList.ElementAtOrDefault(i),
                            filterList.ElementAtOrDefault(i)));
                        break;
                    default:
                    {
                        displayUrl = GetTileDisplayUrl(traceIdentifier, layers, styles, format, tileMatrixSet,
                            tileMatrix, tileRow, tileCol);
                        Logger.Value.LogError("{Url}, layer format is incorrect {Layer}", displayUrl, layerName);
                        return new MapResult(Stream.Null, "LayerFormatIncorrect",
                            $"layer format is incorrect {layerName}");
                    }
                }
            }

            selection = await layerQueryService.SelectAsync(layerQueries, ServiceType.WMTS, permissionService,
                traceIdentifier);
            if (!selection.IsSuccess)
            {
                Logger.Value.LogWarning("[{TraceIdentifier}] 图层 {Layer} 选择失败：{Code}", traceIdentifier, layers,
                    selection.Code);
                return new MapResult(Stream.Null, selection.Code, selection.Message);
            }

            var layerList = selection.Layers;
            foreach (var layer in layerList)
            {
                layer.HttpClientFactory = httpClientFactory;
            }

#if !DEBUG
            // 每次请求都必须完成全部图层授权后才能读取共享缓存。
            // 已存在的 0 字节文件视为上次失败留下的无效缓存，不得作为成功响应返回。
            if (File.Exists(tuple.FullPath) && new FileInfo(tuple.FullPath).Length > 0)
                return new MapResult(File.OpenRead(tuple.FullPath), null, null);
#endif

            var scale = gridSetEnvelope.ScaleDenominator;

            var viewport = new Viewport
            {
                Tile = new Tile(tileMatrix, tileCol, tileRow),
                Extent = gridSetEnvelope.Extent,
                Width = gridSet.TileWidth,
                Height = gridSet.TileHeight,
                Transparent = true,
                Bordered = bordered
            };

            var map = new Map();
            await map.SetId(traceIdentifier)
                .SetSrid(gridSet.SRID)
                .SetZoom(new Zoom(scale, ZoomUnits.Scale))
                .SetGraphicsContextFactory(graphicsServiceProvider)
                .AddLayers(layerList);
            var image = await map.GetImageAsync(viewport, format);
            if (image == null || ReferenceEquals(image, Stream.Null) || image.CanSeek && image.Length == 0)
            {
                if (image != null)
                {
                    await image.DisposeAsync();
                }

                Logger.Value.LogWarning("[{TraceIdentifier}] 图层 {Layer} 瓦片渲染结果为空", traceIdentifier, layers);
                return new MapResult(Stream.Null, "InternalError", InternalErrorMessage);
            }

            try
            {
                await WriteCacheAsync(tuple.FullPath, image);
                image.Seek(0, SeekOrigin.Begin);
                return new MapResult(image, null, null);
            }
            catch
            {
                await image.DisposeAsync();
                throw;
            }
        }
        catch (Exception e)
        {
            displayUrl ??= GetTileDisplayUrl(traceIdentifier, layers, styles, format, tileMatrixSet, tileMatrix,
                tileRow, tileCol);
            Logger.Value.LogError(e, "请求 {Url} 失败", displayUrl);
            return new MapResult(Stream.Null, "InternalError", InternalErrorMessage);
        }
        finally
        {
            selection?.Dispose();
        }
    }

    // 使用同目录临时文件，使读取者只观察到完整文件；失败时清理临时文件。
    internal static async Task WriteCacheAsync(string path, Stream image)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(image);
        if (ReferenceEquals(image, Stream.Null) || image.CanSeek && image.Length == 0)
            throw new InvalidOperationException("Refusing to cache an empty image.");

        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await image.CopyToAsync(output);
                if (output.Length == 0)
                    throw new InvalidOperationException("Refusing to cache an empty image.");
            }

            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    private string GetTileDisplayUrl(string traceIdentifier, string layers, string styles, string format,
        string tileMatrixSet, string tileMatrix, int tileRow, int tileCol)
    {
        // 不记录原始 Z_FILTER，避免把查询条件或敏感字段写入日志。
        return
            $"[{traceIdentifier}] LAYERS={layers}&STYLES={styles}&FORMAT={format}&TILEMATRIXSET={tileMatrixSet}&TILEMATRIX={tileMatrix}&TILEROW={tileRow}&TILECOL={tileCol}";
    }
}
