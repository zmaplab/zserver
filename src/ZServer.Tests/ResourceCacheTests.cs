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
    /// 被容量驱逐的资源在活跃租约释放前不应被 Dispose。
    /// </summary>
    [Fact]
    public void EvictedResourceWaitsForActiveLease()
    {
        using var cache = new ResourceCache<string, TestResource>(1, TimeSpan.FromMinutes(5));
        using var firstLease = cache.Acquire("first", _ => new TestResource());
        var first = firstLease.Resource;

        using (cache.Acquire("second", _ => new TestResource()))
        {
            Assert.False(first.IsDisposed);
        }

        Assert.False(first.IsDisposed);
        firstLease.Dispose();
        Assert.True(first.IsDisposed);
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
