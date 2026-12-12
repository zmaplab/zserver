namespace ZServer;

public class ServerOptions
{
    /// <summary>
    /// 配置缓存的时间
    /// </summary>
    public int ConfigurationCacheTtl { get; set; } = 10;

    /// <summary>
    /// 是否启用基于 RuntimeSnapshot/RenderService 的 WMS GetMap 路径。
    /// 默认关闭，便于在完成像素基线和真实数据源验证前保留旧路径。
    /// </summary>
    public bool UseRuntimeWms { get; set; }

    /// <summary>是否启用基于 RuntimeSnapshot/RenderService 的 WMTS/XYZ 瓦片路径。</summary>
    public bool UseRuntimeWmts { get; set; }
}
