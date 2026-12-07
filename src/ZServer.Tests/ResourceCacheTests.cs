using System;
using Xunit;
using ZMap.Infrastructure;

namespace ZServer.Tests;

/// <summary>
/// 验证可释放资源缓存的容量驱逐和租约生命周期。
/// </summary>
public class ResourceCacheTests
{
    /// <summary>
    /// 活跃资源不会因容量压力被驱逐，相同键始终复用该资源。
    /// </summary>
    [Fact]
    public void ActiveLeasePreventsEvictionAndDuplicateResources()
    {
        using var cache = new ResourceCache<string, TestResource>(1, TimeSpan.FromMinutes(5), protectActiveResources: true);
        using var firstLease = cache.Acquire("first", _ => new TestResource());
        var first = firstLease.Resource;

        Assert.Throws<InvalidOperationException>(() => cache.Acquire("second", _ => new TestResource()));
        using var sameLease = cache.Acquire("first", _ => new TestResource());
        Assert.Same(first, sameLease.Resource);
        Assert.False(first.IsDisposed);
        firstLease.Dispose();
        Assert.False(first.IsDisposed);
        sameLease.Dispose();
        using var second = cache.Acquire("second", _ => new TestResource());
        Assert.True(first.IsDisposed);
    }

    /// <summary>图片等缓存可逐出活跃条目，资源在最终租约释放后才销毁。</summary>
    [Fact]
    public void EvictionPreservesActiveResourceUntilLeaseEnds()
    {
        using var cache = new ResourceCache<string, TestResource>(1, TimeSpan.FromMinutes(5));
        var first = cache.Acquire("first", _ => new TestResource());
        var resource = first.Resource;
        using var second = cache.Acquire("second", _ => new TestResource());
        Assert.False(resource.IsDisposed);
        first.Dispose();
        Assert.True(resource.IsDisposed);
        Assert.False(second.Resource.IsDisposed);
    }

    /// <summary>缓存释放时活跃资源一直保留到最后一个租约释放。</summary>
    [Fact]
    public void DisposingCacheWaitsForLastLease()
    {
        var cache = new ResourceCache<string, TestResource>(1, TimeSpan.FromMinutes(5));
        var first = cache.Acquire("a", _ => new TestResource());
        var second = cache.Acquire("a", _ => new TestResource());
        var resource = first.Resource;
        cache.Dispose();
        first.Dispose();
        Assert.False(resource.IsDisposed);
        second.Dispose();
        Assert.True(resource.IsDisposed);
        Assert.Throws<ObjectDisposedException>(() => cache.Acquire("a", _ => new TestResource()));
    }

    private sealed class TestResource : IDisposable
    {
        public bool IsDisposed { get; private set; }

        public void Dispose()
        {
            IsDisposed = true;
        }
    }
}
