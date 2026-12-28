using System;
using ZMap.Engine.Runtime;

namespace ZServer.Caching;

/// <summary>瓦片缓存与快照生命周期的组合辅助。</summary>
public static class TileCacheExtensions
{
    /// <summary>取得或为快照登记缓存版本；版本随快照最后一个租约释放。</summary>
    /// <param name="cache">瓦片缓存实现；不得为 null。</param>
    /// <param name="snapshot">当前运行时快照；不得为 null。</param>
    /// <returns>快照关联的缓存版本。</returns>
    public static TileCacheVersion GetOrCreateVersion(this ITileCache cache, RuntimeSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(snapshot);
        return snapshot.GetOrAddResource(cache.CreateVersion);
    }
}
