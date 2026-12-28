using System.Collections.Immutable;
using ZMap.Model;

namespace ZMap.Runtime;

/// <summary>
/// Engine-facing 不可变图层定义，仅包含运行时渲染、查询和能力发布需要的字段。
/// </summary>
/// <param name="Id">图层标识。</param>
/// <param name="Name">图层名称。</param>
/// <param name="ResourceGroup">所属运行时资源分组；无实际分组时为 null。</param>
/// <param name="AuthorizationResourceId">图层独立授权身份；为空时使用 <paramref name="Id"/>。</param>
/// <param name="DataBinding">运行时查询绑定配置。</param>
/// <param name="AvailableStyles">已解析的可用样式列表。</param>
/// <param name="DefaultStyle">默认样式；可为 null。</param>
/// <param name="Envelope">图层覆盖范围；为空时使用数据源范围。</param>
/// <param name="VisibleLimit">图层可见范围。</param>
/// <param name="Services">协议服务白名单；空集合表示不限制。</param>
/// <param name="Enabled">是否启用。</param>
/// <param name="Source">运行时数据源绑定。</param>
public sealed record RuntimeLayerDefinition(
    string Id,
    string Name,
    RuntimeResourceGroup ResourceGroup,
    string AuthorizationResourceId,
    LayerDataBinding DataBinding,
    ImmutableArray<RuntimeStyle> AvailableStyles,
    RuntimeStyle DefaultStyle,
    ModelExtent? Envelope,
    VisibleLimit? VisibleLimit,
    ImmutableHashSet<ServiceType> Services,
    bool Enabled,
    RuntimeSourceBinding Source);
