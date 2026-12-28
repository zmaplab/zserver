namespace ZServer.API.Handlers;

/// <summary>WMTS HTTP 参数绑定对象，由处理器按协议操作转换为强类型协议请求。</summary>
public sealed record WmtsHttpRequest
{
    /// <summary>WMTS 操作名称，例如 GetCapabilities 或 GetTile。</summary>
    public string Request { get; init; } = "GetTile";

    /// <summary>图层目标列表。</summary>
    public string Layers { get; init; }

    /// <summary>样式列表。</summary>
    public string Styles { get; init; }

    /// <summary>瓦片矩阵标识。</summary>
    public string TileMatrix { get; init; }

    /// <summary>输出格式。</summary>
    public string Format { get; init; } = "image/png";

    /// <summary>网格集名称。</summary>
    public string TileMatrixSet { get; init; } = "EPSG:4326";

    /// <summary>请求过滤参数。</summary>
    public string Filter { get; init; }

    /// <summary>是否绘制边框。</summary>
    public bool Bordered { get; init; }

    /// <summary>WMTS 版本。</summary>
    public string Version { get; init; } = "1.0.0";

    /// <summary>瓦片行号。</summary>
    public int? TileRow { get; init; }

    /// <summary>瓦片列号。</summary>
    public int? TileCol { get; init; }
}
