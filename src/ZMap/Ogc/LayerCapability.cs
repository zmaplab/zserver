namespace ZMap.Ogc;

/// <summary>能力文档可发布的已配置目标；只包含通过发布服务规则的数据，授权在文档生成时另行过滤。</summary>
/// <param name="Name">图层或图层组的配置名称，用于显示标题。</param>
/// <param name="RequestName">客户端实际可用于 LAYERS/LAYER 参数的可请求名称；图层组在存在资源组时带资源组前缀。</param>
/// <param name="ResourceId">成员或图层用于授权的资源标识。</param>
/// <param name="Queryable">是否由可查询的矢量数据源支持。</param>
/// <param name="StyleIds">该目标可公开的已发布样式标识。</param>
/// <param name="Srids">该目标能够投影的空间参考系统编号。</param>
/// <param name="Members">图层组展开后的成员；直接图层为空。</param>
public sealed record LayerCapability(
    string Name,
    string RequestName,
    string ResourceId,
    bool Queryable,
    IReadOnlyList<string> StyleIds,
    IReadOnlyList<int> Srids,
    IReadOnlyList<LayerCapability> Members);
