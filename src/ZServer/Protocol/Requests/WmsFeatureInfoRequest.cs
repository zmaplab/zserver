using ZMap.Ogc.Wms;

namespace ZServer.Protocol;

/// <summary>WMS GetFeatureInfo 的强类型内部请求。</summary>
public sealed record WmsFeatureInfoRequest
{
    /// <summary>查询的图层目标列表。</summary>
    public string Layers { get; init; }

    /// <summary>已按 WMS 版本规范化的坐标系参数。</summary>
    public string Srs { get; init; }

    /// <summary>父地图范围字符串。</summary>
    public string BoundingBox { get; init; }

    /// <summary>父地图像素宽度。</summary>
    public int Width { get; init; }

    /// <summary>父地图像素高度。</summary>
    public int Height { get; init; }

    /// <summary>信息响应格式。</summary>
    public string InfoFormat { get; init; }

    /// <summary>最大返回要素数量。</summary>
    public int FeatureCount { get; init; }

    /// <summary>点击像素横坐标。</summary>
    public double X { get; init; }

    /// <summary>点击像素纵坐标。</summary>
    public double Y { get; init; }

    /// <summary>与目标对应的样式列表。</summary>
    public string Styles { get; init; }

    /// <summary>与目标对应的请求过滤。</summary>
    public string Filter { get; init; }

    /// <summary>WMS 版本。</summary>
    public string Version { get; init; } = WmsVersion.V111;

    /// <summary>请求跟踪标识，用于日志和兼容适配。</summary>
    public string TraceIdentifier { get; init; }
}
