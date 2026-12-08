namespace ZServer.Permission;

/// <summary>外部权限服务配置。</summary>
public class PermissionOptions
{
    /// <summary>外部授权接口地址；为空时保持开放模式。</summary>
    public string PermissionApi { get; set; }
}
