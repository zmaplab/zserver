using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;
using ZMap.Infrastructure;
using ZMap.Model;
using ZMap.Source.ShapeFile;
using ZServer.Model;
using ZServer.Runtime;
using ZServer.Secrets;

namespace ZServer.Tests;

/// <summary>验证瓦片缓存的租约生命周期与实例间安全回收。</summary>
public class SnapshotTileCacheTests
{
    /// <summary>并发请求持有旧租约期间保留旧瓦片，失败候选不影响现有缓存。</summary>
    /// <returns>异步验证任务。</returns>
    [Fact]
    public async Task RetiredVersionLivesUntilLastConcurrentLease()
    {
        using var snapshots = new RuntimeSnapshots(async (configurations, version, cancellationToken) =>
        {
            var store = new ConfigurationModelStore([new ShapeFileSourceProvider()], new EnvironmentSecretResolver());
            var model = await store.BuildAsync(configurations, cancellationToken);
            return new RuntimeSnapshotBuilder().Build(model, version);
        });
        await snapshots.PublishAsync([new JObject()]);
        using var first = snapshots.Acquire();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var concurrent = Task.Run(async () =>
        {
            using var lease = snapshots.Acquire();
            entered.SetResult();
            await resume.Task;
            var path = Utility.GetWmtsPath("roads", null, "image/png", "grid", "0", 0, 0, false, null, lease.Snapshot.TileCacheVersion).FullPath;
            Assert.Equal("old", await File.ReadAllTextAsync(path));
        });
        await entered.Task;
        var oldPath = Utility.GetWmtsPath("roads", null, "image/png", "grid", "0", 0, 0, false, null, first.Snapshot.TileCacheVersion).FullPath;
        Directory.CreateDirectory(Path.GetDirectoryName(oldPath)!);
        await File.WriteAllTextAsync(oldPath, "old");
        await Assert.ThrowsAsync<ModelValidationException>(() =>
            snapshots.PublishAsync([JObject.Parse("""{"layers":{"invalid":{"source":"missing"}}}""")]));
        Assert.Equal("old", await File.ReadAllTextAsync(oldPath));
        await snapshots.PublishAsync([new JObject()]);
        using var current = snapshots.Acquire();
        var newPath = Utility.GetWmtsPath("roads", null, "image/png", "grid", "0", 0, 0, false, null, current.Snapshot.TileCacheVersion).FullPath;
        Directory.CreateDirectory(Path.GetDirectoryName(newPath)!);
        await File.WriteAllTextAsync(newPath, "new");
        first.Dispose();
        Assert.Equal("old", await File.ReadAllTextAsync(oldPath));
        resume.SetResult();
        await concurrent;
        Assert.False(File.Exists(oldPath));
        Assert.Equal("new", await File.ReadAllTextAsync(newPath));
    }

    /// <summary>启动清理跳过持锁实例，在锁释放后回收其陈旧目录。</summary>
    [Fact]
    public void StartupCleanupPreservesActiveInstancesAndReclaimsStaleOnes()
    {
        var root = Path.Combine(Path.GetTempPath(), "zserver-versions-" + Guid.NewGuid().ToString("N"));
        try
        {
            var first = new SnapshotTileCache(root);
            var version = first.NewVersion().Split('-');
            var directory = Path.Combine(root, version[0], version[1]);
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "tile"), "active");
            using (var second = new SnapshotTileCache(root))
            {
                second.Sweep();
                Assert.True(File.Exists(Path.Combine(directory, "tile")));
            }
            first.Dispose();
            using (var third = new SnapshotTileCache(root))
                Assert.True(SpinWait.SpinUntil(() =>
                {
                    third.Sweep();
                    return !Directory.Exists(Path.Combine(root, version[0]));
                }, TimeSpan.FromSeconds(5)));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    /// <summary>真实跨进程锁保护并发写入，强制中断后回收失锁目录。</summary>
    /// <returns>异步验证任务。</returns>
    [Fact]
    public async Task StartupCleanupRespectsOtherProcess()
    {
        const string key = "SNAPSHOT_CACHE_TEST_ROOT";
        var childRoot = Environment.GetEnvironmentVariable(key);
        if (childRoot != null)
        {
            using var owner = new SnapshotTileCache(childRoot);
            var parts = owner.NewVersion().Split('-');
            var path = Path.Combine(childRoot, parts[0], parts[1]);
            Directory.CreateDirectory(path);
            await File.WriteAllTextAsync(Path.Combine(path, "tile"), "active");
            await File.WriteAllTextAsync(Path.Combine(childRoot, "ready"), parts[0]);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while (true)
            {
                await File.WriteAllTextAsync(Path.Combine(path, "tile"), "active", timeout.Token);
                await Task.Delay(25, timeout.Token);
            }
        }

        var root = Path.Combine(Path.GetTempPath(), "zserver-cache-process-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        using var process = new Process { StartInfo = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true } };
        process.StartInfo.ArgumentList.Add("vstest");
        process.StartInfo.ArgumentList.Add(typeof(SnapshotTileCacheTests).Assembly.Location);
        process.StartInfo.ArgumentList.Add("--TestCaseFilter:FullyQualifiedName~StartupCleanupRespectsOtherProcess");
        process.StartInfo.Environment[key] = root;
        try
        {
            Assert.True(process.Start());
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var ready = Path.Combine(root, "ready");
            while (!File.Exists(ready))
            {
                Assert.False(process.HasExited, "Cache owner exited before obtaining its lock.");
                await Task.Delay(25, timeout.Token);
            }
            var owner = (await File.ReadAllTextAsync(ready)).Trim();
            using (var active = new SnapshotTileCache(root))
            {
                for (var i = 0; i < 10; i++)
                {
                    active.Sweep();
                    await Task.Delay(25, timeout.Token);
                }
                Assert.True(Directory.Exists(Path.Combine(root, owner)));
            }
            process.Kill(true);
            await process.WaitForExitAsync(timeout.Token);
            await Task.WhenAll(output, error);
            using (var restarted = new SnapshotTileCache(root))
                Assert.True(SpinWait.SpinUntil(() =>
                {
                    restarted.Sweep();
                    return !Directory.Exists(Path.Combine(root, owner));
                }, TimeSpan.FromSeconds(5)));
        }
        finally
        {
            if (!process.HasExited) process.Kill(true);
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    /// <summary>暂时性初始化异常不会永久缓存，后续调用可正常创建实例。</summary>
    [Fact]
    public void FailedInitializationCanBeRetried()
    {
        var root = Path.Combine(Path.GetTempPath(), "zserver-retry-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(root, "blocking file");
        var holder = new SnapshotTileCache.SharedHolder(() => new SnapshotTileCache(root));
        try
        {
            Assert.Throws<IOException>(() => holder.Get());
            File.Delete(root);
            using var cache = holder.Get();
            Assert.Same(cache, holder.Get());
        }
        finally
        {
            if (File.Exists(root)) File.Delete(root);
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    /// <summary>版本删除暂时失败时保留重试项，并在后续清理中完成回收。</summary>
    [Fact]
    public void FailedVersionDeletionIsRetried()
    {
        var root = Path.Combine(Path.GetTempPath(), "zserver-delete-retry-" + Guid.NewGuid().ToString("N"));
        var attempts = 0;
        try
        {
            using var cache = new SnapshotTileCache(root, path =>
            {
                if (Interlocked.Increment(ref attempts) == 1) throw new IOException("transient failure");
                Directory.Delete(path, true);
            });
            var version = cache.NewVersion();
            var parts = version.Split('-');
            var path = Path.Combine(root, parts[0], parts[1]);
            Directory.CreateDirectory(path);
            File.WriteAllText(Path.Combine(path, "tile"), "old");
            cache.Release(version);
            Assert.True(SpinWait.SpinUntil(() =>
            {
                cache.Sweep();
                return !Directory.Exists(path);
            }, TimeSpan.FromSeconds(5)));
            Assert.True(attempts >= 2);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    /// <summary>另一进程持有旧版全局锁超过原超时期间，新实例仍能启动。</summary>
    /// <returns>异步验证任务。</returns>
    [Fact]
    public async Task LongHeldLegacyLockDoesNotBlockStartup()
    {
        const string key = "SNAPSHOT_CACHE_GATE_ROOT";
        var childRoot = Environment.GetEnvironmentVariable(key);
        if (childRoot != null)
        {
            using var gate = new FileStream(Path.Combine(childRoot, ".cleanup.lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
            await File.WriteAllTextAsync(Path.Combine(childRoot, "gate-ready"), "ready");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while (!File.Exists(Path.Combine(childRoot, "gate-stop"))) await Task.Delay(25, timeout.Token);
            return;
        }
        var root = Path.Combine(Path.GetTempPath(), "zserver-gate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        using var process = new Process { StartInfo = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true } };
        process.StartInfo.ArgumentList.Add("vstest");
        process.StartInfo.ArgumentList.Add(typeof(SnapshotTileCacheTests).Assembly.Location);
        process.StartInfo.ArgumentList.Add("--TestCaseFilter:FullyQualifiedName~LongHeldLegacyLockDoesNotBlockStartup");
        process.StartInfo.Environment[key] = root;
        try
        {
            Assert.True(process.Start());
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while (!File.Exists(Path.Combine(root, "gate-ready")))
            {
                Assert.False(process.HasExited);
                await Task.Delay(25, timeout.Token);
            }
            await Task.Delay(TimeSpan.FromSeconds(6), timeout.Token);
            using (var cache = await Task.Run(() => new SnapshotTileCache(root), timeout.Token).WaitAsync(TimeSpan.FromSeconds(3)))
                Assert.NotNull(cache.NewVersion());
            await File.WriteAllTextAsync(Path.Combine(root, "gate-stop"), "", timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            await Task.WhenAll(stdout, stderr);
            Assert.Equal(0, process.ExitCode);
        }
        finally
        {
            if (!process.HasExited) process.Kill(true);
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}
