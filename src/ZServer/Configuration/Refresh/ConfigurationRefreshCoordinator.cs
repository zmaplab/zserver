using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using ZMap.Configuration;
using ZMap.Engine.Runtime;
using ZServer.Store;

namespace ZServer.Configuration.Refresh;

/// <summary>编排配置读取、指纹计算、候选构建、集群提交和本地快照发布。</summary>
internal sealed class ConfigurationRefreshCoordinator
{
    private readonly ConfigurationInputLoader _inputLoader;
    private readonly ConfigurationFingerprintService _fingerprintService;
    private readonly ConfigurationCandidateBuilder _candidateBuilder;
    private readonly IRuntimeSnapshotManager _runtimeSnapshots;
    private readonly IConfigurationCoordinator _clusterCoordinator;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private string _lastPublishedHash;
    private string _lastPublishedConfigurationHash;
    private long? _lastRuntimeVersion;
    private ImmutableHashSet<string> _unavailableSources = ImmutableHashSet<string>.Empty;
    private int _lastRefreshFailed;
    private long _lastClusterConfigurationVersion = -1;
    private long _lastUnappliedClusterConfigurationVersion = -1;

    /// <summary>创建配置刷新协调器。</summary>
    /// <param name="inputLoader">配置与 SLD 输入加载器；不得为 null。</param>
    /// <param name="fingerprintService">配置内容指纹服务；不得为 null。</param>
    /// <param name="candidateBuilder">候选快照构建器；不得为 null。</param>
    /// <param name="runtimeSnapshots">运行时快照管理器；可为 null，在刷新时报告缺少依赖。</param>
    /// <param name="clusterCoordinator">集群配置协调器；单机或未启用时为 null。</param>
    internal ConfigurationRefreshCoordinator(
        ConfigurationInputLoader inputLoader,
        ConfigurationFingerprintService fingerprintService,
        ConfigurationCandidateBuilder candidateBuilder,
        IRuntimeSnapshotManager runtimeSnapshots,
        IConfigurationCoordinator clusterCoordinator)
    {
        _inputLoader = inputLoader ?? throw new ArgumentNullException(nameof(inputLoader));
        _fingerprintService = fingerprintService ?? throw new ArgumentNullException(nameof(fingerprintService));
        _candidateBuilder = candidateBuilder ?? throw new ArgumentNullException(nameof(candidateBuilder));
        _runtimeSnapshots = runtimeSnapshots;
        _clusterCoordinator = clusterCoordinator;
    }

    /// <summary>最近一次配置加载是否失败；失败不会替换已发布快照。</summary>
    internal bool LastRefreshFailed => Volatile.Read(ref _lastRefreshFailed) != 0;

    /// <summary>最近一次成功应用到本地快照的集群配置版本；单机或尚未应用时为 null。</summary>
    internal long? ClusterConfigurationVersion
    {
        get
        {
            var version = Volatile.Read(ref _lastClusterConfigurationVersion);
            return version < 0 ? null : version;
        }
    }

    /// <summary>已提交到集群但尚未成功应用到本地快照的配置版本；不存在时为 null。</summary>
    internal long? UnappliedClusterConfigurationVersion
    {
        get
        {
            var version = Volatile.Read(ref _lastUnappliedClusterConfigurationVersion);
            return version < 0 ? null : version;
        }
    }

    /// <summary>读取配置并发布完整候选图；集群模式下按管理权发布到配置协调器或获取集群版本。</summary>
    /// <param name="jsonStoreProvider">配置来源。</param>
    /// <param name="logger">刷新日志。</param>
    /// <param name="cancellationToken">取消信号。</param>
    /// <returns>刷新任务。</returns>
    /// <exception cref="InvalidOperationException">配置来源没有返回配置或缺少运行时快照管理器。</exception>
    internal async Task RefreshAsync(IJsonStoreProvider jsonStoreProvider, ILogger logger,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jsonStoreProvider);
        ArgumentNullException.ThrowIfNull(logger);
        await _refreshGate.WaitAsync(cancellationToken);
        try
        {
            if (_clusterCoordinator?.IsEnabled == true)
            {
                if (await _clusterCoordinator.TryAcquireManagerAsync(cancellationToken))
                {
                    await RefreshFromSourceAsync(jsonStoreProvider, logger, _clusterCoordinator,
                        cancellationToken);
                }
                else
                {
                    await RefreshFromCoordinatorAsync(_clusterCoordinator, logger, cancellationToken);
                }
            }
            else
            {
                await RefreshFromSourceAsync(jsonStoreProvider, logger, null, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            MarkRefreshFailed();
            throw;
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    /// <summary>标记最近一次刷新失败；供调度层处理刷新前的依赖解析异常。</summary>
    internal void MarkRefreshFailed()
    {
        Volatile.Write(ref _lastRefreshFailed, 1);
    }

    private async Task RefreshFromSourceAsync(IJsonStoreProvider jsonStoreProvider, ILogger logger,
        IConfigurationCoordinator coordinator, CancellationToken cancellationToken)
    {
        var input = await _inputLoader.LoadAsync(jsonStoreProvider, cancellationToken);
        var fingerprints = await _fingerprintService.ComputeAsync(input, cancellationToken);
        PreparedSnapshotCandidate candidate = null;
        try
        {
            // 管理节点先完成候选构建，但必须等集群版本提交成功后才能发布本地快照。
            candidate = await PrepareLocalCandidateAsync(input.Configuration, input.SldFiles,
                fingerprints.ConfigurationHash, fingerprints.Fingerprint, logger, cancellationToken);
            if (coordinator == null)
            {
                CommitLocalCandidate(candidate, fingerprints.ConfigurationHash, fingerprints.Fingerprint,
                    logger, cancellationToken);
                Volatile.Write(ref _lastRefreshFailed, 0);
                return;
            }

            var metadata = await coordinator.GetMetadataAsync(cancellationToken);
            var clusterAlreadyMatches = metadata != null &&
                string.Equals(metadata.Fingerprint, fingerprints.Fingerprint, StringComparison.Ordinal) &&
                string.Equals(metadata.ConfigurationHash, fingerprints.ConfigurationHash, StringComparison.Ordinal);
            if (!clusterAlreadyMatches)
            {
                metadata = await coordinator.PublishAsync(new ConfigurationPublication(fingerprints.Fingerprint,
                    fingerprints.ConfigurationHash, input.Json, input.SldFiles), cancellationToken);
                if (metadata == null)
                {
                    throw new InvalidOperationException(
                        "Configuration coordinator returned no published configuration.");
                }
            }

            try
            {
                CommitLocalCandidate(candidate, fingerprints.ConfigurationHash, fingerprints.Fingerprint,
                    logger, cancellationToken);
            }
            catch
            {
                MarkClusterConfigurationUnapplied(metadata.Version);
                throw;
            }

            MarkClusterConfigurationApplied(metadata.Version);
            Volatile.Write(ref _lastRefreshFailed, 0);
            logger.LogDebug("集群配置版本已发布：{Version}", metadata.Version);
        }
        finally
        {
            candidate?.Dispose();
        }
    }

    private async Task RefreshFromCoordinatorAsync(IConfigurationCoordinator coordinator, ILogger logger,
        CancellationToken cancellationToken)
    {
        var metadata = await coordinator.GetMetadataAsync(cancellationToken);
        if (metadata == null)
        {
            Volatile.Write(ref _lastRefreshFailed, 0);
            logger.LogDebug("集群配置尚未发布，当前实例保持等待");
            return;
        }

        PreparedSnapshotCandidate candidate = null;
        try
        {
            var runtimeSnapshots = RequireRuntimeSnapshots();
            if (IsLocalSnapshotCurrent(runtimeSnapshots, metadata.Fingerprint))
            {
                MarkClusterConfigurationApplied(metadata.Version);
                Volatile.Write(ref _lastRefreshFailed, 0);
                return;
            }

            var payload = await coordinator.GetPayloadAsync(metadata.Version, cancellationToken) ??
                          throw new InvalidOperationException(
                              "Cluster configuration payload is not available for the current version.");
            if (payload.Version != metadata.Version)
            {
                throw new InvalidOperationException(
                    "Cluster configuration payload version does not match the published metadata.");
            }

            var configuration = _inputLoader.NormalizePublished(payload.ConfigurationJson, cancellationToken);
            var sldFiles = payload.SldFiles ?? new Dictionary<string, byte[]>();
            candidate = await PrepareLocalCandidateAsync(configuration, sldFiles, metadata.ConfigurationHash,
                metadata.Fingerprint, logger, cancellationToken);
            CommitLocalCandidate(candidate, metadata.ConfigurationHash, metadata.Fingerprint, logger,
                cancellationToken);
        }
        catch
        {
            MarkClusterConfigurationUnapplied(metadata.Version);
            throw;
        }
        finally
        {
            candidate?.Dispose();
        }

        MarkClusterConfigurationApplied(metadata.Version);
        Volatile.Write(ref _lastRefreshFailed, 0);
        logger.LogDebug("已应用集群配置版本：{Version}", metadata.Version);
    }

    private void MarkClusterConfigurationApplied(long version)
    {
        Volatile.Write(ref _lastClusterConfigurationVersion, version);
        Volatile.Write(ref _lastUnappliedClusterConfigurationVersion, -1);
    }

    private void MarkClusterConfigurationUnapplied(long version)
    {
        Volatile.Write(ref _lastUnappliedClusterConfigurationVersion, version);
        Volatile.Write(ref _lastRefreshFailed, 1);
    }

    private IRuntimeSnapshotManager RequireRuntimeSnapshots()
    {
        return _runtimeSnapshots ??
               throw new InvalidOperationException("Runtime snapshot manager is not configured.");
    }

    private bool IsLocalSnapshotCurrent(IRuntimeSnapshotManager runtimeSnapshots, string hash)
    {
        return _unavailableSources.IsEmpty && hash == _lastPublishedHash &&
               _lastRuntimeVersion.HasValue && runtimeSnapshots.CurrentVersion == _lastRuntimeVersion;
    }

    private async Task<PreparedSnapshotCandidate> PrepareLocalCandidateAsync(NormalizedConfiguration configuration,
        IReadOnlyDictionary<string, byte[]> sldFiles, string configurationHash, string hash,
        ILogger logger, CancellationToken cancellationToken)
    {
        var runtimeSnapshots = RequireRuntimeSnapshots();
        if (IsLocalSnapshotCurrent(runtimeSnapshots, hash))
        {
            return null;
        }

        var allowPartial = !runtimeSnapshots.IsReady ||
            (!_unavailableSources.IsEmpty && configurationHash == _lastPublishedConfigurationHash &&
             runtimeSnapshots.CurrentVersion == _lastRuntimeVersion);
        var candidate = await _candidateBuilder.BuildAsync(runtimeSnapshots, configuration, sldFiles,
            allowPartial, logger, cancellationToken);
        var ownershipTransferred = false;
        try
        {
            if (runtimeSnapshots.IsReady && !_unavailableSources.IsEmpty &&
                configurationHash == _lastPublishedConfigurationHash)
            {
                // 首次部分快照只能逐步恢复；不能因另一源新失败而减少已发布图层。
                if (!candidate.UnavailableSources.IsSubsetOf(_unavailableSources))
                    throw new InvalidOperationException("A partial refresh would remove previously available sources.");
                if (candidate.UnavailableSources.SetEquals(_unavailableSources) && hash == _lastPublishedHash)
                {
                    return null;
                }
            }

            ownershipTransferred = true;
            return candidate;
        }
        finally
        {
            if (!ownershipTransferred)
            {
                candidate.Dispose();
            }
        }
    }

    private void CommitLocalCandidate(PreparedSnapshotCandidate candidate, string configurationHash, string hash,
        ILogger logger, CancellationToken cancellationToken)
    {
        if (candidate == null)
        {
            return;
        }

        var unavailable = candidate.UnavailableSources;
        var version = candidate.Snapshot.Version;
        if (!candidate.Commit(cancellationToken))
        {
            throw new InvalidOperationException("Configuration candidate was superseded before publication.");
        }

        _lastRuntimeVersion = version;
        _lastPublishedHash = hash;
        _lastPublishedConfigurationHash = configurationHash;
        _unavailableSources = unavailable;
        if (!unavailable.IsEmpty)
        {
            logger.LogWarning("配置部分发布，暂不可用的数据源数量：{Count}", unavailable.Count);
        }

        logger.LogDebug("配置快照发布完成");
    }
}
