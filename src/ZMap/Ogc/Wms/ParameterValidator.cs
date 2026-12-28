using System.Globalization;

namespace ZMap.Ogc.Wms;

public static class ParameterValidator
{
    private const int MaxMapWidth = RenderLimits.MaxWidth;
    private const int MaxMapHeight = RenderLimits.MaxHeight;
    private const int MaxFeatureCount = 1000;

    /// <summary>验证 GetMap 参数，并解析与原始目标对应的样式和请求过滤。</summary>
    /// <param name="layers">逗号或分号分隔的图层目标。</param>
    /// <param name="srs">空间参考系统。</param>
    /// <param name="bbox">地图范围。</param>
    /// <param name="width">图像宽度。</param>
    /// <param name="height">图像高度。</param>
    /// <param name="format">输出格式。</param>
    /// <param name="styles">与目标一一对应的样式列表；可省略。</param>
    /// <param name="filter">与目标一一对应的请求过滤列表；可省略。</param>
    /// <param name="version"></param>
    /// <returns>可用参数或协议错误。</returns>
    public static ValidateResult VerifyAndBuildWmsGetMapArguments(
        string layers,
        string srs, string bbox,
        int width, int height, string format, string styles, string filter,
        string version = WmsVersion.V111)
    {
        if (!WmsVersion.TryNormalize(version, out var normalizedVersion))
            return new ValidateResult(null, "InvalidVersion", "The requested WMS version is not supported.");
        if (string.IsNullOrWhiteSpace(layers))
        {
            return new ValidateResult(null, "LayerNotDefined", "No layers have been requested");
        }

        if (string.IsNullOrWhiteSpace(format))
        {
            return new ValidateResult(null, "InvalidFormat", "No output map format requested");
        }

        if (string.IsNullOrWhiteSpace(srs))
        {
            return new ValidateResult(null, "InvalidSRS", "No srs requested");
        }

        if (!int.TryParse(srs.Replace("EPSG:", ""), out var srid))
        {
            return new ValidateResult(null, "InvalidSRS", "SRS is not valid");
        }

        if (string.IsNullOrWhiteSpace(bbox))
        {
            return new ValidateResult(null, "MissingBBox", "GetMap requests must include a BBOX parameter");
        }

        var points = bbox.Split(',', StringSplitOptions.RemoveEmptyEntries);
        if (points.Length != 4 || !float.TryParse(points[0], CultureInfo.InvariantCulture, out var x1) ||
            !float.TryParse(points[1], CultureInfo.InvariantCulture, out var y1)
            || !float.TryParse(points[2], CultureInfo.InvariantCulture, out var x2)
            || !float.TryParse(points[3], CultureInfo.InvariantCulture, out var y2))
        {
            return new ValidateResult(null, "InvalidBBox", $"The request bounding box is invalid: {bbox}");
        }

        // float.TryParse 接受 NaN/Infinity；它们会让范围相交判断和坐标变换产生未定义结果。
        if (!float.IsFinite(x1) || !float.IsFinite(y1) || !float.IsFinite(x2) || !float.IsFinite(y2))
        {
            return new ValidateResult(null, "InvalidBBox",
                $"The request bounding box must contain finite numbers: {bbox}");
        }

        if (x2 - x1 <= 0 || y2 - y1 <= 0)
        {
            return new ValidateResult(null, "InvalidBBox", $"The request bounding box has zero area: {bbox}");
        }

        if (!RenderLimits.IsValidSize(width, height))
        {
            return new ValidateResult(
                null, "MissingOrInvalidParameter",
                $"Requested map size is invalid or exceeds the limit. WIDTH must be between 1 and {MaxMapWidth}, " +
                $"HEIGHT must be between 1 and {MaxMapHeight}, and WIDTH*HEIGHT must not exceed " +
                $"{RenderLimits.MaxPixels}. Got WIDTH={width}, HEIGHT={height}");
        }

        var list = new List<(string Group, string Layer)>();
        var layerNames = SplitTargets(layers);
        foreach (var layer in layerNames)
        {
            var layerQuery = layer.Split(':', StringSplitOptions.RemoveEmptyEntries);

            switch (layerQuery.Length)
            {
                case 2:
                    list.Add((layerQuery[0], layerQuery[1]));
                    break;
                case 1:
                    list.Add((null, layerQuery[0]));
                    break;
                default:
                {
                    return new ValidateResult(null, "LayerDefinedError", $"layer defined error {layers}");
                }
            }
        }

        if (list.Count == 0)
        {
            return new ValidateResult(null, "LayerNotDefined", $"can not find layer {layers}");
        }

        var filterList = SplitFilters(filter);
        if (filterList.Length > 0 && filterList.Length != layerNames.Length)
        {
            return new ValidateResult(null, "FilterDefinedError", "filter count not match layer count");
        }

        var styleList = SplitStyles(styles);
        if (styleList.Length > 0 && styleList.Length != layerNames.Length)
        {
            return new ValidateResult(null, "StyleDefinedError", "style count not match layer count");
        }

        var envelope = WmsVersion.Is130(normalizedVersion) && srid == 4326
            ? new Envelope(y1, y2, x1, x2)
            : new Envelope(x1, x2, y1, y2);
        return new ValidateResult(new RequestParameters(envelope, srid, list, styleList, filterList), null, null);
    }

    /// <summary>验证 GetFeatureInfo 参数，并解析与原始目标对应的样式和请求过滤。</summary>
    /// <param name="layers">原始图层目标列表。</param>
    /// <param name="srs">空间参考系统。</param>
    /// <param name="bbox">父地图范围。</param>
    /// <param name="width">父地图像素宽度。</param>
    /// <param name="height">父地图像素高度。</param>
    /// <param name="x">查询点像素 X 坐标；须位于 [0, width) 内。</param>
    /// <param name="y">查询点像素 Y 坐标；须位于 [0, height) 内。</param>
    /// <param name="featureCount">最大返回要素数；须位于 [1, 1000] 内。</param>
    /// <param name="styles">与目标一一对应的样式列表；可省略。</param>
    /// <param name="filter">与目标一一对应的请求过滤列表；可省略。</param>
    /// <param name="infoFormat">请求的响应格式；省略时按 application/json 处理。</param>
    /// <param name="version"></param>
    /// <returns>可用的查询参数或协议错误。</returns>
    public static ValidateResult VerifyAndBuildWmsGetFeatureInfoArguments(
        string layers, string srs, string bbox,
        int width, int height, double x, double y, int featureCount, string styles = null, string filter = null,
        string infoFormat = null, string version = WmsVersion.V111)
    {
        if (!WmsVersion.TryNormalize(version, out var normalizedVersion))
            return new ValidateResult(null, "InvalidVersion", "The requested WMS version is not supported.");
        if (string.IsNullOrEmpty(layers))
        {
            return new ValidateResult(null, "LayerNotDefined", "No layers have been requested");
        }

        if (string.IsNullOrEmpty(srs))
        {
            return new ValidateResult(null, "InvalidSRS", "No srs requested");
        }

        if (!int.TryParse(srs.Replace("EPSG:", ""), out var srid))
        {
            return new ValidateResult(null, "InvalidSRS", "SRS is not valid");
        }

        if (string.IsNullOrEmpty(bbox))
        {
            return new ValidateResult(null, "MissingBBox", "GetFeatureInfo requests must include a BBOX parameter");
        }

        var points = bbox.Split(',', StringSplitOptions.RemoveEmptyEntries);
        if (points.Length != 4 || !float.TryParse(points[0], CultureInfo.InvariantCulture, out var x1) ||
            !float.TryParse(points[1], CultureInfo.InvariantCulture, out var y1)
            || !float.TryParse(points[2], CultureInfo.InvariantCulture, out var x2)
            || !float.TryParse(points[3], CultureInfo.InvariantCulture, out var y2))
        {
            return new ValidateResult(null, "InvalidBBox", $"The request bounding box is invalid: {bbox}");
        }

        // GetFeatureInfo 与 GetMap 共享范围语义：非有限坐标无法计算查询窗口。
        if (!float.IsFinite(x1) || !float.IsFinite(y1) || !float.IsFinite(x2) || !float.IsFinite(y2))
        {
            return new ValidateResult(null, "InvalidBBox",
                $"The request bounding box must contain finite numbers: {bbox}");
        }

        if (x2 - x1 <= 0 || y2 - y1 <= 0)
        {
            return new ValidateResult(null, "InvalidBBox", $"The request bounding box has zero area: {bbox}");
        }

        if (!RenderLimits.IsValidSize(width, height))
        {
            return new ValidateResult(null, "MissingOrInvalidParameter",
                $"Requested map size is invalid or exceeds the limit. WIDTH must be between 1 and {MaxMapWidth}, " +
                $"HEIGHT must be between 1 and {MaxMapHeight}, and WIDTH*HEIGHT must not exceed " +
                $"{RenderLimits.MaxPixels}. Got WIDTH={width}, HEIGHT={height}");
        }

        if (x < 0 || y < 0 || x >= width || y >= height)
        {
            return new ValidateResult(null, "InvalidPoint",
                $"The requested pixel coordinate is outside the map. X must be between 0 and {width - 1}, " +
                $"and Y must be between 0 and {height - 1}.");
        }

        if (featureCount <= 0 || featureCount > MaxFeatureCount)
        {
            return new ValidateResult(null, "InvalidFeatureCount",
                $"FEATURE_COUNT must be between 1 and {MaxFeatureCount}. Got FEATURE_COUNT={featureCount}.");
        }

        // 当前服务只生成 GeoJSON（application/json）；不支持的 INFO_FORMAT 必须明确失败，
        // 不能返回与请求格式不一致的空成功响应。
        if (!string.IsNullOrWhiteSpace(infoFormat) &&
            !string.Equals(infoFormat, "application/json", StringComparison.OrdinalIgnoreCase))
        {
            return new ValidateResult(null, "InvalidFormat",
                "The requested INFO_FORMAT is not supported. Use application/json.");
        }

        var list = new List<(string Group, string Layer)>();
        var layerNames = SplitTargets(layers);
        foreach (var layer in layerNames)
        {
            var layerQuery = layer.Split(':', StringSplitOptions.RemoveEmptyEntries);

            switch (layerQuery.Length)
            {
                case 2:
                    list.Add((layerQuery[0], layerQuery[1]));

                    break;
                case 1:
                    list.Add((null, layerQuery[0]));
                    break;
                default:
                {
                    // todo: 重新描述错误
                    return new ValidateResult(null, "LayerNotDefined", $"Could not find layer {layer}");
                }
            }
        }

        if (list.Count == 0)
        {
            return new ValidateResult(null, "LayerNotDefined", $"Could not find layer {layers}");
        }

        var filterList = SplitFilters(filter);
        if (filterList.Length > 0 && filterList.Length != layerNames.Length)
        {
            return new ValidateResult(null, "FilterDefinedError", "filter count not match layer count");
        }

        var styleList = SplitStyles(styles);
        if (styleList.Length > 0 && styleList.Length != layerNames.Length)
        {
            return new ValidateResult(null, "StyleDefinedError", "style count not match layer count");
        }

        var envelope = WmsVersion.Is130(normalizedVersion) && srid == 4326
            ? new Envelope(y1, y2, x1, x2)
            : new Envelope(x1, x2, y1, y2);
        return new ValidateResult(new RequestParameters(envelope, srid, list, styleList, filterList), null, null);
    }

    private static string[] SplitTargets(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return [];
        }

        // WMS 标准使用逗号；保留分号作为旧客户端兼容分隔符。
        return value.Contains(';')
            ? value.Split(';', StringSplitOptions.RemoveEmptyEntries)
            : value.Split(',', StringSplitOptions.RemoveEmptyEntries);
    }

    private static string[] SplitStyles(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return [];
        }

        // 样式与原始目标一一对应，空项表示该目标使用默认样式。
        return value.Contains(';')
            ? value.Split(';')
            : value.Split(',');
    }

    private static string[] SplitFilters(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return [];
        }

        // JSON 过滤器自身包含逗号，因此仅使用分号分隔多目标过滤。
        return value.Split(';');
    }
}
