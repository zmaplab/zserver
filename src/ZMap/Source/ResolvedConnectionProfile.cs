using System;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using ZMap.Model;

namespace ZMap.Source;

/// <summary>
/// 解析后的连接档案运行时对象，持有连接字符串并生成稳定池身份。
/// </summary>
/// <remarks>
/// <para>
/// 该对象由 <c>SourceCatalogStore</c> 创建，按档案标识在候选快照内复用；
/// 同一档案的多个数据集共享一个实例，避免重复创建物理池。
/// </para>
/// <para>
/// <see cref="ConnectionString"/> 含凭据，只能传给驱动/Provider；
/// 禁止写入日志、异常消息、缓存键或 <see cref="ToString"/>。
/// </para>
/// </remarks>
public sealed class ResolvedConnectionProfile : IDisposable
{
    private int _disposed;

    /// <summary>
    /// 创建已解析的连接档案。
    /// </summary>
    /// <param name="profileId">档案标识；用于池身份与诊断，不得为空。</param>
    /// <param name="provider">Provider 标识；不得为空。</param>
    /// <param name="connectionString">已包含凭据的连接字符串；不得为空，禁止记录。</param>
    /// <param name="isLegacy">是否来自旧版 <c>connectionString</c> 配置。</param>
    /// <param name="pooling">池配置；为 null 时使用默认值。</param>
    /// <param name="connectionTimeout">连接超时；可为 null。</param>
    /// <param name="commandTimeout">命令超时；可为 null。</param>
    /// <param name="sslMode">SSL 模式；可为空。</param>
    public ResolvedConnectionProfile(string profileId, string provider, string connectionString, bool isLegacy,
        PoolingOptions pooling = null, TimeSpan? connectionTimeout = null, TimeSpan? commandTimeout = null,
        string sslMode = null)
    {
        if (string.IsNullOrWhiteSpace(profileId))
        {
            throw new ArgumentException("Profile id is required.", nameof(profileId));
        }

        if (string.IsNullOrWhiteSpace(provider))
        {
            throw new ArgumentException("Provider is required.", nameof(provider));
        }

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("Connection string is required.", nameof(connectionString));
        }

        ProfileId = profileId;
        Provider = provider;
        IsLegacy = isLegacy;
        ConnectionString = connectionString;
        Pooling = pooling ?? new PoolingOptions();
        ConnectionTimeout = connectionTimeout;
        CommandTimeout = commandTimeout;
        SslMode = sslMode;
        Identity = ComputeIdentity(profileId, provider, connectionString);
    }

    /// <summary>
    /// 档案标识。
    /// </summary>
    public string ProfileId { get; }

    /// <summary>
    /// Provider 标识，例如 <c>postgis</c>。
    /// </summary>
    public string Provider { get; }

    /// <summary>
    /// 由档案与凭据内容计算的稳定摘要，只用于池身份与诊断，不可逆。
    /// </summary>
    public string Identity { get; }

    /// <summary>
    /// 是否来自旧版连接字符串配置；旧版档案不进入持久化模型。
    /// </summary>
    public bool IsLegacy { get; }

    /// <summary>
    /// 连接字符串；含凭据，仅在驱动/Provider 内部使用。
    /// </summary>
    internal string ConnectionString { get; }

    /// <summary>
    /// 池配置。
    /// </summary>
    public PoolingOptions Pooling { get; }

    /// <summary>
    /// 连接超时。
    /// </summary>
    public TimeSpan? ConnectionTimeout { get; }

    /// <summary>
    /// 命令超时。
    /// </summary>
    public TimeSpan? CommandTimeout { get; }

    /// <summary>
    /// SSL 模式。
    /// </summary>
    public string SslMode { get; }

    /// <summary>
    /// 释放档案；首版连接池由 Provider 持有，本方法只标记状态。
    /// </summary>
    public void Dispose()
    {
        Interlocked.Exchange(ref _disposed, 1);
    }

    /// <summary>
    /// 返回脱敏诊断文本，不包含连接字符串或凭据。
    /// </summary>
    /// <returns>只包含档案标识、Provider、池身份与是否旧版的文本。</returns>
    public override string ToString()
    {
        return "ResolvedConnectionProfile { ProfileId = " + ProfileId + ", Provider = " + Provider +
               ", Identity = " + Identity + ", IsLegacy = " + IsLegacy + " }";
    }

    private static string ComputeIdentity(string profileId, string provider, string connectionString)
    {
        var payload = $"{profileId}\n{provider}\n{connectionString}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(hash);
    }
}
