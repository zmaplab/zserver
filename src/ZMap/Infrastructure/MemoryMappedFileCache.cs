using System.IO.MemoryMappedFiles;

namespace ZMap.Infrastructure;

/// <summary>
/// 复用文件的内存映射，并在空闲或超出容量后释放底层原生句柄。
/// </summary>
public sealed class MemoryMappedFileCache : IDisposable
{
    private readonly ResourceCache<string, MemoryMappedFile> _resources;

    /// <summary>
    /// 进程内共享的默认实例。
    /// </summary>
    public static MemoryMappedFileCache Shared { get; } = new();

    /// <summary>
    /// 使用默认的 32 个映射和 5 分钟空闲过期时间创建缓存。
    /// </summary>
    public MemoryMappedFileCache()
        : this(32, TimeSpan.FromMinutes(5))
    {
    }

    /// <summary>
    /// 创建可配置的内存映射缓存。
    /// </summary>
    /// <param name="maximumEntryCount">允许保留的映射数量，必须大于零。</param>
    /// <param name="idleTimeout">映射空闲多久后允许回收，必须大于零。</param>
    public MemoryMappedFileCache(int maximumEntryCount, TimeSpan idleTimeout)
    {
        _resources = new ResourceCache<string, MemoryMappedFile>(
            maximumEntryCount,
            idleTimeout,
            OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal);
    }

    /// <summary>
    /// 获取指定文件的映射租约。
    /// </summary>
    /// <param name="path">文件路径，缓存使用其绝对路径作为键。</param>
    /// <returns>调用方必须释放的映射租约。</returns>
    /// <exception cref="ArgumentException">文件路径为空。</exception>
    public Lease Acquire(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("File path cannot be empty.", nameof(path));
        }

        var fullPath = Path.GetFullPath(path);
        var lease = _resources.Acquire(
            fullPath,
            static filePath => MemoryMappedFile.CreateFromFile(
                filePath,
                FileMode.Open,
                null,
                0L,
                MemoryMappedFileAccess.Read));
        return new Lease(lease);
    }

    /// <summary>
    /// 释放缓存及其未被租约占用的映射。
    /// </summary>
    public void Dispose()
    {
        _resources.Dispose();
    }

    /// <summary>
    /// 表示一次读取对映射的使用权。
    /// </summary>
    public sealed class Lease : IDisposable
    {
        private ResourceCache<string, MemoryMappedFile>.ResourceLease<MemoryMappedFile> _lease;

        internal Lease(
            ResourceCache<string, MemoryMappedFile>.ResourceLease<MemoryMappedFile> lease)
        {
            _lease = lease;
        }

        /// <summary>
        /// 创建只读视图流。
        /// </summary>
        /// <param name="offset">视图起始偏移。</param>
        /// <param name="size">视图大小，零表示使用剩余文件。</param>
        /// <returns>调用方必须释放的视图流。</returns>
        public MemoryMappedViewStream CreateViewStream(long offset = 0, long size = 0)
        {
            return GetResource().CreateViewStream(offset, size, MemoryMappedFileAccess.Read);
        }

        /// <summary>
        /// 创建只读视图访问器。
        /// </summary>
        /// <param name="offset">视图起始偏移。</param>
        /// <param name="size">视图大小，零表示使用剩余文件。</param>
        /// <returns>调用方必须释放的视图访问器。</returns>
        public MemoryMappedViewAccessor CreateViewAccessor(long offset = 0, long size = 0)
        {
            return GetResource().CreateViewAccessor(offset, size, MemoryMappedFileAccess.Read);
        }

        /// <summary>
        /// 释放当前租约。
        /// </summary>
        public void Dispose()
        {
            System.Threading.Interlocked.Exchange(ref _lease, null)?.Dispose();
        }

        private MemoryMappedFile GetResource()
        {
            return (_lease ?? throw new ObjectDisposedException(nameof(Lease))).Resource;
        }
    }
}
