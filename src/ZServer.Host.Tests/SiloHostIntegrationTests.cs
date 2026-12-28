using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;
using Orleans;
using Orleans.Runtime;
using SkiaSharp;
using Xunit;
using ZMap.Engine.Runtime;
using ZMap.Permission;
using ZServer.Interfaces.WMS;
using ZServer.Interfaces.Configuration;
using ZServer.Interfaces.WMTS;
using ZServer.Permission;
using ZServer.SiloHost;

namespace ZServer.Host.Tests;

/// <summary>验证独立 silo 的实际启动、配置发布和 Orleans grain 激活。</summary>
[Collection("WebApplication collection")]
public class SiloHostIntegrationTests
{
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
            await RunIsolatedHost(mode is "valid" or "runtime", mode == "runtime");
            return;
        }
        var directory = Path.Combine(Path.GetTempPath(), "zserver-silo-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            foreach (var scenario in new[] { "valid", "invalid", "runtime" })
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

    private static async Task RunIsolatedHost(bool valid, bool runtime)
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
        var args = runtime
            ? new[] { "--standalone", "true", "--config:address", path }
            : new[] { "--standalone", "true", "--config:address", path };
        using var host = Program.CreateHostBuilder(args).Build();
        var runtimeSnapshots = host.Services.GetRequiredService<IRuntimeSnapshotManager>();
        var coordinator = host.Services.GetService<IConfigurationCoordinator>();
        Assert.NotNull(coordinator);
        Assert.False(coordinator.IsEnabled);
        if (!valid)
        {
            await host.StartAsync();
            var invalidRefresher = host.Services.GetRequiredService<RefreshConfigService>();
            await Assert.ThrowsAnyAsync<Exception>(() => invalidRefresher.RefreshAsync(
                host.Services.GetRequiredService<Store.IJsonStoreProvider>(), NullLogger.Instance));
            Assert.False(runtimeSnapshots.IsReady);
            await host.StopAsync();
            return;
        }
        await host.StartAsync();
        try
        {
            await host.Services.GetRequiredService<RefreshConfigService>().RefreshAsync(
                host.Services.GetRequiredService<Store.IJsonStoreProvider>(), NullLogger.Instance);
            Assert.True(runtimeSnapshots.IsReady);
            Assert.IsType<PermissionService>(host.Services.GetRequiredService<IPermissionService>());
            var grainFactory = host.Services.GetRequiredService<IGrainFactory>();
            var configurationGrain = grainFactory.GetGrain<IConfigurationGrain>(0);
            Assert.True(await configurationGrain.TryRenewLeaseAsync("integration-manager", 30));
            var clusterPublished = await configurationGrain.PublishAsync("integration-manager",
                new ClusterConfigurationPayload
                {
                    Fingerprint = "fp-integration",
                    ConfigurationHash = "cfg-integration",
                    ConfigurationJson = "[{}]",
                    SldFiles = [new ClusterConfigurationFile { Name = "a.xml", Content = [1] }]
                });
            Assert.Equal(1, clusterPublished.Version);
            var secondPublished = await configurationGrain.PublishAsync("integration-manager",
                new ClusterConfigurationPayload
                {
                    Fingerprint = "fp-integration-2",
                    ConfigurationHash = "cfg-integration-2",
                    ConfigurationJson = "[{\"revision\":2}]",
                    SldFiles = [new ClusterConfigurationFile { Name = "b.xml", Content = [2, 3] }]
                });
            Assert.Equal(2, secondPublished.Version);
            await grainFactory.GetGrain<IManagementGrain>(0)
                .DeactivateGrain(configurationGrain.GetGrainId());
            var reloadedConfigurationGrain = grainFactory.GetGrain<IConfigurationGrain>(0);
            var clusterMetadata = await reloadedConfigurationGrain.GetMetadataAsync();
            Assert.Equal(2, clusterMetadata.Version);
            Assert.Equal("fp-integration-2", clusterMetadata.Fingerprint);
            Assert.Equal("cfg-integration-2", clusterMetadata.ConfigurationHash);
            var clusterPayload = await reloadedConfigurationGrain.GetPayloadAsync(2);
            Assert.NotNull(clusterPayload);
            Assert.Equal("[{\"revision\":2}]", clusterPayload.ConfigurationJson);
            var sld = Assert.Single(clusterPayload.SldFiles);
            Assert.Equal("b.xml", sld.Name);
            Assert.Equal(new byte[] { 2, 3 }, sld.Content);
            Assert.False(await reloadedConfigurationGrain.TryRenewLeaseAsync("other-manager", 30));
            var grain = host.Services.GetRequiredService<IGrainFactory>().GetGrain<IWMSGrain>(0);
            var response = await grain.GetMapAsync("cog", "", "EPSG:3857", "0,0,512,512", 256, 256,
                "image/png", false, "0xFFFFFF", 0, null, null, new Dictionary<string, object>());
            Assert.Null(response.Exception);
            Assert.NotEmpty(response.Body);
            using var bitmap = SKBitmap.Decode(response.Body);
            Assert.NotNull(bitmap);
            Assert.Contains(bitmap.Pixels, pixel =>
                pixel.Alpha > 0 && (pixel.Red > pixel.Green + 20 || pixel.Green > pixel.Red + 20));

            using var runtimeLease = runtimeSnapshots.Acquire();
            Assert.True(runtimeLease.Snapshot.TryGetGridSet("EPSG:3857", out var gridSet));
            Assert.NotNull(gridSet);
            var matrix = gridSet.GetNearestMatrix(3571.4285714285716);
            Assert.NotNull(matrix);
            var tile = gridSet.GetTileCoordinate(128, 384, matrix.Name);
            var wmts = host.Services.GetRequiredService<IGrainFactory>().GetGrain<IWMTSGrain>("cog");
            var tileResponse = await wmts.GetTileAsync("cog", "", "image/png", "EPSG:3857", matrix.Name,
                tile.Y, tile.X, null, new Dictionary<string, object>());
            Assert.Null(tileResponse.Exception);
            using var tileBitmap = SKBitmap.Decode(tileResponse.Body);
            Assert.NotNull(tileBitmap);
            Assert.Contains(tileBitmap.Pixels, pixel =>
                pixel.Alpha > 0 && (pixel.Red > pixel.Green + 20 || pixel.Green > pixel.Red + 20));
        }
        finally
        {
            await host.StopAsync();
        }
    }
}
