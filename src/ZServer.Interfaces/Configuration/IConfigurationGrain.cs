using System;
using System.Threading;
using System.Threading.Tasks;
using Orleans;

namespace ZServer.Interfaces.Configuration;

/// <summary>集群配置协调 Grain 契约：维护唯一配置版本、元数据和管理权租约，内容按版本单独读取。</summary>
public interface IConfigurationGrain : IGrainWithIntegerKey
{
    /// <summary>尝试获取或续租配置管理权；租约仍然充足且参数不变时不会重复写入。</summary>
    /// <param name="managerId">管理节点实例标识。</param>
    /// <param name="leaseSeconds">租约时长（秒）；必须大于 0。</param>
    /// <param name="cancellationToken">调用取消信号。</param>
    /// <returns>当前节点持有管理权时为 true。</returns>
    ValueTask<bool> AcquireManagerAsync(string managerId, long leaseSeconds,
        CancellationToken cancellationToken = default);

    /// <summary>尝试获取或续租配置管理权；租约仍然充足且参数不变时不会重复写入。</summary>
    /// <param name="managerId">管理节点实例标识。</param>
    /// <param name="leaseSeconds">租约时长（秒）；必须大于 0。</param>
    /// <param name="cancellationToken">调用取消信号。</param>
    /// <returns>当前节点持有管理权时为 true。</returns>
    ValueTask<bool> TryRenewLeaseAsync(string managerId, long leaseSeconds,
        CancellationToken cancellationToken = default);

    /// <summary>获取轻量配置元数据；尚未发布配置时返回版本为 0 的元数据。</summary>
    /// <param name="cancellationToken">调用取消信号。</param>
    /// <returns>当前集群元数据。</returns>
    ValueTask<ClusterConfigurationMetadata> GetMetadataAsync(CancellationToken cancellationToken = default);

    /// <summary>获取指定已发布版本的配置内容；版本不匹配或内容不存在时返回 null。</summary>
    /// <param name="version">期望的集群配置版本。</param>
    /// <param name="cancellationToken">调用取消信号。</param>
    /// <returns>与版本原子关联的配置内容或 null。</returns>
    ValueTask<ClusterConfigurationContent> GetPayloadAsync(long version,
        CancellationToken cancellationToken = default);

    /// <summary>发布配置内容；指纹未变化时复用当前版本且不重写内容。</summary>
    /// <param name="managerId">管理节点实例标识。</param>
    /// <param name="configuration">配置内容。</param>
    /// <param name="cancellationToken">调用取消信号。</param>
    /// <returns>当前生效的轻量集群元数据。</returns>
    ValueTask<ClusterConfigurationMetadata> PublishAsync(string managerId,
        ClusterConfigurationPayload configuration, CancellationToken cancellationToken = default);

    /// <summary>获取当前已发布配置的兼容快照；仅供兼容调用，生产消费路径应使用元数据和内容分离接口。</summary>
    /// <param name="cancellationToken">调用取消信号。</param>
    /// <returns>当前集群配置快照或 null。</returns>
    [Obsolete("Compatibility API; use GetMetadataAsync and GetPayloadAsync(version) instead.")]
    ValueTask<ClusterConfigurationSnapshot> GetAsync(CancellationToken cancellationToken = default);
}

/// <summary>发布到集群配置 Grain 的内容负载。</summary>
[GenerateSerializer]
[Immutable]
public sealed record ClusterConfigurationPayload
{
    /// <summary>包含配置、SLD 和本地数据文件指纹的完整摘要。</summary>
    [Id(0)]
    public string Fingerprint { get; init; }

    /// <summary>仅包含配置 JSON 和 SLD 的摘要。</summary>
    [Id(1)]
    public string ConfigurationHash { get; init; }

    /// <summary>配置文档 JSON 数组。</summary>
    [Id(2)]
    public string ConfigurationJson { get; init; }

    /// <summary>SLD 文件内容。</summary>
    [Id(3)]
    public ClusterConfigurationFile[] SldFiles { get; init; } = [];
}

/// <summary>集群配置中的单个 SLD 文件。</summary>
[GenerateSerializer]
[Immutable]
public sealed record ClusterConfigurationFile
{
    /// <summary>文件名。</summary>
    [Id(0)]
    public string Name { get; init; }

    /// <summary>文件内容。</summary>
    [Id(1)]
    public byte[] Content { get; init; }
}

/// <summary>集群配置轻量元数据，不包含配置 JSON 和 SLD 内容。</summary>
[GenerateSerializer]
[Immutable]
public sealed record ClusterConfigurationMetadata
{
    /// <summary>集群配置版本；0 表示尚未发布配置。</summary>
    [Id(0)]
    public long Version { get; init; }

    /// <summary>包含配置、SLD 和本地数据文件指纹的完整摘要；尚未发布时为 null。</summary>
    [Id(1)]
    public string Fingerprint { get; init; }

    /// <summary>仅包含配置 JSON 和 SLD 的摘要；尚未发布时为 null。</summary>
    [Id(2)]
    public string ConfigurationHash { get; init; }

    /// <summary>当前配置管理节点实例标识；尚未授予时为 null。</summary>
    [Id(3)]
    public string ManagerId { get; init; }

    /// <summary>配置管理权租约到期时间（UTC）。</summary>
    [Id(4)]
    public DateTimeOffset LeaseExpiresAt { get; init; }
}

/// <summary>按版本读取的集群配置内容。</summary>
[GenerateSerializer]
[Immutable]
public sealed record ClusterConfigurationContent
{
    /// <summary>内容对应的集群配置版本。</summary>
    [Id(0)]
    public long Version { get; init; }

    /// <summary>配置文档 JSON 数组。</summary>
    [Id(1)]
    public string ConfigurationJson { get; init; }

    /// <summary>SLD 文件内容。</summary>
    [Id(2)]
    public ClusterConfigurationFile[] SldFiles { get; init; } = [];
}

/// <summary>集群已发布的完整配置快照（兼容读取契约）。</summary>
[GenerateSerializer]
[Immutable]
public sealed record ClusterConfigurationSnapshot
{
    /// <summary>集群配置版本。</summary>
    [Id(0)]
    public long Version { get; init; }

    /// <summary>包含配置、SLD 和本地数据文件指纹的完整摘要。</summary>
    [Id(1)]
    public string Fingerprint { get; init; }

    /// <summary>仅包含配置 JSON 和 SLD 的摘要。</summary>
    [Id(2)]
    public string ConfigurationHash { get; init; }

    /// <summary>配置文档 JSON 数组。</summary>
    [Id(3)]
    public string ConfigurationJson { get; init; }

    /// <summary>SLD 文件内容。</summary>
    [Id(4)]
    public ClusterConfigurationFile[] SldFiles { get; init; } = [];
}
