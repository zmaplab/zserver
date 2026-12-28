using System.Collections.Immutable;
using ZMap.Model;

namespace ZMap.Runtime;

/// <summary>
/// Engine-facing 不可变图层组定义。
/// </summary>
/// <param name="Id">图层组标识。</param>
/// <param name="Name">图层组名称。</param>
/// <param name="ResourceGroup">所属运行时资源分组。</param>
/// <param name="AuthorizationResourceId">图层组独立授权身份；为空时使用请求名。</param>
/// <param name="LayerIds">按配置顺序排列的成员图层标识。</param>
/// <param name="Services">协议服务白名单；空集合表示不限制。</param>
/// <param name="Envelope">组覆盖范围；为空时由成员推导。</param>
/// <param name="CoordinateSystems">声明的坐标系列表；当前由成员推导。</param>
/// <param name="Opaque">是否声明不透明；为空按 false 处理。</param>
/// <param name="VisibleLimit">组可见范围。</param>
/// <param name="Enabled">是否启用。</param>
public sealed record RuntimeLayerGroupDefinition(
    string Id,
    string Name,
    RuntimeResourceGroup ResourceGroup,
    string AuthorizationResourceId,
    ImmutableArray<string> LayerIds,
    ImmutableHashSet<ServiceType> Services,
    ModelExtent? Envelope,
    ImmutableArray<int> CoordinateSystems,
    bool? Opaque,
    VisibleLimit? VisibleLimit,
    bool Enabled);
