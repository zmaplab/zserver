using System.IO;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Xunit;
using ZMap.Engine.Runtime;
using ZServer.API;
using ZServer.API.Middlewares;
using ZServer.Interfaces;

namespace ZServer.Host.Tests;

/// <summary>验证首版快照不可用时的健康状态和协议响应。</summary>
public class ConfigurationReadinessTests
{
    /// <summary>没有快照时就绪检查失败，协议响应返回 HTTP 503。</summary>
    [Fact]
    public async Task MissingSnapshotReportsUnhealthyAndServiceUnavailable()
    {
        using var snapshots = new RuntimeSnapshots();
        using var services = new ServiceCollection()
            .AddSingleton<IRuntimeSnapshotManager>(snapshots)
            .BuildServiceProvider();
        var refresher = new RefreshConfigService(services);
        var check = new ConfigurationHealthCheck(snapshots, refresher);
        var result = await check.CheckHealthAsync(new HealthCheckContext());
        Assert.Equal(HealthStatus.Unhealthy, result.Status);

        var context = new DefaultHttpContext();
        await using var body = new MemoryStream();
        context.Response.Body = body;
        await context.WriteZServerResponseAsync(
            ZServerResponseFactory.Failed("Configuration is not ready.", "ServiceUnavailable"));
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, context.Response.StatusCode);
        Assert.True(body.Length > 0);
    }
}
