namespace ZServer.Protocol;

/// <summary>WMTS/XYZ 瓦片请求的强类型内部参数。</summary>
public sealed record WmtsGetTileRequest
{
    /// <summary>请求的图层目标列表。</summary>
    public string Layers { get; init; }

    /// <summary>与目标对应的样式列表。</summary>
    public string Styles { get; init; }

    /// <summary>输出格式。</summary>
    public string Format { get; init; }

    /// <summary>网格集名称。</summary>
    public string TileMatrixSet { get; init; }

    /// <summary>瓦片矩阵标识。</summary>
    public string TileMatrix { get; init; }

    /// <summary>瓦片行号。</summary>
    public int TileRow { get; init; }

    /// <summary>瓦片列号。</summary>
    public int TileCol { get; init; }

    /// <summary>与目标对应的请求过滤。</summary>
    public string Filter { get; init; }

    /// <summary>是否绘制边框。</summary>
    public bool Bordered { get; init; }

    /// <summary>请求跟踪标识，用于日志和兼容适配。</summary>
    public string TraceIdentifier { get; init; }
}
