using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;
using Xunit;
using ZMap.Engine.Runtime;

namespace ZServer.Host.Tests;

/// <summary>通过宿主注册的配置工厂和快照管理器发布测试配置。</summary>
internal static class RuntimeSnapshotTestHelpers
{
    public static async Task PublishAsync(IServiceProvider services, params JObject[] configurations)
    {
        var manager = services.GetRequiredService<IRuntimeSnapshotManager>();
        var factory = services.GetRequiredService<IRuntimeSnapshotFactory>();
        var version = manager.NextVersion();
        var snapshot = await factory.BuildAsync(configurations.ToList(), version, null, CancellationToken.None);
        Assert.True(manager.Publish(snapshot));
    }
}
