using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ZServer.Caching;

/// <summary>基于版本化目录与原子临时文件发布的文件瓦片缓存。</summary>
public sealed class FileTileCache : ITileCache, IDisposable
{
    private readonly string _root;
    private readonly Action<string> _deleteVersion;
    private readonly object _gate = new();
    private TileCacheCleanupService _cleanup;
    private int _disposed;

    /// <summary>创建使用默认缓存目录的文件瓦片缓存。</summary>
    public FileTileCache() : this(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "cache", "wmts", "versions"))
    {
    }

    /// <summary>创建指定根目录的文件瓦片缓存；初始化延迟到首次创建版本时执行。</summary>
    /// <param name="root">版本化瓦片缓存根目录。</param>
    /// <param name="deleteVersion">测试或自定义回收使用的版本删除回调。</param>
    internal FileTileCache(string root, Action<string> deleteVersion = null)
    {
        _root = root ?? throw new ArgumentNullException(nameof(root));
        _deleteVersion = deleteVersion;
    }

    /// <inheritdoc />
    public TileCacheVersion CreateVersion()
    {
        var cleanup = GetCleanup();
        var value = cleanup.NewVersion();
        var parts = value.Split('-');
        return new TileCacheVersion(parts[0], parts[1], version => cleanup.Release(version.Value));
    }

    /// <inheritdoc />
    public bool TryOpenRead(TileCacheKey key, TileCacheVersion version, out Stream stream)
    {
        var path = GetPath(key, version);
        if (!File.Exists(path) || new FileInfo(path).Length == 0)
        {
            stream = null;
            return false;
        }

        stream = File.OpenRead(path);
        return true;
    }

    /// <inheritdoc />
    public Task<Stream> SaveAsync(TileCacheKey key, TileCacheVersion version, Stream image,
        CancellationToken cancellationToken)
    {
        return CacheImageAsync(GetPath(key, version), image, cancellationToken);
    }

    /// <summary>计算缓存文件路径，供诊断和测试定位当前快照的瓦片。</summary>
    /// <param name="key">瓦片逻辑键。</param>
    /// <param name="version">由本缓存创建的版本。</param>
    /// <returns>版本化缓存文件的完整路径。</returns>
    public string GetPath(TileCacheKey key, TileCacheVersion version)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(version);
        TileCacheCleanupService cleanup;
        lock (_gate)
        {
            cleanup = _cleanup;
        }
        if (cleanup == null || !string.Equals(cleanup.InstanceId, version.InstanceId, StringComparison.Ordinal))
            throw new ArgumentException("The cache version does not belong to this cache.", nameof(version));
        return Path.Combine(_root, version.InstanceId, version.SnapshotId,
            key.Digest[..2], key.Digest + key.ImageExtension);
    }

    /// <summary>缓存图像并返回可从头读取的响应流，兼容后端返回不可定位的流。</summary>
    /// <param name="path">目标缓存文件路径。</param>
    /// <param name="image">调用方转交所有权的可读图像流。</param>
    /// <param name="cancellationToken">复制及发布操作的取消信号。</param>
    /// <returns>由调用方释放的响应流，位置位于开头。</returns>
    internal static async Task<Stream> CacheImageAsync(string path, Stream image, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(image);
        if (!image.CanSeek)
        {
            var buffer = new MemoryStream();
            try
            {
                // 缓存和 HTTP 响应都需要完整图像；不可定位流只能读取一次。
                await using (image)
                    await image.CopyToAsync(buffer, cancellationToken);
                image = buffer;
            }
            catch
            {
                await buffer.DisposeAsync();
                throw;
            }
        }

        try
        {
            await WriteCacheAsync(path, image, cancellationToken);
            image.Position = 0;
            return image;
        }
        catch
        {
            await image.DisposeAsync();
            throw;
        }
    }

    /// <summary>以临时文件原子发布非空瓦片，失败或取消时清理未完成的数据。</summary>
    /// <param name="path">目标缓存文件路径；不得为空。</param>
    /// <param name="image">待写入的图像流；不得为 null 或空。</param>
    /// <param name="cancellationToken">写入及发布操作的取消信号。</param>
    /// <returns>缓存发布完成后的任务。</returns>
    internal static async Task WriteCacheAsync(string path, Stream image,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(image);
        if (ReferenceEquals(image, Stream.Null) || image.CanSeek && image.Length == 0)
            throw new InvalidOperationException("Refusing to cache an empty image.");
        cancellationToken.ThrowIfCancellationRequested();
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var output = CreateCacheTemporaryFile(temporary))
            {
                if (image.CanSeek)
                {
                    image.Position = 0;
                }

                await image.CopyToAsync(output, cancellationToken);
                if (output.Length == 0)
                    throw new InvalidOperationException("Refusing to cache an empty image.");
                await output.FlushAsync(cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, path, true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
            if (!File.Exists(path))
                TryDeleteEmptyCacheDirectory(directory);
        }
    }

    private static FileStream CreateCacheTemporaryFile(string path)
    {
        try
        {
            return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (DirectoryNotFoundException)
        {
            // 并发失败请求可能刚清理空目录，重建一次后继续创建临时文件。
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
    }

    private static void TryDeleteEmptyCacheDirectory(string directory)
    {
        if (string.IsNullOrEmpty(directory)) return;
        try
        {
            if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
                Directory.Delete(directory);
        }
        catch (IOException)
        {
            // 其它请求可能正在写入该目录。
        }
        catch (UnauthorizedAccessException)
        {
            // 清理失败不能掩盖原始写入或取消异常。
        }
    }

    private TileCacheCleanupService GetCleanup()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            return _cleanup ??= new TileCacheCleanupService(_root, _deleteVersion);
        }
    }

    /// <summary>停止后台清理并释放实例锁。</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        TileCacheCleanupService cleanup;
        lock (_gate) cleanup = _cleanup;
        cleanup?.Dispose();
    }
}
