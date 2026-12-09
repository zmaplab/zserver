using System;
using System.Collections.Immutable;

namespace ZMap.Model;

/// <summary>
/// 远程端点认证配置，只保存认证方案与密钥引用。
/// </summary>
public sealed record RemoteAuthentication
{
    /// <summary>
    /// 认证方案，例如 <c>Bearer</c>；必须非空。
    /// </summary>
    public string Scheme { get; init; }

    /// <summary>
    /// 认证密钥引用；必须非空，解析后的密钥不得写入日志或缓存键。
    /// </summary>
    public string SecretRef { get; init; }

    /// <summary>
    /// 返回脱敏后的诊断文本，不包含密钥引用值。
    /// </summary>
    /// <returns>只包含认证方案与占位符的文本。</returns>
    public override string ToString()
    {
        return $"RemoteAuthentication {{ Scheme = {Scheme}, SecretRef = *** }}";
    }
}

/// <summary>
/// 远程端点重试策略。
/// </summary>
public sealed record RemoteRetryPolicy
{
    /// <summary>
    /// 最大尝试次数；必须大于等于 1。
    /// </summary>
    public int MaxAttempts { get; init; } = 1;

    /// <summary>
    /// 首次重试延迟；必须大于等于零。
    /// </summary>
    public TimeSpan InitialDelay { get; init; } = TimeSpan.Zero;

    /// <summary>
    /// 是否对 404 响应重试；默认不重试。
    /// </summary>
    public bool RetryNotFound { get; init; }
}

/// <summary>
/// 远程端点响应缓存策略。
/// </summary>
public sealed record RemoteCachePolicy
{
    /// <summary>
    /// 是否启用响应缓存；默认关闭。
    /// </summary>
    public bool Enabled { get; init; }

    /// <summary>
    /// 缓存有效期；启用缓存时若提供必须大于零，关闭时忽略。
    /// </summary>
    public TimeSpan? Ttl { get; init; }
}

/// <summary>
/// 远程端点档案定义，限制远端数据源的基地址、认证、超时、重试与响应缓存。
/// </summary>
/// <remarks>
/// 档案只描述访问策略，不发起请求；实际 HTTP 客户端由 Provider 按档案身份创建，
/// 并受 <c>sourceSecurity.allowedRemoteEndpoints</c> 二次约束。
/// </remarks>
public sealed record RemoteEndpointProfileDefinition
{
    /// <summary>
    /// 端点档案标识；在全部配置文档中必须唯一且非空。
    /// </summary>
    public string Id { get; init; }

    /// <summary>
    /// 基地址；必须是绝对 http/https URI。
    /// </summary>
    public Uri BaseUri { get; init; }

    /// <summary>
    /// 认证配置；为 null 表示匿名访问。
    /// </summary>
    public RemoteAuthentication Authentication { get; init; }

    /// <summary>
    /// 建立连接超时；为 null 表示使用客户端默认值，非 null 时必须大于零。
    /// </summary>
    public TimeSpan? ConnectTimeout { get; init; }

    /// <summary>
    /// 单次请求超时；为 null 表示使用客户端默认值，非 null 时必须大于零。
    /// </summary>
    public TimeSpan? RequestTimeout { get; init; }

    /// <summary>
    /// 每个服务器允许的最大并发连接数；为 null 表示使用客户端默认值，非 null 时必须大于零。
    /// </summary>
    public int? MaxConnectionsPerServer { get; init; }

    /// <summary>
    /// 重试策略；不得为 null。
    /// </summary>
    public RemoteRetryPolicy RetryPolicy { get; init; } = new();

    /// <summary>
    /// 代理地址；可为空，非空时不得包含换行符。
    /// </summary>
    public string Proxy { get; init; }

    /// <summary>
    /// 响应缓存策略；不得为 null。
    /// </summary>
    public RemoteCachePolicy CachePolicy { get; init; } = new();

    /// <summary>
    /// 附加请求头；键非空、值不得包含 CR/LF，具体允许项由 Provider 校验。
    /// </summary>
    public ImmutableDictionary<string, string> Headers { get; init; } =
        ImmutableDictionary<string, string>.Empty;

    /// <summary>
    /// 返回脱敏后的诊断文本，不包含认证引用、代理凭据或基地址中的用户信息与查询。
    /// </summary>
    /// <returns>仅包含标识、协议与主机、认证方案、超时、连接数、重试/缓存策略及请求头数量的文本。</returns>
    public override string ToString()
    {
        var baseUri = BaseUri == null
            ? "null"
            : BaseUri.IsAbsoluteUri
                ? BaseUri.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped)
                : "***";
        var authentication = Authentication == null ? "none" : Authentication.Scheme;
        return $"RemoteEndpointProfileDefinition {{ Id = {Id}, BaseUri = {baseUri}, " +
               $"Authentication = {authentication}, ConnectTimeout = {ConnectTimeout}, " +
               $"RequestTimeout = {RequestTimeout}, MaxConnectionsPerServer = {MaxConnectionsPerServer}, " +
               $"RetryPolicy = {RetryPolicy}, CachePolicy = {CachePolicy}, " +
               $"Proxy = {(string.IsNullOrWhiteSpace(Proxy) ? "none" : "***")}, Headers = {Headers?.Count ?? 0} }}";
    }
}
