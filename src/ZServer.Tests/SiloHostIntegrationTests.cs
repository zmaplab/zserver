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
using SkiaSharp;
using Xunit;
using ZMap.Permission;
using ZServer.Interfaces.WMS;
using ZServer.Interfaces.WMTS;
using ZServer.Permission;
using ZServer.SiloHost;

namespace ZServer.Tests;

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
        var runtimeSnapshots = host.Services.GetRequiredService<ZServer.Runtime.RuntimeSnapshots>();
        if (!valid)
        {
            await Assert.ThrowsAnyAsync<Exception>(() => host.StartAsync());
            Assert.False(runtimeSnapshots.IsReady);
            return;
        }
        await host.StartAsync();
        try
        {
            Assert.True(runtimeSnapshots.IsReady);
            Assert.IsType<PermissionService>(host.Services.GetRequiredService<IPermissionService>());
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
            var gridSet = await runtimeLease.Snapshot.GridSets.FindAsync("EPSG:3857");
            Assert.NotNull(gridSet);
            var matrix = gridSet.GetNearestLevel(3571.4285714285716);
            Assert.NotNull(matrix);
            var tile = gridSet.GetTileCoordForXyAndZ(128, 384, matrix.Name);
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
