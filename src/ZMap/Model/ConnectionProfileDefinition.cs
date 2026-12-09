using System;
using System.Collections.Immutable;

namespace ZMap.Model;

/// <summary>
/// 连接池配置定义。
/// </summary>
/// <remarks>
/// 该类型只描述配置意图，不创建连接池；连接池由数据源 Provider 按
/// <see cref="ConnectionProfileDefinition.Id"/> 的稳定身份复用。
/// </remarks>
public sealed record PoolingOptions
{
    /// <summary>
    /// 是否启用连接池；默认启用。
    /// </summary>
    public bool Enabled { get; init; } = true;

    /// <summary>
    /// 最小连接池大小；为 null 表示交给驱动默认值，非 null 时必须大于等于 0。
    /// </summary>
    public int? MinPoolSize { get; init; }

    /// <summary>
    /// 最大连接池大小；为 null 表示交给驱动默认值，非 null 时必须大于 0 且不小于最小池大小。
    /// </summary>
    public int? MaxPoolSize { get; init; }
}

/// <summary>
/// 数据库连接档案定义，描述结构化连接参数而不保存明文密码。
/// </summary>
/// <remarks>
/// <para>
/// 密码只以 <see cref="PasswordSecretRef"/> 引用形式存在；运行时由
/// <c>ISecretResolver</c> 解析，解析结果不得写回模型、日志或异常消息。
/// </para>
/// <para>
/// 不提供 <c>Password</c> 属性，避免调用方误把凭据放入可序列化模型。
/// </para>
/// </remarks>
public sealed record ConnectionProfileDefinition
{
    /// <summary>
    /// 连接档案标识；在全部配置文档中必须唯一且非空。
    /// </summary>
    public string Id { get; init; }

    /// <summary>
    /// Provider 标识；必须非空，具体可用值由数据源 Provider 注册表校验。
    /// </summary>
    public string Provider { get; init; }

    /// <summary>
    /// 数据库主机名或地址；必须非空。
    /// </summary>
    public string Host { get; init; }

    /// <summary>
    /// 数据库端口；必须在 1 到 65535 之间。
    /// </summary>
    public int Port { get; init; }

    /// <summary>
    /// 数据库名称；必须非空。
    /// </summary>
    public string Database { get; init; }

    /// <summary>
    /// 登录用户名；必须非空。
    /// </summary>
    public string Username { get; init; }

    /// <summary>
    /// 密码引用；指向进程环境变量或外部密钥，必须非空。
    /// </summary>
    public string PasswordSecretRef { get; init; }

    /// <summary>
    /// 连接池配置；不得为 null。
    /// </summary>
    public PoolingOptions Pooling { get; init; } = new();

    /// <summary>
    /// 建立连接超时；为 null 表示使用驱动默认值，非 null 时必须大于零。
    /// </summary>
    public TimeSpan? ConnectionTimeout { get; init; }

    /// <summary>
    /// 命令执行超时；为 null 表示使用驱动默认值，非 null 时必须大于零。
    /// </summary>
    public TimeSpan? CommandTimeout { get; init; }

    /// <summary>
    /// SSL 模式；空字符串表示交给驱动默认值，非空时必须是支持的枚举名。
    /// </summary>
    public string SslMode { get; init; }

    /// <summary>
    /// Provider 专属附加选项；键和值都必须非空，具体允许项由 Provider 校验。
    /// </summary>
    public ImmutableDictionary<string, string> Options { get; init; } =
        ImmutableDictionary<string, string>.Empty;

    /// <summary>
    /// 返回脱敏后的诊断文本，不包含密钥引用值。
    /// </summary>
    /// <returns>只包含标识、Provider、主机、端口与数据库名的文本。</returns>
    public override string ToString()
    {
        return $"ConnectionProfileDefinition {{ Id = {Id}, Provider = {Provider}, Host = {Host}, " +
               $"Port = {Port}, Database = {Database}, Username = {Username}, PasswordSecretRef = *** }}";
    }
}
