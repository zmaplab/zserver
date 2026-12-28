using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using ZMap.Configuration;
using ZMap.Engine.Runtime;
using ZMap.Model;

namespace ZServer.Configuration.Refresh;

/// <summary>构建运行时快照候选，并在允许时隔离可明确归属的部分失败数据源。</summary>
internal sealed class ConfigurationCandidateBuilder
{
    private readonly IRuntimeSnapshotFactory _snapshotFactory;

    /// <summary>创建候选构建器。</summary>
    /// <param name="snapshotFactory">运行时快照工厂；未注册时为 null，在实际构建时报告配置缺失。</param>
    internal ConfigurationCandidateBuilder(IRuntimeSnapshotFactory snapshotFactory)
    {
        _snapshotFactory = snapshotFactory;
    }

    /// <summary>构建候选快照并返回其暂不可用的数据源集合。</summary>
    /// <param name="snapshots">运行时快照管理器，用于预留版本。</param>
    /// <param name="configuration">规范化配置；内部副本可能按部分恢复规则裁剪。</param>
    /// <param name="sldFiles">与配置对应的 SLD 文件。</param>
    /// <param name="allowPartial">是否允许隔离部分失败数据源。</param>
    /// <param name="logger">用于记录隔离数据源的日志器。</param>
    /// <param name="cancellationToken">候选构建取消信号。</param>
    /// <returns>拥有快照资源所有权的候选。</returns>
    internal async Task<PreparedSnapshotCandidate> BuildAsync(
        IRuntimeSnapshotManager snapshots,
        NormalizedConfiguration configuration,
        IReadOnlyDictionary<string, byte[]> sldFiles,
        bool allowPartial,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        ArgumentNullException.ThrowIfNull(configuration);
        var factory = _snapshotFactory ??
                      throw new InvalidOperationException("Runtime snapshot factory is not configured.");
        var current = configuration;
        var unavailable = ImmutableHashSet.CreateBuilder(StringComparer.Ordinal);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var version = snapshots.NextVersion();
            try
            {
                var unavailableSources = unavailable.ToImmutable();
                var snapshot = await factory.BuildAsync(current, version, sldFiles, unavailableSources,
                    cancellationToken);
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return new PreparedSnapshotCandidate(snapshots, snapshot, unavailableSources);
                }
                catch
                {
                    snapshot.Dispose();
                    throw;
                }
            }
            catch (ModelValidationException exception) when (allowPartial &&
                exception.Code != "duplicate" &&
                PartialConfigurationRecovery.TryExclude(current, exception.Path, out var sourceId,
                    out var reduced) &&
                unavailable.Add(sourceId) &&
                reduced.HasLayers)
            {
                // 每次重建均使用新的规范化候选视图；失败候选由快照工厂清理。
                current = reduced;
                logger?.LogWarning("数据源暂不可用，已隔离：{SourceId}，错误类别：{Code}",
                    sourceId, exception.Code);
            }
        }
    }
}

/// <summary>已完成构建但尚未提交的本地快照候选，负责在放弃时释放快照资源。</summary>
internal sealed class PreparedSnapshotCandidate : IDisposable
{
    private readonly IRuntimeSnapshotManager _runtimeSnapshots;
    private RuntimeSnapshot _snapshot;

    /// <summary>创建已准备好的候选快照。</summary>
    /// <param name="runtimeSnapshots">快照管理器；不得为 null。</param>
    /// <param name="snapshot">候选快照；不得为 null。</param>
    /// <param name="unavailableSources">候选暂不可用的数据源集合。</param>
    internal PreparedSnapshotCandidate(IRuntimeSnapshotManager runtimeSnapshots, RuntimeSnapshot snapshot,
        ImmutableHashSet<string> unavailableSources)
    {
        _runtimeSnapshots = runtimeSnapshots;
        _snapshot = snapshot;
        UnavailableSources = unavailableSources;
    }

    /// <summary>候选快照；提交或释放后不可访问。</summary>
    internal RuntimeSnapshot Snapshot =>
        _snapshot ?? throw new ObjectDisposedException(nameof(PreparedSnapshotCandidate));

    /// <summary>候选暂不可用的数据源集合。</summary>
    internal ImmutableHashSet<string> UnavailableSources { get; }

    /// <summary>将候选快照提交给本地快照管理器；所有权随调用转移。</summary>
    /// <param name="cancellationToken">发布前检查的取消信号。</param>
    /// <returns>成功发布时为 true。</returns>
    internal bool Commit(CancellationToken cancellationToken)
    {
        var snapshot = _snapshot ?? throw new ObjectDisposedException(nameof(PreparedSnapshotCandidate));
        // 调用 Publish 后资源所有权转移给快照管理器，无论成功、被拒绝还是抛出异常。
        _snapshot = null;
        return _runtimeSnapshots.Publish(snapshot, cancellationToken);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Interlocked.Exchange(ref _snapshot, null)?.Dispose();
    }
}
