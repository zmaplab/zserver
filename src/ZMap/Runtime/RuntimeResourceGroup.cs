namespace ZMap.Runtime;

/// <summary>运行时资源分组元数据，仅保留命名与父子授权所需字段。</summary>
/// <param name="Id">资源分组标识。</param>
/// <param name="Name">资源分组名称。</param>
/// <param name="AuthorizationResourceId">独立授权身份；为空时使用 <paramref name="Id"/>。</param>
/// <param name="Description">资源分组描述；可为空。</param>
public sealed record RuntimeResourceGroup(
    string Id,
    string Name,
    string AuthorizationResourceId,
    string Description);
