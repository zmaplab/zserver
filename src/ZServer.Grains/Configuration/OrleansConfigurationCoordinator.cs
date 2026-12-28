using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Orleans;
using ZServer.Interfaces.Configuration;

namespace ZServer.Grains.Configuration;

/// <summary>通过 Orleans 配置协调 Grain 在集群节点间发布和按版本获取配置元数据与内容。</summary>
public sealed class OrleansConfigurationCoordinator : IConfigurationCoordinator
{
    private const long DefaultLeaseSeconds = 300;
    private readonly IGrainFactory _grainFactory;
    private readonly string _managerId = Guid.NewGuid().ToString("N");
    private readonly bool _enabled;
    private readonly long _leaseSeconds;

    /// <summary>创建 Orleans 配置协调器。</summary>
    /// <param name="grainFactory">Orleans Grain 工厂；不得为 null。</param>
    /// <param name="configuration">宿主配置；用于判断是否处于集群模式和管理权租约配置。</param>
    /// <exception cref="ArgumentNullException">依赖为 null。</exception>
    public OrleansConfigurationCoordinator(IGrainFactory grainFactory, IConfiguration configuration)
    {
        _grainFactory = grainFactory ?? throw new ArgumentNullException(nameof(grainFactory));
        ArgumentNullException.ThrowIfNull(configuration);
        // standalone=true 时只有单进程，继续使用本地刷新路径；其余配置按集群模式协调。
        _enabled = !"true".Equals(configuration["standalone"], StringComparison.OrdinalIgnoreCase);
        _leaseSeconds = long.TryParse(configuration["ConfigurationManagerLeaseSeconds"], out var configured) &&
                        configured > 0
            ? configured
            : DefaultLeaseSeconds;
    }

    /// <inheritdoc />
    public bool IsEnabled => _enabled;

    private IConfigurationGrain Grain => _grainFactory.GetGrain<IConfigurationGrain>(0);

    /// <inheritdoc />
    public async Task<bool> TryAcquireManagerAsync(CancellationToken cancellationToken = default)
    {
        if (!_enabled)
        {
            return false;
        }

        return await Grain.TryRenewLeaseAsync(_managerId, _leaseSeconds, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<PublishedConfigurationMetadata> PublishAsync(ConfigurationPublication configuration,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (!_enabled)
        {
            throw new InvalidOperationException("Cluster configuration coordinator is disabled.");
        }

        var payload = new ClusterConfigurationPayload
        {
            Fingerprint = configuration.Fingerprint,
            ConfigurationHash = configuration.ConfigurationHash,
            ConfigurationJson = configuration.ConfigurationJson,
            SldFiles = configuration.SldFiles?
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => new ClusterConfigurationFile { Name = pair.Key, Content = pair.Value })
                .ToArray() ?? []
        };
        var metadata = await Grain.PublishAsync(_managerId, payload, cancellationToken);
        return metadata == null ? null : ToMetadata(metadata);
    }

    /// <inheritdoc />
    public async Task<PublishedConfigurationMetadata> GetMetadataAsync(CancellationToken cancellationToken = default)
    {
        if (!_enabled)
        {
            return null;
        }

        var metadata = await Grain.GetMetadataAsync(cancellationToken);
        return metadata == null || metadata.Version <= 0 ? null : ToMetadata(metadata);
    }

    /// <inheritdoc />
    public async Task<PublishedConfigurationContent> GetPayloadAsync(long version,
        CancellationToken cancellationToken = default)
    {
        if (!_enabled || version <= 0)
        {
            return null;
        }

        var content = await Grain.GetPayloadAsync(version, cancellationToken);
        return content == null ? null : ToContent(content);
    }

    /// <summary>获取当前集群已发布配置的兼容完整快照。</summary>
    /// <param name="cancellationToken">调用取消信号。</param>
    /// <returns>已发布的完整配置或 null。</returns>
    [Obsolete("Compatibility API; production refresh must use GetMetadataAsync and GetPayloadAsync(version).")]
    public async Task<PublishedConfiguration> GetPublishedAsync(CancellationToken cancellationToken = default)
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

    private static PublishedConfigurationMetadata ToMetadata(ClusterConfigurationMetadata metadata)
    {
        return new PublishedConfigurationMetadata(metadata.Version, metadata.Fingerprint,
            metadata.ConfigurationHash, metadata.ManagerId, metadata.LeaseExpiresAt);
    }

    private static PublishedConfigurationContent ToContent(ClusterConfigurationContent content)
    {
        var sldFiles = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        if (content.SldFiles != null)
        {
            foreach (var file in content.SldFiles)
            {
                if (file != null && !string.IsNullOrWhiteSpace(file.Name))
                {
                    sldFiles[file.Name] = file.Content ?? [];
                }
            }
        }

        return new PublishedConfigurationContent(content.Version, content.ConfigurationJson, sldFiles);
    }
}
