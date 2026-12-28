using System;
using System.Threading;
using System.Threading.Tasks;
using Orleans;
using Orleans.Runtime;
using ZServer.Interfaces.Configuration;

namespace ZServer.Grains.Configuration;

/// <summary>集群配置协调 Grain：分别持久化轻量元数据与配置内容，并按版本提供内容读取。</summary>
public class ConfigurationGrain : Grain, IConfigurationGrain
{
    private readonly IPersistentState<ConfigurationMetadataState> _metadata;
    private readonly IPersistentState<ConfigurationPayloadState> _payload;

    /// <summary>创建配置协调 Grain。</summary>
    /// <param name="metadata">托管在 ConfigurationStorage 中的轻量配置元数据状态。</param>
    /// <param name="payload">托管在 ConfigurationStorage 中的配置内容状态。</param>
    public ConfigurationGrain(
        [PersistentState("configuration-metadata", "ConfigurationStorage")]
        IPersistentState<ConfigurationMetadataState> metadata,
        [PersistentState("configuration-payload", "ConfigurationStorage")]
        IPersistentState<ConfigurationPayloadState> payload)
    {
        _metadata = metadata ?? throw new ArgumentNullException(nameof(metadata));
        _payload = payload ?? throw new ArgumentNullException(nameof(payload));
    }

    private ConfigurationMetadataState Metadata => _metadata.State ??= new ConfigurationMetadataState();

    private ConfigurationPayloadState Payload => _payload.State ??= new ConfigurationPayloadState();

    /// <inheritdoc />
    public ValueTask<bool> AcquireManagerAsync(string managerId, long leaseSeconds,
        CancellationToken cancellationToken = default)
    {
        return TryRenewLeaseAsync(managerId, leaseSeconds, cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask<bool> TryRenewLeaseAsync(string managerId, long leaseSeconds,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateLease(managerId, leaseSeconds);
        var current = Metadata;
        var now = DateTimeOffset.UtcNow;
        if (!string.IsNullOrEmpty(current.ManagerId) &&
            !string.Equals(current.ManagerId, managerId, StringComparison.Ordinal) &&
            current.LeaseExpiresAtUtcTicks > now.UtcTicks)
        {
            return false;
        }

        if (string.Equals(current.ManagerId, managerId, StringComparison.Ordinal) &&
            current.LeaseSeconds == leaseSeconds &&
            HasSufficientLease(current.LeaseExpiresAtUtcTicks, now, leaseSeconds))
        {
            // 高频检查周期内租约仍然充足时只读内存元数据，避免重复持久化写入。
            return true;
        }

        var next = CopyMetadata(current);
        next.ManagerId = managerId;
        next.LeaseSeconds = leaseSeconds;
        next.LeaseExpiresAtUtcTicks = now.AddSeconds(leaseSeconds).UtcTicks;
        await SaveMetadataAsync(current, next, cancellationToken);
        return true;
    }

    /// <inheritdoc />
    public async ValueTask<ClusterConfigurationMetadata> PublishAsync(string managerId,
        ClusterConfigurationPayload configuration, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(configuration);
        if (string.IsNullOrWhiteSpace(managerId))
        {
            throw new ArgumentException("Manager id is required.", nameof(managerId));
        }

        var current = Metadata;
        var now = DateTimeOffset.UtcNow;
        if (!string.Equals(current.ManagerId, managerId, StringComparison.Ordinal) ||
            current.LeaseExpiresAtUtcTicks <= now.UtcTicks)
        {
            throw new InvalidOperationException("The caller does not hold the configuration manager lease.");
        }

        if (current.Version > 0 &&
            string.Equals(current.Fingerprint, configuration.Fingerprint, StringComparison.Ordinal))
        {
            return await ReusePublishedAsync(current, configuration, now, cancellationToken);
        }

        var nextVersion = current.Version + 1;
        var previousPayload = Payload;
        // 先持久化新内容，再提交元数据版本指针；元数据始终只指向已完整写入的版本。
        var nextPayload = BuildPayloadState(previousPayload, nextVersion, configuration.ConfigurationJson,
            configuration.SldFiles);
        await SavePayloadAsync(previousPayload, nextPayload, cancellationToken);
        var nextMetadata = CopyMetadata(current);
        nextMetadata.Version = nextVersion;
        nextMetadata.Fingerprint = configuration.Fingerprint;
        nextMetadata.ConfigurationHash = configuration.ConfigurationHash;
        nextMetadata.LeaseExpiresAtUtcTicks = now.AddSeconds(current.LeaseSeconds).UtcTicks;
        try
        {
            await SaveMetadataAsync(current, nextMetadata, cancellationToken);
        }
        catch
        {
            // 元数据提交失败时恢复内存中的旧内容；持久化内容保留上一版本槽位，重建后仍可读取旧版本。
            _payload.State = previousPayload;
            throw;
        }

        return ToMetadata(nextMetadata);
    }

    /// <inheritdoc />
    public ValueTask<ClusterConfigurationMetadata> GetMetadataAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(ToMetadata(Metadata));
    }

    /// <inheritdoc />
    public ValueTask<ClusterConfigurationContent> GetPayloadAsync(long version,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var metadata = Metadata;
        // 允许读取当前版本及仍在保留槽位中的上一版本（用于版本切换期间的并发读取），
        // 但拒绝尚未通过元数据提交的更高版本。
        if (version <= 0 || version > metadata.Version)
        {
            return ValueTask.FromResult<ClusterConfigurationContent>(null);
        }

        var content = FindPayload(version);
        return ValueTask.FromResult(content);
    }

    /// <inheritdoc />
    public ValueTask<ClusterConfigurationSnapshot> GetAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var metadata = Metadata;
        if (metadata.Version <= 0)
        {
            return ValueTask.FromResult<ClusterConfigurationSnapshot>(null);
        }

        var content = FindPayload(metadata.Version);
        if (content == null)
        {
            return ValueTask.FromResult<ClusterConfigurationSnapshot>(null);
        }

        return ValueTask.FromResult(new ClusterConfigurationSnapshot
        {
            Version = metadata.Version,
            Fingerprint = metadata.Fingerprint,
            ConfigurationHash = metadata.ConfigurationHash,
            ConfigurationJson = content.ConfigurationJson,
            SldFiles = content.SldFiles
        });
    }

    private async Task<ClusterConfigurationMetadata> ReusePublishedAsync(ConfigurationMetadataState current,
        ClusterConfigurationPayload configuration, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var payload = Payload;
        var needsPayloadRepair = !ContainsPayloadVersion(payload, current.Version);
        var refreshLease = !HasSufficientLease(current.LeaseExpiresAtUtcTicks, now, current.LeaseSeconds);
        if (!needsPayloadRepair && !refreshLease)
        {
            // 指纹未变化且租约充足时既不读取也不重写完整配置内容。
            return ToMetadata(current);
        }

        var nextMetadata = CopyMetadata(current);
        if (refreshLease)
        {
            nextMetadata.LeaseExpiresAtUtcTicks = now.AddSeconds(current.LeaseSeconds).UtcTicks;
        }

        if (needsPayloadRepair)
        {
            var previousPayload = payload;
            var repairedPayload = BuildPayloadState(previousPayload, current.Version,
                configuration.ConfigurationJson, configuration.SldFiles);
            await SavePayloadAsync(previousPayload, repairedPayload, cancellationToken);
            if (!refreshLease)
            {
                return ToMetadata(current);
            }
        }

        await SaveMetadataAsync(current, nextMetadata, cancellationToken);
        return ToMetadata(nextMetadata);
    }

    private ClusterConfigurationContent FindPayload(long version)
    {
        var payload = Payload;
        if (payload.Version == version && payload.ConfigurationJson != null)
        {
            return ToContent(version, payload.ConfigurationJson, payload.SldFiles);
        }

        if (payload.PreviousVersion == version && payload.PreviousConfigurationJson != null)
        {
            return ToContent(version, payload.PreviousConfigurationJson, payload.PreviousSldFiles);
        }

        return null;
    }

    private async Task SaveMetadataAsync(ConfigurationMetadataState previous, ConfigurationMetadataState next,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _metadata.State = next;
        try
        {
            await _metadata.WriteStateAsync(cancellationToken);
        }
        catch
        {
            // 写入失败时恢复内存状态，避免后续请求误以为本次变更已经持久化。
            _metadata.State = previous;
            throw;
        }
    }

    private async Task SavePayloadAsync(ConfigurationPayloadState previous, ConfigurationPayloadState next,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _payload.State = next;
        try
        {
            await _payload.WriteStateAsync(cancellationToken);
        }
        catch
        {
            _payload.State = previous;
            throw;
        }
    }

    private static void ValidateLease(string managerId, long leaseSeconds)
    {
        if (string.IsNullOrWhiteSpace(managerId))
        {
            throw new ArgumentException("Manager id is required.", nameof(managerId));
        }

        if (leaseSeconds <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(leaseSeconds), "Lease seconds must be positive.");
        }
    }

    private static bool HasSufficientLease(long expiresTicks, DateTimeOffset now, long leaseSeconds)
    {
        if (leaseSeconds <= 0)
        {
            return false;
        }

        var thresholdTicks = leaseSeconds * TimeSpan.TicksPerSecond / 2;
        return expiresTicks - now.UtcTicks > thresholdTicks;
    }

    private static ConfigurationMetadataState CopyMetadata(ConfigurationMetadataState source)
    {
        return new ConfigurationMetadataState
        {
            ManagerId = source.ManagerId,
            LeaseSeconds = source.LeaseSeconds,
            LeaseExpiresAtUtcTicks = source.LeaseExpiresAtUtcTicks,
            Version = source.Version,
            Fingerprint = source.Fingerprint,
            ConfigurationHash = source.ConfigurationHash
        };
    }

    private static ConfigurationPayloadState BuildPayloadState(ConfigurationPayloadState source, long version,
        string configurationJson, ClusterConfigurationFile[] sldFiles)
    {
        var next = new ConfigurationPayloadState
        {
            Version = version,
            ConfigurationJson = configurationJson,
            SldFiles = CopyFiles(sldFiles)
        };
        if (source == null)
        {
            return next;
        }

        if (source.Version > 0 && source.Version != version)
        {
            next.PreviousVersion = source.Version;
            next.PreviousConfigurationJson = source.ConfigurationJson;
            next.PreviousSldFiles = source.SldFiles ?? [];
        }
        else if (source.PreviousVersion > 0 && source.PreviousVersion != version)
        {
            next.PreviousVersion = source.PreviousVersion;
            next.PreviousConfigurationJson = source.PreviousConfigurationJson;
            next.PreviousSldFiles = source.PreviousSldFiles ?? [];
        }

        return next;
    }

    private static bool ContainsPayloadVersion(ConfigurationPayloadState payload, long version)
    {
        if (version <= 0)
        {
            return false;
        }

        return payload.Version == version && payload.ConfigurationJson != null ||
               payload.PreviousVersion == version && payload.PreviousConfigurationJson != null;
    }

    private static ClusterConfigurationMetadata ToMetadata(ConfigurationMetadataState state)
    {
        return new ClusterConfigurationMetadata
        {
            Version = state.Version,
            Fingerprint = state.Fingerprint,
            ConfigurationHash = state.ConfigurationHash,
            ManagerId = state.ManagerId,
            LeaseExpiresAt = state.LeaseExpiresAtUtcTicks > 0
                ? new DateTimeOffset(state.LeaseExpiresAtUtcTicks, TimeSpan.Zero)
                : default
        };
    }

    private static ClusterConfigurationContent ToContent(long version, string configurationJson,
        ClusterConfigurationFile[] sldFiles)
    {
        return new ClusterConfigurationContent
        {
            Version = version,
            ConfigurationJson = configurationJson,
            SldFiles = CopyFiles(sldFiles)
        };
    }

    private static ClusterConfigurationFile[] CopyFiles(ClusterConfigurationFile[] files)
    {
        if (files == null || files.Length == 0)
        {
            return [];
        }

        var result = new ClusterConfigurationFile[files.Length];
        for (var i = 0; i < files.Length; i++)
        {
            var file = files[i];
            if (file == null)
            {
                continue;
            }

            result[i] = new ClusterConfigurationFile
            {
                Name = file.Name,
                Content = file.Content == null ? [] : (byte[])file.Content.Clone()
            };
        }

        return result;
    }
}
