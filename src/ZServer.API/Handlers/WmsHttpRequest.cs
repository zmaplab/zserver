namespace ZServer.API.Handlers;

/// <summary>WMS HTTP 参数绑定对象，由处理器按协议操作转换为强类型协议请求。</summary>
public sealed record WmsHttpRequest
{
    /// <summary>WMS 操作名称，例如 GetMap、GetFeatureInfo 或 GetCapabilities。</summary>
    public string Request { get; init; }

    /// <summary>图层目标列表。</summary>
    public string Layers { get; init; }

    /// <summary>样式列表。</summary>
    public string Styles { get; init; }

    /// <summary>SRS 参数。</summary>
    public string Srs { get; init; }

    /// <summary>WMS 1.3.0 CRS 参数。</summary>
    public string Crs { get; init; }

    /// <summary>地图范围字符串。</summary>
    public string BoundingBox { get; init; }

    /// <summary>输出图片宽度。</summary>
    public int Width { get; init; }

    /// <summary>输出图片高度。</summary>
    public int Height { get; init; }

    /// <summary>输出格式。</summary>
    public string Format { get; init; }

    /// <summary>是否请求透明背景。</summary>
    public bool Transparent { get; init; }

    /// <summary>背景色。</summary>
    public string BackgroundColor { get; init; }

    /// <summary>时间参数。</summary>
    public int Time { get; init; }

    /// <summary>请求过滤参数。</summary>
    public string Filter { get; init; }

    /// <summary>格式选项。</summary>
    public string FormatOptions { get; init; }

    /// <summary>异常响应格式参数。</summary>
    public string Exceptions { get; init; }

    /// <summary>GetFeatureInfo 响应格式。</summary>
    public string InfoFormat { get; init; }

    /// <summary>点击像素横坐标。</summary>
    public float X { get; init; }

    /// <summary>点击像素纵坐标。</summary>
    public float Y { get; init; }

    /// <summary>最大返回要素数量。</summary>
    public int FeatureCount { get; init; } = 1;

    /// <summary>缓冲区大小。</summary>
    public int Buffer { get; init; }

    /// <summary>是否绘制边框。</summary>
    public bool Bordered { get; init; }

    /// <summary>客户端指定比例尺分母。</summary>
    public string ScaleDenominator { get; init; }

    /// <summary>WMS 版本。</summary>
    public string Version { get; init; } = "1.1.1";

    /// <summary>WMS 1.3.0 像素横坐标。</summary>
    public float? I { get; init; }

    /// <summary>WMS 1.3.0 像素纵坐标。</summary>
    public float? J { get; init; }
}
