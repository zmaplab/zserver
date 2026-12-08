using System.Net.Http;
using System.Threading;
using System.Xml.Linq;

namespace ZMap.Ogc.Wms;

public class WmsService(
    IPermissionService permissionService,
    IGraphicsServiceProvider graphicsServiceProvider,
    IHttpClientFactory httpClientFactory,
    ILayerQueryService layerQueryService)
{
    private const string InternalErrorMessage = "The request could not be completed.";

    private static readonly Lazy<ILogger> Logger = new(Log.CreateLogger<WmsService>());

    /// <summary>生成仅包含已发布且已授权目标的 WMS 1.1.1 能力文档。</summary>
    /// <param name="version">请求版本；首版输出 1.1.1 兼容文档。</param>
    /// <param name="format">请求格式；仅用于诊断。</param>
    /// <param name="arguments">请求扩展参数。</param>
    /// <param name="cancellationToken">请求取消信号。</param>
    /// <returns>XML 能力文档或协议错误；未授权图层不会出现在文档中。</returns>
    public async ValueTask<MapResult> GetCapabilitiesAsync(string version, string format,
        IDictionary<string, object> arguments, CancellationToken cancellationToken = default)
    {
        var traceIdentifier = arguments.GetTraceIdentifier();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var targets = await layerQueryService.GetPublishedTargetsAsync(ServiceType.WMS, traceIdentifier);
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

            var xlink = XNamespace.Get("http://www.w3.org/1999/xlink");
            var serviceUrl = GetServiceUrl(arguments, "/wms");
            var advertisedFormats = graphicsServiceProvider?.GetCapabilities().AdvertisedFormats ??
                                    ImageBackendCapabilities.Unrestricted.AdvertisedFormats;
            var document = new XDocument(
                new XDeclaration("1.0", "utf-8", null),
                new XElement("WMT_MS_Capabilities",
                    new XAttribute("version", "1.1.1"),
                    new XAttribute(XNamespace.Xmlns + "xlink", xlink),
                    new XElement("Service",
                        new XElement("Name", "OGC:WMS"),
                        new XElement("Title", "ZServer"),
                        new XElement("OnlineResource",
                            new XAttribute(xlink + "type", "simple"),
                            new XAttribute(xlink + "href", serviceUrl))),
                    new XElement("Capability",
                        new XElement("Request",
                            new XElement("GetCapabilities",
                                new XElement("Format", "application/vnd.ogc.wms_xml")),
                            new XElement("GetMap",
                                advertisedFormats.Select(imageFormat =>
                                    new XElement("Format", imageFormat))),
                            new XElement("GetFeatureInfo",
                                new XElement("Format", "application/json"))),
                        new XElement("Exception",
                            new XElement("Format", "application/vnd.ogc.se_xml")),
                        new XElement("Layer",
                            new XElement("Title", "ZServer"),
                            authorized.Select(CreateCapabilityElement)))));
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
            Logger.Value.LogError(exception, "[{TraceIdentifier}] 生成能力文档失败", traceIdentifier);
            return new MapResult(Stream.Null, "InternalError", "Capabilities generation failed.");
        }
    }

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
                    Logger.Value.LogDebug("[{TraceIdentifier}] 能力文档忽略未完全授权的图层组", traceIdentifier);
                    return false;
                }
            }

            return true;
        }
        catch (Exception exception)
        {
            Logger.Value.LogWarning("[{TraceIdentifier}] 能力文档授权失败：{ExceptionType}", traceIdentifier,
                exception.GetType().Name);
            return false;
        }
    }

    private static XElement CreateCapabilityElement(LayerCapability capability)
    {
        var element = new XElement("Layer",
            new XAttribute("queryable", capability.Queryable ? "1" : "0"),
            new XElement("Name", capability.RequestName),
            new XElement("Title", capability.Name));
        foreach (var srid in capability.Srids)
        {
            element.Add(new XElement("SRS", $"EPSG:{srid}"));
        }

        foreach (var style in capability.StyleIds)
        {
            element.Add(new XElement("Style",
                new XElement("Name", style),
                new XElement("Title", style)));
        }

        foreach (var member in capability.Members)
        {
            element.Add(CreateCapabilityElement(member));
        }

        return element;
    }

    private static string GetServiceUrl(IDictionary<string, object> arguments, string fallback)
        => arguments != null && arguments.TryGetValue("ServiceUrl", out var value) &&
           value is string url && !string.IsNullOrWhiteSpace(url)
            ? url
            : fallback;

    /// <summary>执行 WMS GetMap，并把请求取消、格式能力和渲染失败显式映射为协议结果。</summary>
    /// <param name="layers">按原始顺序排列的图层目标。</param>
    /// <param name="styles">与目标对应的样式列表。</param>
    /// <param name="srs">空间参考系统。</param>
    /// <param name="bbox">地图范围。</param>
    /// <param name="width">图像宽度。</param>
    /// <param name="height">图像高度。</param>
    /// <param name="format">输出媒体类型；必须由当前图片后端声明支持。</param>
    /// <param name="transparent">是否透明背景。</param>
    /// <param name="bgColor">不透明背景色。</param>
    /// <param name="time">请求时间参数，首版忽略。</param>
    /// <param name="formatOptions">格式化参数。</param>
    /// <param name="zFilter">与目标对应的请求过滤。</param>
    /// <param name="arguments">请求扩展参数。</param>
    /// <param name="cancellationToken">请求取消信号；取消时释放图层读取和画布且不返回成功空图。</param>
    /// <returns>成功图像流或协议错误。</returns>
    /// <exception cref="OperationCanceledException">请求已取消。</exception>
    public async ValueTask<MapResult> GetMapAsync(string layers, string styles,
        string srs, string bbox, int width,
        int height, string format,
        bool transparent, string bgColor, int time, string formatOptions, string zFilter,
        IDictionary<string, object> arguments, CancellationToken cancellationToken = default)
    {
        var traceIdentifier = arguments.GetTraceIdentifier();
        string displayUrl = null;
        LayerSelectionResult selection = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var validateResult =
                ParameterValidator.VerifyAndBuildWmsGetMapArguments(layers, srs, bbox, width, height, format, styles,
                    zFilter);
            if (!string.IsNullOrEmpty(validateResult.Code))
            {
                displayUrl = GetMapDisplayUrl(traceIdentifier, layers, srs, bbox, width, height, format,
                    formatOptions);
                Logger.Value.LogError("{Url}, arguments error: {Code}, message: {Message}", displayUrl,
                    validateResult.Code,
                    validateResult.Message);
                return new MapResult(Stream.Null, validateResult.Code, validateResult.Message);
            }

            var capabilities = graphicsServiceProvider?.GetCapabilities() ?? ImageBackendCapabilities.Unrestricted;
            // 先规范化历史别名（png8、mode=8bit、jpg），能力校验和编码器都使用同一个媒体类型。
            if (!ImageFormats.TryNormalize(format, out var mediaType) ||
                !capabilities.SupportsFormat(mediaType) ||
                transparent && !capabilities.SupportsTransparentBackground(mediaType))
            {
                Logger.Value.LogWarning("[{TraceIdentifier}] 图片后端 {Backend} 不支持格式 {Format} 或透明输出",
                    traceIdentifier, capabilities.Id, format);
                return new MapResult(Stream.Null, "InvalidFormat",
                    "The requested output format is not supported.");
            }

            var dpi = Utility.GetDpi(formatOptions);
            var requestParameters = validateResult.Parameters;

            var layerQueries = new List<LayerQuery>();
            for (var i = 0; i < requestParameters.Layers.Count; ++i)
            {
                var reqLayer = requestParameters.Layers.ElementAt(i);
                layerQueries.Add(new LayerQuery(reqLayer.ResourceGroup, reqLayer.Layer,
                    requestParameters.Styles.ElementAtOrDefault(i),
                    requestParameters.Filters.ElementAtOrDefault(i)));
            }

            selection = await layerQueryService.SelectAsync(layerQueries, ServiceType.WMS, permissionService,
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

            var viewport = new Viewport
            {
                Extent = validateResult.Parameters.Envelope,
                Width = width,
                Height = height,
                Transparent = transparent,
                BackgroundColor = bgColor,
                Bordered = arguments.TryGetValue("Bordered", out var b) && (bool)b
            };

            var scale = ResolveScale(arguments, validateResult.Parameters.Envelope,
                validateResult.Parameters.SRID, width, height, dpi);
            var map = new Map();
            await map.SetId(traceIdentifier)
                .SetSrid(validateResult.Parameters.SRID)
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

                Logger.Value.LogWarning("[{TraceIdentifier}] 图层 {Layer} 渲染结果为空", traceIdentifier, layers);
                return new MapResult(Stream.Null, "InternalError", InternalErrorMessage);
            }

            // 返回规范化后的媒体类型，宿主据此设置 Content-Type，与实际编码字节保持一致。
            return new MapResult(image, null, null, null, mediaType);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 客户端已取消：释放资源后把取消交回宿主/Orleans，不伪装成内部错误响应。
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
            // 动态样式命中后端不支持的效果或非法值：明确拒绝，不能返回残缺的成功图片。
            // 其余 NotSupportedException（数据源类型、资源 scheme、BCL 限制）由下面的兜底映射为 InternalError。
            Logger.Value.LogWarning("[{TraceIdentifier}] 渲染效果不受支持：{Message}", traceIdentifier,
                exception.Message);
            return new MapResult(Stream.Null, "OperationNotSupported",
                "The requested rendering feature is not supported.");
        }
        catch (Exception e)
        {
            displayUrl ??= GetMapDisplayUrl(traceIdentifier, layers, srs, bbox, width, height, format, formatOptions);
            Logger.Value.LogError(e, "请求 {Url} 失败", displayUrl);
            return new MapResult(Stream.Null, "InternalError", InternalErrorMessage);
        }
        finally
        {
            selection?.Dispose();
        }
    }

    /// <summary>优先使用客户端提供的比例尺，否则计算请求范围中心的地面比例尺。</summary>
    /// <param name="arguments">请求扩展参数，可包含字符串形式的 SD。</param>
    /// <param name="envelope">请求的地图范围。</param>
    /// <param name="srid">范围对应的 EPSG 编号。</param>
    /// <param name="width">图像宽度，须大于零。</param>
    /// <param name="height">图像高度，须大于零。</param>
    /// <param name="dpi">回退计算使用的正有限 DPI。</param>
    /// <returns>客户端提供或根据请求范围计算的比例尺分母。</returns>
    /// <exception cref="ArgumentException">需要回退计算但地图参数无效。</exception>
    internal static double ResolveScale(IDictionary<string, object> arguments, Envelope envelope,
        int srid, int width, int height, double dpi)
    {
        if (arguments != null && arguments.TryGetValue("SD", out var sd) &&
            double.TryParse(sd as string, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var requestedScale) &&
            double.IsFinite(requestedScale) && requestedScale > 0)
        {
            return requestedScale;
        }

        return GeographicUtility.CalculateLocalScale(envelope, srid, width, height, dpi);
    }

    /// <summary>获取点击位置命中的要素，并与 GetMap 使用同一发布、样式、过滤和授权选择。</summary>
    /// <param name="layers">按原始顺序排列的查询目标。</param>
    /// <param name="srs">查询使用的空间参考系统。</param>
    /// <param name="bbox">父地图范围。</param>
    /// <param name="width">父地图像素宽度。</param>
    /// <param name="height">父地图像素高度。</param>
    /// <param name="infoFormat">请求的响应格式；为空时使用服务默认格式。</param>
    /// <param name="featureCount">最大返回要素数。</param>
    /// <param name="x">查询点像素 X 坐标。</param>
    /// <param name="y">查询点像素 Y 坐标。</param>
    /// <param name="arguments">请求扩展参数。</param>
    /// <param name="styles">与原始目标对应的样式列表；空值使用默认样式。</param>
    /// <param name="zFilter">与原始目标对应的请求过滤列表。</param>
    /// <param name="cancellationToken">请求取消信号；取消时释放选择与读取会话。</param>
    /// <returns>要素集合或协议错误。</returns>
    /// <exception cref="OperationCanceledException">请求已取消。</exception>
    public async ValueTask<GetFeatureInfoResult> GetFeatureInfoAsync(string layers,
        string srs, string bbox, int width, int height,
        string infoFormat, int featureCount,
        double x, double y, IDictionary<string, object> arguments,
        string styles = null, string zFilter = null, CancellationToken cancellationToken = default)
    {
        var traceIdentifier = arguments.GetTraceIdentifier();
        string displayUrl = null;
        LayerSelectionResult selection = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var validateResult =
                ParameterValidator.VerifyAndBuildWmsGetFeatureInfoArguments(layers, srs, bbox, width, height, x, y,
                    featureCount, styles, zFilter, infoFormat);
            if (!string.IsNullOrEmpty(validateResult.Code))
            {
                displayUrl = GetFeatureInfoDisplayUrl(traceIdentifier, layers, srs, bbox, width, height, infoFormat);
                Logger.Value.LogError("{Url}, arguments error", displayUrl);
                return new GetFeatureInfoResult(null, validateResult.Code, validateResult.Message);
            }

            var layerQueries =
                new List<LayerQuery>();

            for (var i = 0; i < validateResult.Parameters.Layers.Count; ++i)
            {
                var layer = validateResult.Parameters.Layers.ElementAt(i);
                layerQueries.Add(new LayerQuery(layer.ResourceGroup, layer.Layer,
                    validateResult.Parameters.Styles.ElementAtOrDefault(i),
                    validateResult.Parameters.Filters.ElementAtOrDefault(i)));
            }

            selection = await layerQueryService.SelectAsync(layerQueries, ServiceType.WMS, permissionService,
                traceIdentifier);
            if (!selection.IsSuccess)
            {
                Logger.Value.LogWarning("[{TraceIdentifier}] 图层 {Layer} 选择失败：{Code}", traceIdentifier, layers,
                    selection.Code);
                return new GetFeatureInfoResult(null, selection.Code, selection.Message);
            }

            var featureCollection = await GetFeatureInfoAsync(selection.Layers, featureCount, srs,
                validateResult.Parameters.Envelope,
                width, height, x, y, cancellationToken);

            if (!EnvironmentVariables.EnableSensitiveDataLogging)
            {
                return new GetFeatureInfoResult(featureCollection, null, null);
            }

            displayUrl = GetFeatureInfoDisplayUrl(traceIdentifier, layers, srs, bbox, width, height, infoFormat);
            Logger.Value.LogInformation("GetFeatureInfo {Url}, hit layers: {Layers}, count: {Count}", displayUrl,
                string.Join(", ", selection.Layers.Select(z => z.Name)), featureCollection.Count);

            return new GetFeatureInfoResult(featureCollection, null, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            displayUrl ??= GetFeatureInfoDisplayUrl(traceIdentifier, layers, srs, bbox, width, height, infoFormat);
            Logger.Value.LogError(e, "请求 {Url} 失败", displayUrl);
            return new GetFeatureInfoResult(null, "InternalError", InternalErrorMessage);
        }
        finally
        {
            selection?.Dispose();
        }
    }

    private async Task<FeatureCollection> GetFeatureInfoAsync(IReadOnlyList<Layer> layers,
        int featureCount,
        string srs,
        Envelope bbox, int width, int height, double x, double y,
        CancellationToken cancellationToken)
    {
        if (layers == null || layers.Count == 0)
        {
            return new FeatureCollection();
        }

        var pixelSensitivity = 10;

        var pixelHeight = (bbox.MaxY - bbox.MinY) / height;
        var pixelWidth = (bbox.MaxX - bbox.MinX) / width;


       //  x = width - x;
        y = height - y;

        var latLon = GeographicUtility.CalculateLatLongFromGrid(bbox, pixelWidth, pixelHeight, (int)x, (int)y);

        var minX = latLon.Lon - pixelSensitivity * pixelWidth;
        var maxX = latLon.Lon + pixelSensitivity * pixelWidth;
        var minY = latLon.Lat - pixelSensitivity * pixelHeight;
        var maxY = latLon.Lat + pixelSensitivity * pixelHeight;

        var featureCollection = new FeatureCollection();
        var totalCount = 0;
        var srid = int.Parse(srs.Replace("EPSG:", ""));
        foreach (var layer in layers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var queryCount = totalCount >= featureCount ? 0 : featureCount - totalCount;

            if (queryCount <= 0)
            {
                break;
            }

            if (layer.Source is not SpatialDatabaseSource spatialDatabaseSource)
            {
                continue;
            }

            var envelope = new Envelope(minX, maxX, minY, maxY);
            var targetEnvelope = envelope.Transform(srid, spatialDatabaseSource.Srid);
            await foreach (var feature in spatialDatabaseSource.GetFeaturesAsync(targetEnvelope, layer.Filter,
                               cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var attributes = new AttributesTable(feature.GetAttributes())
                {
                    { "___layer", layer.Name }
                };
                featureCollection.Add(
                    new NetTopologySuite.Features.Feature(feature.Geometry, attributes));
                totalCount++;
                if (totalCount >= featureCount)
                {
                    break;
                }
            }
        }

        return featureCollection;
    }

    private string GetMapDisplayUrl(string traceIdentifier, string layers,
        string srs, string bbox, int width,
        int height, string format,
        string formatOptions)
    {
        // 不记录原始 Z_FILTER，避免把查询条件或敏感字段写入日志。
        return
            $"[{traceIdentifier}] LAYERS={layers}&FORMAT={format}&SRS={srs}&BBOX={bbox}&WIDTH={width}&HEIGHT={height}&FORMAT_OPTIONS={formatOptions}";
    }

    private string GetFeatureInfoDisplayUrl(string traceIdentifier, string layers,
        string srs, string bbox, int width,
        int height, string infoFormat)
    {
        return
            $"[{traceIdentifier}] LAYERS={layers}&FORMAT={infoFormat}&SRS={srs}&BBOX={bbox}&WIDTH={width}&HEIGHT={height}";
    }
}
