using System.Threading;

namespace ZMap.Infrastructure;

/// <summary>
/// 使用 <see cref="IMemoryCache"/> 管理可释放资源，并通过租约延迟资源释放。
/// 缓存容量按条目数限制；过期或被压缩的资源会等待所有活跃租约结束后再释放。
/// </summary>
/// <typeparam name="TKey">资源键类型。</typeparam>
/// <typeparam name="TResource">资源类型。</typeparam>
public sealed class ResourceCache<TKey, TResource> : IDisposable
    where TKey : notnull
    where TResource : class, IDisposable
{
    private readonly Lock _sync = new();
    private readonly Dictionary<TKey, ResourceEntry> _entries;
    private readonly MemoryCache _cache;
    private readonly int _maximumEntryCount;
    private readonly TimeSpan _idleTimeout;
    private bool _disposed;

    /// <summary>
    /// 创建资源缓存。
    /// </summary>
    /// <param name="maximumEntryCount">最多保留的缓存条目数，必须大于零。</param>
    /// <param name="idleTimeout">条目无访问租约后的滑动过期时间，必须大于零。</param>
    /// <param name="comparer">资源键比较器；未提供时使用默认比较器。</param>
    public ResourceCache(
        int maximumEntryCount,
        TimeSpan idleTimeout,
        IEqualityComparer<TKey> comparer = null)
    {
        if (maximumEntryCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumEntryCount));
        }

        if (idleTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(idleTimeout));
        }

        _maximumEntryCount = maximumEntryCount;
        _idleTimeout = idleTimeout;
        _entries = new Dictionary<TKey, ResourceEntry>(comparer);
        _cache = new MemoryCache(new MemoryCacheOptions
        {
            SizeLimit = maximumEntryCount,
            ExpirationScanFrequency = TimeSpan.FromMinutes(1),
            CompactionPercentage = 0.05
        });
    }

    /// <summary>
    /// 创建默认容量为 32 条、空闲 5 分钟过期的资源缓存。
    /// </summary>
    public ResourceCache()
        : this(32, TimeSpan.FromMinutes(5))
    {
    }

    /// <summary>
    /// 获取资源租约；缓存未命中时使用工厂创建资源。
    /// </summary>
    /// <param name="key">资源键。</param>
    /// <param name="factory">资源创建工厂，不得返回空值。</param>
    /// <returns>调用方必须释放的资源租约。</returns>
    /// <exception cref="ArgumentNullException">键或工厂为空。</exception>
    /// <exception cref="InvalidOperationException">工厂返回空资源。</exception>
    /// <exception cref="ObjectDisposedException">缓存已释放。</exception>
    public ResourceLease<TResource> Acquire(TKey key, Func<TKey, TResource> factory)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(factory);

        lock (_sync)
        {
            ThrowIfDisposed();

            if (_entries.TryGetValue(key, out var existing) &&
                _cache.TryGetValue(key, out ResourceEntry cached) &&
                ReferenceEquals(existing, cached) &&
                existing.TryAcquire(out var lease))
            {
                return lease;
            }

            RetireEntry(key);
            EvictForCapacity();
            var resource = factory(key);
            if (resource == null)
            {
                throw new InvalidOperationException("The resource factory returned null.");
            }

            var entry = new ResourceEntry(resource);
            _entries[key] = entry;
            _cache.Set(
                key,
                entry,
                new MemoryCacheEntryOptions
                {
                    Size = 1,
                    SlidingExpiration = _idleTimeout
                }.RegisterPostEvictionCallback(OnEvicted));

            entry.TryAcquire(out lease);
            return lease;
        }
    }

    /// <summary>
    /// 释放缓存。活跃租约结束后，其资源也会释放。
    /// </summary>
    public void Dispose()
    {
        List<ResourceEntry> entries;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            entries = new List<ResourceEntry>(_entries.Values);
            _entries.Clear();
            _cache.Dispose();
        }

        foreach (var entry in entries)
        {
            entry.Retire();
        }
    }

    private void OnEvicted(object key, object value, EvictionReason reason, object state)
    {
        if (key is not TKey typedKey || value is not ResourceEntry entry)
        {
            return;
        }

        lock (_sync)
        {
            if (_entries.TryGetValue(typedKey, out var current) &&
                ReferenceEquals(current, entry))
            {
                _entries.Remove(typedKey);
            }
        }

        entry.Retire();
    }

    private void RetireEntry(TKey key)
    {
        if (_entries.Remove(key, out var entry))
        {
            _cache.Remove(key);
            entry.Retire();
        }
    }

    private void EvictForCapacity()
    {
        while (_entries.Count >= _maximumEntryCount)
        {
            var candidate = default(KeyValuePair<TKey, ResourceEntry>);
            var found = false;
            foreach (var entry in _entries)
            {
                if (!found || entry.Value.LastUsedUtc < candidate.Value.LastUsedUtc)
                {
                    candidate = entry;
                    found = true;
                }
            }

            if (!found || !_entries.Remove(candidate.Key, out var retired))
            {
                return;
            }

            _cache.Remove(candidate.Key);
            retired.Retire();
        }
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(ResourceCache<,>));
        }
    }

    /// <summary>
    /// 资源缓存中的单个租约。
    /// </summary>
    /// <typeparam name="TValue">资源类型。</typeparam>
    public sealed class ResourceLease<TValue> : IDisposable
        where TValue : class, IDisposable
    {
        private ResourceEntry _entry;

        private ResourceLease(ResourceEntry entry)
        {
            _entry = entry;
            Resource = entry.Resource as TValue;
        }

        /// <summary>
        /// 当前租约对应的资源。
        /// </summary>
        public TValue Resource { get; }

        /// <summary>
        /// 释放租约。
        /// </summary>
        public void Dispose()
        {
            Interlocked.Exchange(ref _entry, null)?.Release();
        }

        internal static ResourceLease<TValue> Create(ResourceEntry entry)
        {
            return new ResourceLease<TValue>(entry);
        }
    }

    internal sealed class ResourceEntry
    {
        private readonly object _sync = new();
        private int _leaseCount;
        private bool _retired;
        private bool _disposed;
        private DateTime _lastUsedUtc = DateTime.UtcNow;

        public ResourceEntry(TResource resource)
        {
            Resource = resource;
        }

        public TResource Resource { get; }

        public DateTime LastUsedUtc
        {
            get
            {
                lock (_sync)
                {
                    return _lastUsedUtc;
                }
            }
        }

        public bool TryAcquire(out ResourceLease<TResource> lease)
        {
            lock (_sync)
            {
                if (_retired)
                {
                    lease = null;
                    return false;
                }

                _leaseCount++;
                _lastUsedUtc = DateTime.UtcNow;
                lease = ResourceLease<TResource>.Create(this);
                return true;
            }
        }

        public void Retire()
        {
            bool dispose;
            lock (_sync)
            {
                if (_retired)
                {
                    return;
                }

                _retired = true;
                dispose = _leaseCount == 0;
            }

            if (dispose)
            {
                DisposeResource();
            }
        }

        public void Release()
        {
            bool dispose;
            lock (_sync)
            {
                _leaseCount--;
                _lastUsedUtc = DateTime.UtcNow;
                dispose = _retired && _leaseCount == 0;
            }

            if (dispose)
            {
                DisposeResource();
            }
        }

        private void DisposeResource()
        {
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                Resource.Dispose();
            }
        }
    }
}
