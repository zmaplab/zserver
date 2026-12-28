using Orleans;

namespace ZServer.Grains.Configuration;

/// <summary>ConfigurationGrain 的轻量持久化状态，仅保存管理权租约与已发布配置元数据。</summary>
[GenerateSerializer]
public sealed class ConfigurationMetadataState
{
    /// <summary>当前配置管理节点实例标识；尚未授予管理权时为 null。</summary>
    [Id(0)]
    public string ManagerId { get; set; }

    /// <summary>管理权租约时长（秒）；每次成功续租时更新。</summary>
    [Id(1)]
    public long LeaseSeconds { get; set; }

    /// <summary>管理权租约到期时间（UTC ticks）；未授予管理权时为 0。</summary>
    [Id(2)]
    public long LeaseExpiresAtUtcTicks { get; set; }

    /// <summary>已发布配置版本；0 表示尚未发布配置。</summary>
    [Id(3)]
    public long Version { get; set; }

    /// <summary>包含配置、SLD 和本地数据文件指纹的完整摘要。</summary>
    [Id(4)]
    public string Fingerprint { get; set; }

    /// <summary>仅包含配置 JSON 和 SLD 的摘要。</summary>
    [Id(5)]
    public string ConfigurationHash { get; set; }
}
