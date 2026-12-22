using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using Microsoft.Extensions.Logging;
using ZMap.Infrastructure;

namespace ZServer;

/// <summary>管理进程独占的瓦片缓存，并在后台回收不再持锁的实例目录。</summary>
internal sealed class SnapshotTileCache : IDisposable
{
    private static readonly ILogger Logger = Log.CreateLogger<SnapshotTileCache>();
    private static readonly SharedHolder Holder = new(() =>
        new SnapshotTileCache(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "cache", "wmts", "versions")));
    private readonly string _root;
    private readonly string _instance;
    private readonly FileStream _instanceLock;
    private readonly Timer _sweepTimer;
    private readonly ConcurrentDictionary<string, byte> _pending = new();
    private readonly Action<string> _deleteVersion;
    private int _sweeping;
    private int _disposed;
    private static FileShare LockShare => OperatingSystem.IsWindows() ? FileShare.Delete : FileShare.None;

    internal static SnapshotTileCache Shared => Holder.Get();

    /// <summary>原子注册实例；回收在后台执行，不阻塞注册。</summary>
    /// <param name="root">版本化瓦片缓存根目录。</param>
    internal SnapshotTileCache(string root, Action<string> deleteVersion = null)
    {
        _root = root ?? throw new ArgumentNullException(nameof(root));
        _deleteVersion = deleteVersion ?? (path => Directory.Delete(path, true));
        Directory.CreateDirectory(root);
        while (true)
        {
            var id = Guid.NewGuid().ToString("N");
            var staging = Path.Combine(root, ".new-" + id);
            Directory.CreateDirectory(staging);
            FileStream instanceLock;
            try
            {
                // 先持锁再发布目录；允许重命名目录，禁止其他进程打开锁文件。
                instanceLock = new FileStream(Path.Combine(staging, ".instance.lock"),
                    FileMode.CreateNew, FileAccess.ReadWrite, LockShare);
            }
            catch (IOException) when (!Directory.Exists(staging) || File.Exists(Path.Combine(staging, ".instance.lock")))
            {
                // 清理者可能在锁文件创建前认领了暂存目录；换一个标识重新注册。
                continue;
            }
            try
            {
                Directory.Move(staging, Path.Combine(root, id));
                _instance = id;
                _instanceLock = instanceLock;
                break;
            }
            catch
            {
                instanceLock.Dispose();
                throw;
            }
        }
        _sweepTimer = new Timer(_ => Sweep(), null, TimeSpan.Zero, TimeSpan.FromMinutes(1));
    }

    /// <summary>生成与本实例关联的新版本标识。</summary>
    /// <returns>由实例和快照标识组成的版本。</returns>
    internal string NewVersion() => _instance + "-" + Guid.NewGuid().ToString("N");

    /// <summary>在最后一个租约释放后删除版本缓存；失败时留待后续回收。</summary>
    /// <param name="version">由本实例生成的版本标识。</param>
    internal void Release(string version)
    {
        var parts = version.Split('-');
        if (parts.Length != 2 || parts[0] != _instance || !Guid.TryParseExact(parts[1], "N", out _))
            throw new ArgumentException("Invalid snapshot version.", nameof(version));
        _pending.TryAdd(parts[1], 0);
        TryDeleteVersion(parts[1]);
    }

    /// <summary>尝试回收失锁实例；并发清理者通过各目录的实例锁协调。</summary>
    internal void Sweep()
    {
        if (Interlocked.Exchange(ref _sweeping, 1) != 0) return;
        try
        {
            foreach (var version in _pending.Keys) TryDeleteVersion(version);
            foreach (var path in Directory.EnumerateDirectories(_root))
            {
                var name = Path.GetFileName(path);
                if (name == _instance) continue;
                var id = name.StartsWith(".new-", StringComparison.Ordinal) ? name[5..]
                    : name.StartsWith(".stale-", StringComparison.Ordinal) ? name[7..] : name;
                if (!Guid.TryParseExact(id, "N", out _)) continue;
                TryReclaim(path, name.StartsWith(".stale-", StringComparison.Ordinal));
            }
        }
        catch (IOException) { Logger.LogWarning("扫描旧瓦片缓存失败，将在下次重试"); }
        catch (UnauthorizedAccessException) { Logger.LogWarning("扫描旧瓦片缓存无权限，将在下次重试"); }
        finally { Volatile.Write(ref _sweeping, 0); }
    }

    // 已释放版本不会再有合法写入，失败项由周期回收重试。
    private void TryDeleteVersion(string version)
    {
        try
        {
            var path = Path.Combine(_root, _instance, version);
            if (Directory.Exists(path)) _deleteVersion(path);
            _pending.TryRemove(version, out _);
        }
        catch (IOException) { Logger.LogWarning("删除已释放版本的瓦片缓存失败，将在下次重试"); }
        catch (UnauthorizedAccessException) { Logger.LogWarning("删除已释放版本的瓦片缓存无权限，将在下次重试"); }
    }

    // 锁内只做原子重命名；递归删除独立于旧版全局锁和其他实例的注册。
    private void TryReclaim(string path, bool alreadyStale)
    {
        FileStream legacyGate = null;
        try
        {
            var lockPath = Path.Combine(path, ".instance.lock");
            if (!File.Exists(lockPath))
            {
                // 旧版可能正在全局锁下创建目录但尚未创建实例锁。
                legacyGate = new FileStream(Path.Combine(_root, ".cleanup.lock"), FileMode.OpenOrCreate,
                    FileAccess.ReadWrite, FileShare.None);
            }
            using var instanceLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, LockShare);
            var stale = path;
            if (!alreadyStale)
            {
                stale = Path.Combine(_root, ".stale-" + Guid.NewGuid().ToString("N"));
                Directory.Move(path, stale);
            }
            legacyGate?.Dispose();
            legacyGate = null;
            Directory.Delete(stale, true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { Logger.LogWarning("回收旧瓦片缓存无权限，将在下次重试"); }
        finally { legacyGate?.Dispose(); }
    }

    /// <summary>停止后台回收并释放实例锁，剩余缓存可由其他实例回收。</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        // 等待已启动的清理回调结束，避免释放实例锁后仍访问已由调用方删除的目录。
        using var stopped = new ManualResetEvent(false);
        if (_sweepTimer.Dispose(stopped))
            stopped.WaitOne();
        _instanceLock.Dispose();
    }

    /// <summary>仅缓存成功创建的实例，避免暂时性故障永久污染后续初始化。</summary>
    internal sealed class SharedHolder(Func<SnapshotTileCache> factory)
    {
        private readonly object _gate = new();
        private SnapshotTileCache _value;

        /// <summary>取得共享缓存；失败后下一次调用可重试。</summary>
        /// <returns>成功初始化的缓存。</returns>
        internal SnapshotTileCache Get()
        {
            lock (_gate) return _value ??= factory();
        }
    }
}
