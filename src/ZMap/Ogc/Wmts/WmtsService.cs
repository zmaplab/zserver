using System.Net.Http;
using System.Threading;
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
    /// <param name="cancellationToken">请求取消信号。</param>
    /// <returns>XML 能力文档或协议错误；未授权目标不会出现在文档中。</returns>
    public async ValueTask<MapResult> GetCapabilitiesAsync(string version, string format,
        IDictionary<string, object> arguments, CancellationToken cancellationToken = default)
    {
        var traceIdentifier = arguments.GetTraceIdentifier();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var targets = await layerQueryService.GetPublishedTargetsAsync(ServiceType.WMTS, traceIdentifier);
            cancellationToken.ThrowIfCancellationRequested();
            var authorized = new List<LayerCapability>();
            foreach (var target in targets)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (await IsAuthorizedAsync(target, traceIdentifier))
                {
                    authorized.Add(target);
                }
            }

            var gridSets = await gridSetStore.GetAllAsync();
            var capabilities = graphicsServiceProvider?.GetCapabilities() ?? ImageBackendCapabilities.Unrestricted;
            // 不透明格式（例如 JPEG）按白色背景输出，仍可合法提供瓦片；因此广告后端支持的全部格式。
            // 不存在“全部格式都不支持透明时回退广告一个会被拒绝的格式”的分支。
            var imageFormats = capabilities.AdvertisedFormats;
            if (imageFormats.Count == 0)
            {
                Logger.Value.LogError("[{TraceIdentifier}] 图片后端 {Backend} 没有可广告的输出格式",
                    traceIdentifier, capabilities.Id);
                return new MapResult(Stream.Null, "InternalError", "No image format is available.");
            }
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
                        advertised.Select(target => CreateLayerElement(ns, ows, target, gridSets, imageFormats)),
                        gridSets.Select(gridSet => CreateTileMatrixSetElement(ns, ows, gridSet)))));
            var bytes = Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
                                             document.ToString());
            return new MapResult(new MemoryStream(bytes), null, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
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
        IReadOnlyList<GridSet> gridSets, IReadOnlyList<string> imageFormats)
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

        element.Add(new XElement(ns + "Format", imageFormats[0]));
        foreach (var imageFormat in imageFormats.Skip(1))
        {
            element.Add(new XElement(ns + "Format", imageFormat));
        }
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

    /// <summary>执行 WMTS GetTile，并在读取、渲染和缓存写出期间观察取消。</summary>
    /// <param name="layers">请求的图层目标。</param>
    /// <param name="styles">与目标对应的样式列表。</param>
    /// <param name="format">输出媒体类型；必须由当前图片后端声明支持。</param>
    /// <param name="tileMatrixSet">网格集名称。</param>
    /// <param name="tileMatrix">瓦片矩阵标识。</param>
    /// <param name="tileRow">瓦片行号。</param>
    /// <param name="tileCol">瓦片列号。</param>
    /// <param name="zFilter">与目标对应的请求过滤。</param>
    /// <param name="arguments">请求扩展参数。</param>
    /// <param name="cancellationToken">请求取消信号；取消的瓦片不会写入成功缓存。</param>
    /// <returns>成功瓦片流或协议错误。</returns>
    /// <exception cref="OperationCanceledException">请求已取消。</exception>
    public async ValueTask<MapResult> GetTileAsync(string layers, string styles,
        string format,
        string tileMatrixSet, string tileMatrix, int tileRow,
        int tileCol, string zFilter, IDictionary<string, object> arguments,
        CancellationToken cancellationToken = default)
    {
        var traceIdentifier = arguments.GetTraceIdentifier();
        string displayUrl = null;
        LayerSelectionResult selection = null;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(format))
            {
                return new MapResult(Stream.Null, "InvalidFormat", "No tile format requested");
            }

            // 必须在读取共享缓存前规范化并拒绝未知格式，避免旧缓存或回退编码被当成成功响应。
            var capabilities = graphicsServiceProvider?.GetCapabilities() ?? ImageBackendCapabilities.Unrestricted;
            if (!ImageFormats.TryNormalize(format, out var mediaType) ||
                !capabilities.SupportsFormat(mediaType))
            {
                Logger.Value.LogWarning("[{TraceIdentifier}] 图片后端 {Backend} 不支持格式 {Format}",
                    traceIdentifier, capabilities.Id, format);
                return new MapResult(Stream.Null, "InvalidFormat",
                    "The requested output format is not supported.");
            }

            // JPEG 等不能表达 alpha 的格式按不透明输出：使用白色背景，而不是拒绝请求或输出黑底。
            var transparent = capabilities.SupportsTransparentBackground(mediaType);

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
            // 缓存键和缓存扩展名都使用规范化媒体类型，别名请求命中同一份瓦片。
            var tuple = Utility.GetWmtsPath(layers, zFilter, mediaType, tileMatrixSet, tileMatrix, tileRow, tileCol,
                bordered, styles, version);
            if (string.IsNullOrEmpty(tuple.FullPath))
            {
                displayUrl = GetTileDisplayUrl(traceIdentifier, layers, styles, format, tileMatrixSet, tileMatrix,
                    tileRow, tileCol);
                Logger.Value.LogError("{Url}, wmts key is empty", displayUrl);
                return new MapResult(Stream.Null, "WMTSKeyIsEmpty",
                    "wmts key is empty");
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
                return new MapResult(File.OpenRead(tuple.FullPath), null, null, null, mediaType);
#endif

            var scale = gridSetEnvelope.ScaleDenominator;

            var viewport = new Viewport
            {
                Tile = new Tile(tileMatrix, tileCol, tileRow),
                Extent = gridSetEnvelope.Extent,
                Width = gridSet.TileWidth,
                Height = gridSet.TileHeight,
                Transparent = transparent,
                Bordered = bordered
            };

            var map = new Map();
            await map.SetId(traceIdentifier)
                .SetSrid(gridSet.SRID)
                .SetZoom(new Zoom(scale, ZoomUnits.Scale))
                .SetGraphicsContextFactory(graphicsServiceProvider)
                .AddLayers(layerList, cancellationToken);
            var image = await map.GetImageAsync(viewport, mediaType, cancellationToken);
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
                cancellationToken.ThrowIfCancellationRequested();
                await WriteCacheAsync(tuple.FullPath, image, cancellationToken);
                image.Seek(0, SeekOrigin.Begin);
                return new MapResult(image, null, null, null, mediaType);
            }
            catch
            {
                await image.DisposeAsync();
                throw;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 客户端取消：不得写入成功缓存，也不得返回部分瓦片。
            throw;
        }
        catch (ImageFormatNotSupportedException exception)
        {
            Logger.Value.LogWarning("[{TraceIdentifier}] 图片格式 {Format} 不受支持", traceIdentifier, exception.Format);
            return new MapResult(Stream.Null, "InvalidFormat",
                "The requested output format is not supported.");
        }
        catch (UnsupportedRenderingEffectException exception)
        {
            // 动态样式命中后端不支持的效果或非法值：明确拒绝；其余 NotSupportedException 由兜底映射为内部错误。
            Logger.Value.LogWarning("[{TraceIdentifier}] 渲染效果不受支持：{Message}", traceIdentifier,
                exception.Message);
            return new MapResult(Stream.Null, "OperationNotSupported",
                "The requested rendering feature is not supported.");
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

    // 使用同目录临时文件，使读取者只观察到完整文件；失败时清理临时文件和本次创建的空目录。
    /// <summary>把完整图像写入同目录临时文件后原子发布；取消或失败时不留下最终文件或空目录。</summary>
    /// <param name="path">最终缓存路径。</param>
    /// <param name="image">完整图像流。</param>
    /// <param name="cancellationToken">请求取消信号。</param>
    /// <returns>写入任务。</returns>
    /// <exception cref="ArgumentException">path 为空。</exception>
    /// <exception cref="ArgumentNullException">image 为 null。</exception>
    /// <exception cref="InvalidOperationException">图像为空。</exception>
    /// <exception cref="OperationCanceledException">请求已取消；临时文件和空目录被删除。</exception>
    internal static async Task WriteCacheAsync(string path, Stream image, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(image);
        if (ReferenceEquals(image, Stream.Null) || image.CanSeek && image.Length == 0)
            throw new InvalidOperationException("Refusing to cache an empty image.");
        cancellationToken.ThrowIfCancellationRequested();

        var directory = Path.GetDirectoryName(path);
        // 只在真正写缓存时创建目录：渲染失败或取消的请求不会留下空目录。
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var output = CreateTemporaryFile(temporary))
            {
                await image.CopyToAsync(output, cancellationToken);
                if (output.Length == 0)
                    throw new InvalidOperationException("Refusing to cache an empty image.");
            }

            // 最后一步发布前再次检查，取消时只清理临时文件。
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
            // 取消或失败后本次创建的目录可能为空；只尝试删除叶子目录，避免与其它写入者竞争父目录。
            if (!File.Exists(path))
                TryDeleteEmptyDirectory(directory);
        }
    }

    /// <summary>创建缓存临时文件；并发请求清理空目录后自动重建父目录一次。</summary>
    /// <param name="path">临时文件完整路径。</param>
    /// <returns>独占写入的文件流。</returns>
    /// <exception cref="DirectoryNotFoundException">重建父目录后仍然失败。</exception>
    private static FileStream CreateTemporaryFile(string path)
    {
        try
        {
            return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        }
        catch (DirectoryNotFoundException)
        {
            // 另一个失败的请求可能刚清理了空目录；重建一次后重试，避免把并发清理变成请求失败。
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        }
    }

    /// <summary>尽力删除空的缓存叶子目录；被其它写入者占用时保持原状。</summary>
    /// <param name="directory">待检查的目录；为空或不存在时忽略。</param>
    private static void TryDeleteEmptyDirectory(string directory)
    {
        if (string.IsNullOrEmpty(directory))
        {
            return;
        }

        try
        {
            if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
            {
                Directory.Delete(directory);
            }
        }
        catch (IOException)
        {
            // 其它请求正在同一目录写入：保留目录即可，失败响应已由调用方决定。
        }
        catch (UnauthorizedAccessException)
        {
            // 目录不可删除时同样保留；不掩盖原始写入/取消异常。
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
