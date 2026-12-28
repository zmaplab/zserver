using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ZServer;

/// <summary>集群配置发布与读取端口；轻量元数据与完整配置内容分离，单机模式下由本地刷新流程直接处理。</summary>
public interface IConfigurationCoordinator
{
    /// <summary>当前宿主是否启用集群配置协调。</summary>
    bool IsEnabled { get; }

    /// <summary>尝试获取或续租配置管理权；只有一个节点能够成功持有。</summary>
    /// <param name="cancellationToken">调用取消信号。</param>
    /// <returns>当前节点成为配置管理器时为 true。</returns>
    Task<bool> TryAcquireManagerAsync(CancellationToken cancellationToken = default);

    /// <summary>发布最新的配置指纹和内容；返回轻量元数据。</summary>
    /// <param name="configuration">待发布的配置内容。</param>
    /// <param name="cancellationToken">调用取消信号。</param>
    /// <returns>集群当前生效的配置元数据。</returns>
    Task<PublishedConfigurationMetadata> PublishAsync(ConfigurationPublication configuration,
        CancellationToken cancellationToken = default);

    /// <summary>获取当前集群配置元数据；尚未发布时返回 null，不传输完整配置内容。</summary>
    /// <param name="cancellationToken">调用取消信号。</param>
    /// <returns>已发布的元数据或 null。</returns>
    /// <remarks>生产实现必须直接覆盖本方法，不能依赖兼容完整快照读取回退。</remarks>
    Task<PublishedConfigurationMetadata> GetMetadataAsync(CancellationToken cancellationToken = default);

    /// <summary>按版本获取完整配置内容；版本不匹配或尚未发布时返回 null。</summary>
    /// <param name="version">元数据声明的配置版本。</param>
    /// <param name="cancellationToken">调用取消信号。</param>
    /// <returns>与版本关联的完整内容或 null。</returns>
    /// <remarks>生产实现必须直接覆盖本方法，不能依赖兼容完整快照读取回退。</remarks>
    Task<PublishedConfigurationContent> GetPayloadAsync(long version,
        CancellationToken cancellationToken = default);

    /// <summary>获取当前集群已发布配置的兼容完整快照；消费路径应使用元数据与内容分离接口。</summary>
    /// <param name="cancellationToken">调用取消信号。</param>
    /// <returns>已发布的完整配置或 null。</returns>
    [Obsolete("Compatibility API; production refresh must use GetMetadataAsync and GetPayloadAsync(version).")]
    async Task<PublishedConfiguration> GetPublishedAsync(CancellationToken cancellationToken = default)
    {
        var metadata = await GetMetadataAsync(cancellationToken);
        if (metadata == null)
        {
            return null;
        }

        var content = await GetPayloadAsync(metadata.Version, cancellationToken);
        return content == null
            ? null
            : new PublishedConfiguration(metadata.Version, metadata.Fingerprint, metadata.ConfigurationHash,
                content.ConfigurationJson, content.SldFiles);
    }
}

/// <summary>待发布到集群的配置版本内容。</summary>
/// <param name="Fingerprint">包含配置、SLD 和本地数据文件指纹的完整摘要。</param>
/// <param name="ConfigurationHash">仅包含配置 JSON 和 SLD 的摘要。</param>
/// <param name="ConfigurationJson">配置文档 JSON 数组。</param>
/// <param name="SldFiles">按文件名索引的 SLD 内容。</param>
public sealed record ConfigurationPublication(
    string Fingerprint,
    string ConfigurationHash,
    string ConfigurationJson,
    IReadOnlyDictionary<string, byte[]> SldFiles);

/// <summary>集群已发布的轻量配置元数据。</summary>
/// <param name="Version">集群配置版本；仅随配置内容变化递增。</param>
/// <param name="Fingerprint">包含配置、SLD 和本地数据文件指纹的完整摘要。</param>
/// <param name="ConfigurationHash">仅包含配置 JSON 和 SLD 的摘要。</param>
/// <param name="ManagerId">当前配置管理节点实例标识。</param>
/// <param name="LeaseExpiresAt">管理权租约到期时间（UTC）。</param>
public sealed record PublishedConfigurationMetadata(
    long Version,
    string Fingerprint,
    string ConfigurationHash,
    string ManagerId,
    DateTimeOffset LeaseExpiresAt);

/// <summary>按集群配置版本读取的完整内容。</summary>
/// <param name="Version">集群配置版本。</param>
/// <param name="ConfigurationJson">配置文档 JSON 数组。</param>
/// <param name="SldFiles">按文件名索引的 SLD 内容。</param>
public sealed record PublishedConfigurationContent(
    long Version,
    string ConfigurationJson,
    IReadOnlyDictionary<string, byte[]> SldFiles);

/// <summary>集群已发布的完整配置版本（兼容类型）。</summary>
/// <param name="Version">集群配置版本；仅随配置内容变化递增。</param>
/// <param name="Fingerprint">包含配置、SLD 和本地数据文件指纹的完整摘要。</param>
/// <param name="ConfigurationHash">仅包含配置 JSON 和 SLD 的摘要。</param>
/// <param name="ConfigurationJson">配置文档 JSON 数组。</param>
/// <param name="SldFiles">按文件名索引的 SLD 内容。</param>
public sealed record PublishedConfiguration(
    long Version,
    string Fingerprint,
    string ConfigurationHash,
    string ConfigurationJson,
    IReadOnlyDictionary<string, byte[]> SldFiles);
