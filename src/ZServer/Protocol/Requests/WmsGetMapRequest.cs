using ZMap.Ogc.Wms;

namespace ZServer.Protocol;

/// <summary>WMS GetMap 的强类型内部请求。</summary>
public sealed record WmsGetMapRequest
{
    /// <summary>请求的图层目标列表。</summary>
    public string Layers { get; init; }

    /// <summary>与目标对应的样式列表。</summary>
    public string Styles { get; init; }

    /// <summary>已按 WMS 版本规范化的坐标系参数。</summary>
    public string Srs { get; init; }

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

    /// <summary>时间参数；首版不参与渲染。</summary>
    public int Time { get; init; }

    /// <summary>输出格式选项。</summary>
    public string FormatOptions { get; init; }

    /// <summary>与目标对应的请求过滤。</summary>
    public string Filter { get; init; }

    /// <summary>是否绘制边框。</summary>
    public bool Bordered { get; init; }

    /// <summary>缓冲区大小。</summary>
    public int Buffer { get; init; }

    /// <summary>客户端指定的比例尺分母。</summary>
    public string ScaleDenominator { get; init; }

    /// <summary>WMS 版本。</summary>
    public string Version { get; init; } = WmsVersion.V111;

    /// <summary>请求跟踪标识，用于日志和兼容适配。</summary>
    public string TraceIdentifier { get; init; }
}
