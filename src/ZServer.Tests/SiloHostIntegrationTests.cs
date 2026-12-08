using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Newtonsoft.Json.Linq;
using Orleans;
using Xunit;
using ZMap.Permission;
using ZServer.Interfaces.WMS;
using ZServer.SiloHost;

namespace ZServer.Tests;

/// <summary>验证独立 silo 的实际启动、配置发布和 Orleans grain 激活。</summary>
[Collection("WebApplication collection")]
public class SiloHostIntegrationTests
{
    /// <summary>未配置权限接口时兼容开放模式；配置后无身份传播时拒绝。</summary>
    /// <param name="api">可选的权限接口地址。</param>
    /// <param name="allowed">预期权限结果。</param>
    /// <returns>异步测试任务。</returns>
    [Theory]
    [InlineData(null, true)]
    [InlineData("https://permissions.example/", false)]
    public async Task PermissionServiceFailsClosedWhenConfigured(string api, bool allowed)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string> { ["PermissionApi"] = api }).Build();
        var permissions = new SiloPermissionService(configuration);
        Assert.Equal(allowed, await permissions.EnforceAsync("read", "roads", PolicyEffect.Allow));
    }

    /// <summary>在隔离工作目录中使用生产注册启动 silo，加载 COG 并请求真实 grain；无效候选阻止就绪。</summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task ProductionHostIsolated()
    {
        const string modeKey = "SILO_INTEGRATION_TEST_MODE";
        var mode = Environment.GetEnvironmentVariable(modeKey);
        if (mode != null)
        {
            Directory.SetCurrentDirectory(Environment.GetEnvironmentVariable("SILO_INTEGRATION_TEST_DIRECTORY")!);
            await RunIsolatedHost(mode == "valid");
            return;
        }
        var directory = Path.Combine(Path.GetTempPath(), "zserver-silo-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            foreach (var scenario in new[] { "valid", "invalid" })
            {
                var start = new ProcessStartInfo("dotnet") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
                start.ArgumentList.Add("vstest");
                start.ArgumentList.Add(typeof(SiloHostIntegrationTests).Assembly.Location);
                start.ArgumentList.Add("--TestCaseFilter:FullyQualifiedName~ProductionHostIsolated");
                start.Environment[modeKey] = scenario;
                start.Environment["SILO_INTEGRATION_TEST_DIRECTORY"] = directory;
                foreach (var key in start.Environment.Keys.Where(key =>
                             key.StartsWith("ZSERVER_", StringComparison.OrdinalIgnoreCase) ||
                             key.StartsWith("RemoteConfiguration__", StringComparison.OrdinalIgnoreCase) ||
                             key.Equals("PermissionApi", StringComparison.OrdinalIgnoreCase)).ToArray())
                    start.Environment.Remove(key);
                using var process = Process.Start(start)!;
                var stdout = process.StandardOutput.ReadToEndAsync();
                var stderr = process.StandardError.ReadToEndAsync();
                try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(90)); }
                catch (TimeoutException) { process.Kill(true); throw; }
                await Task.WhenAll(stdout, stderr);
                Assert.True(process.ExitCode == 0, $"Isolated {scenario} host test failed (exit {process.ExitCode}).");
            }
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    private static async Task RunIsolatedHost(bool valid)
    {
        var directory = Directory.GetCurrentDirectory();
        var dependencies = JObject.Parse(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "ZServer.SiloHost.deps.json")));
        Assert.Contains(dependencies["libraries"]!.Children<JProperty>(),
            item => item.Name.StartsWith("ZMap.Source.CloudOptimizedGeoTIFF/", StringComparison.Ordinal));
        var cog = Path.Combine(directory, "tiny-cog.tif");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "tiny-cog.tif"), cog, true);
        var config = new JObject
        {
            ["sourceSecurity"] = new JObject { ["allowedFileRoots"] = new JArray(directory) },
            ["sources"] = new JObject
            {
                ["cog"] = new JObject
                {
                    ["provider"] = "ZMap.Source.CloudOptimizedGeoTIFF.COGGeoTiffSource, ZMap.Source.CloudOptimizedGeoTIFF",
                    ["file"] = valid ? cog : Path.Combine(directory, "missing.tif")
                }
            },
            ["layers"] = new JObject { ["cog"] = new JObject { ["source"] = "cog" } }
        };
        var path = Path.Combine(directory, "config.json");
        await File.WriteAllTextAsync(path, config.ToString());
        using var host = Program.CreateHostBuilder(["--standalone", "true", "--config:address", path]).Build();
        var snapshots = host.Services.GetRequiredService<ConfigurationSnapshots>();
        Assert.Single(host.Services.GetServices<ConfigurationSnapshots>());
        if (!valid)
        {
            await Assert.ThrowsAnyAsync<Exception>(() => host.StartAsync());
            Assert.Throws<InvalidOperationException>(() => snapshots.Acquire());
            return;
        }
        await host.StartAsync();
        try
        {
            using var lease = snapshots.Acquire();
            Assert.NotNull(lease.LayerQuery);
            Assert.IsType<SiloPermissionService>(host.Services.GetRequiredService<IPermissionService>());
            var grain = host.Services.GetRequiredService<IGrainFactory>().GetGrain<IWMSGrain>(0);
            var response = await grain.GetMapAsync("cog", "", "EPSG:3857", "0,0,512,512", 256, 256,
                "image/png", false, "0xFFFFFF", 0, null, null, new Dictionary<string, object>());
            Assert.Null(response.Exception);
            Assert.NotEmpty(response.Body);
        }
        finally
        {
            await host.StopAsync();
        }
    }
}
