using System;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Caching.Memory;

namespace ZMap.Source.Postgre;

/// <summary>
/// 跨快照缓存 PostgreSQL 数据集发现结果，避免配置刷新时对未变化的声明数据源重复连库。
/// 缓存键包含连接串摘要、数据集表名与几何列，不保存明文连接串。
/// </summary>
internal static class PostgreDiscoveryCache
{
    private const int MaximumEntries = 1024;
    private static readonly TimeSpan EntryLifetime = TimeSpan.FromMinutes(30);
    private static readonly MemoryCache Cache = new(new MemoryCacheOptions { SizeLimit = MaximumEntries });

    internal readonly record struct Key(string ConnectionFingerprint, string Table, string Geometry);

    internal static Key CreateKey(PostgreSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new Key(Fingerprint(source.ConnectionString), source.Table, source.MetadataGeometryColumn);
    }

    internal static bool TryGet(Key key, out PostgreSourceMetadata metadata)
    {
        return Cache.TryGetValue(key, out metadata);
    }

    internal static void Set(Key key, PostgreSourceMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        using var entry = Cache.CreateEntry(key);
        entry.Value = metadata;
        entry.Size = 1;
        entry.AbsoluteExpirationRelativeToNow = EntryLifetime;
    }

    internal static void Clear()
    {
        Cache.Clear();
    }

    private static string Fingerprint(string connectionString)
    {
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(connectionString ?? string.Empty)));
    }
}
