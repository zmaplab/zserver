namespace ZMap;

/// <summary>按发布配置判断目标是否允许某个 OGC 服务，供协议选择与能力文档共用。</summary>
public static class ServiceTypeExtensions
{
    /// <summary>判断图层是否允许指定服务。</summary>
    /// <param name="layer">已发布的图层配置。</param>
    /// <param name="service">请求所属的服务类型。</param>
    /// <returns>未显式声明服务、或声明集合包含该服务时为 true；显式声明非空且不包含时为 false。</returns>
    /// <exception cref="ArgumentNullException">图层为空。</exception>
    public static bool IsPublishedFor(this Layer layer, ServiceType service)
    {
        ArgumentNullException.ThrowIfNull(layer);
        return layer.Services == null || layer.Services.Count == 0 || layer.Services.Contains(service);
    }

    /// <summary>判断图层组自身是否允许指定服务；成员仍需独立判断。</summary>
    /// <param name="layerGroup">已发布的图层组配置。</param>
    /// <param name="service">请求所属的服务类型。</param>
    /// <returns>未显式声明服务、或声明集合包含该服务时为 true；显式声明非空且不包含时为 false。</returns>
    /// <exception cref="ArgumentNullException">图层组为空。</exception>
    public static bool IsPublishedFor(this LayerGroup layerGroup, ServiceType service)
    {
        ArgumentNullException.ThrowIfNull(layerGroup);
        return layerGroup.Services == null || layerGroup.Services.Count == 0 ||
               layerGroup.Services.Contains(service);
    }
}
