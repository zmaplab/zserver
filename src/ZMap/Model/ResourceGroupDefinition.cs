namespace ZMap.Model;

/// <summary>
/// 资源分组定义，用于把图层与图层组归入同一命名空间并生成协议请求名称。
/// </summary>
/// <remarks>
/// 资源分组只保存元数据，不持有运行时资源；协议层按
/// <c>资源组:图层名称</c> 生成 <c>RequestName</c>。
/// </remarks>
public sealed record ResourceGroupDefinition
{
    /// <summary>
    /// 资源分组标识；在全部配置文档中必须唯一且非空。
    /// </summary>
    public string Id { get; init; }

    /// <summary>
    /// 资源分组名称；用于能力文档展示，必须非空。
    /// </summary>
    public string Name { get; init; }

    /// <summary>是否使用旧配置中的资源标识进行权限检查。</summary>
    public bool UsesLegacyAuthorizationId { get; init; }

    /// <summary>旧配置显式指定的权限资源标识；为空时使用图层名称。</summary>
    public string LegacyAuthorizationId { get; init; }

    /// <summary>
    /// 资源分组描述；可为空。
    /// </summary>
    public string Description { get; init; }
}
