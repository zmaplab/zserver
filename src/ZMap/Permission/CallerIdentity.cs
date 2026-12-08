namespace ZMap.Permission;

/// <summary>经过宿主认证后用于内部授权的调用者身份；不写入领域对象、日志或缓存键。</summary>
/// <param name="UserId">认证方案提供的用户标识；Token 方案下可能是共享令牌本身，因此不可直接记录。</param>
/// <param name="Scheme">产生该身份的认证方案。</param>
/// <param name="AccessToken">可转发给权限服务的 OAuth/令牌凭据；没有时为 null。</param>
/// <param name="GatewayIdentity">可信网关已经验证的用户信息；没有时为 null。</param>
public sealed record CallerIdentity(string UserId, string Scheme, string AccessToken = null,
    string GatewayIdentity = null)
{
    /// <summary>是否包含可用于调用外部权限服务的凭据。</summary>
    public bool HasCredential => !string.IsNullOrEmpty(AccessToken) || !string.IsNullOrEmpty(GatewayIdentity);

    /// <summary>输出不含用户标识和凭据原文的诊断文本，避免记录或序列化时泄漏认证材料。</summary>
    /// <returns>只包含认证方案与凭据存在性的描述。</returns>
    public override string ToString()
        => $"CallerIdentity {{ Scheme = {Scheme ?? "<none>"}, HasUserId = {!string.IsNullOrEmpty(UserId)}, " +
           $"HasCredential = {HasCredential} }}";
}

/// <summary>读取当前调用者身份；HTTP 宿主和独立 silo 分别提供实现。</summary>
public interface ICallerIdentityAccessor
{
    /// <summary>取得当前调用者；请求未认证或身份未传播时返回 null。</summary>
    /// <returns>调用者身份或 null。</returns>
    ValueTask<CallerIdentity> GetAsync();
}

/// <summary>Orleans RequestContext 中传播身份时使用的键；值均为普通字符串。</summary>
public static class CallerContextKeys
{
    /// <summary>认证方案提供的用户标识。</summary>
    public const string UserId = "zserver.caller.user";

    /// <summary>认证方案名称。</summary>
    public const string Scheme = "zserver.caller.scheme";

    /// <summary>可转发给权限服务的令牌。</summary>
    public const string AccessToken = "zserver.caller.token";

    /// <summary>可信网关用户信息。</summary>
    public const string GatewayIdentity = "zserver.caller.gateway";
}
