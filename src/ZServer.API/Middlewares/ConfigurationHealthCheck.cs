using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using ZMap.Engine.Runtime;

namespace ZServer.API.Middlewares;

/// <summary>报告运行时配置是否已发布及是否存在暂不可用的数据源。</summary>
public sealed class ConfigurationHealthCheck(IRuntimeSnapshotManager snapshots, RefreshConfigService refresher) : IHealthCheck
{
    /// <summary>检查配置快照，不暴露源地址或配置内容。</summary>
    /// <param name="context">健康检查上下文。</param>
    /// <param name="cancellationToken">检查取消信号。</param>
    /// <returns>未就绪、部分就绪或完整就绪状态。</returns>
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            using var lease = snapshots.Acquire();
            var count = lease.Snapshot.UnavailableSources.Count;
            return Task.FromResult(count > 0
                ? HealthCheckResult.Degraded($"{count} source(s) are unavailable.")
                : refresher.LastRefreshFailed
                    ? HealthCheckResult.Degraded("The latest configuration refresh failed.")
                    : HealthCheckResult.Healthy("Configuration is ready."));
        }
        catch (InvalidOperationException)
        {
            return Task.FromResult(HealthCheckResult.Unhealthy("Configuration is not ready."));
        }
    }
}
