namespace ZMap.Ogc;

/// <summary>一个原始协议目标的图层、资源组、样式和请求过滤。</summary>
/// <param name="ResourceGroup">显式资源组名称；直接访问全局唯一图层时为空。</param>
/// <param name="Layer">图层或图层组名称。</param>
/// <param name="Style">与原始目标对应的请求样式；空值使用默认样式。</param>
/// <param name="Filter">与原始目标对应的请求附加过滤；空值表示未提供。</param>
public record LayerQuery(
    string ResourceGroup,
    string Layer,
    string Style,
    string Filter = null);
