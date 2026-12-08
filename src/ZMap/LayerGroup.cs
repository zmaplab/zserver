namespace ZMap;

public class LayerGroup
{
    /// <summary>
    /// 资源分组
    /// </summary>
    public ResourceGroup ResourceGroup { get; set; }

    /// <summary>
    /// 名称
    /// </summary>
    public string Name { get; set; }

    /// <summary>
    /// 图层列表
    /// </summary>
    public List<Layer> Layers { get; set; }

    /// <summary>
    /// 开启的地图服务
    /// </summary>
    public HashSet<ServiceType> Services { get; set; }

    /// <summary>图层组是否参与发布和请求；禁用时不出现在能力文档，也不能被请求。</summary>
    public bool Enabled { get; set; } = true;

    public LayerGroup Clone()
    {
        var layerGroup = new LayerGroup
        {
            Name = Name,
            Services = Services,
            Enabled = Enabled,
            ResourceGroup = ResourceGroup,
            Layers = new List<Layer>()
        };

        if (Layers == null)
        {
            return layerGroup;
        }

        try
        {
            foreach (var layer in Layers)
                layerGroup.Layers.Add(layer.Clone());
            return layerGroup;
        }
        catch
        {
            foreach (var layer in layerGroup.Layers)
                ResourceDisposal.DisposeSafely(layer.Source);
            throw;
        }
    }
}
