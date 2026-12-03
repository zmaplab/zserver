using System;
using System.IO;
using System.Threading.Tasks;
using Xunit;
using ZMap.Infrastructure;

namespace ZServer.Tests;

/// <summary>验证共享内存映射的租约生命周期和并发读取。</summary>
public class MemoryMappedFileCacheTests
{
    /// <summary>缓存关闭后，已有租约仍可读取直到释放。</summary>
    [Fact]
    public void ActiveLeaseSurvivesCacheDisposal()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, [42]);
            using var cache = new MemoryMappedFileCache();
            using var lease = cache.Acquire(path);
            cache.Dispose();
            using var view = lease.CreateViewAccessor();
            Assert.Equal(42, view.ReadByte(0));
            Assert.Throws<ObjectDisposedException>(() => cache.Acquire(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>并发租约使用独立视图且返回一致的数据。</summary>
    [Fact]
    public async Task ConcurrentLeasesReadIndependently()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, [1, 2, 3, 4]);
            using var cache = new MemoryMappedFileCache();
            var tasks = new Task[32];
            for (var i = 0; i < tasks.Length; i++)
            {
                tasks[i] = Task.Run(() =>
                {
                    using var lease = cache.Acquire(path);
                    using var view = lease.CreateViewStream();
                    Assert.Equal(1, view.ReadByte());
                    Assert.Equal(2, view.ReadByte());
                });
            }

            await Task.WhenAll(tasks);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
