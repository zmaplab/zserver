using System;
using System.Collections.Generic;
using System.Linq;

namespace ZServer;

/// <summary>
/// 本地数据文件元数据与内容哈希清单。
/// </summary>
/// <remarks>
/// 每轮刷新优先比较文件长度和最后写入时间；元数据未变化时复用已缓存的内容哈希，避免重复读取全部文件。
/// 超过完整校验周期后，下一轮扫描会读取全部文件内容，以发现相同大小、相同时间戳但内容变化的文件。
/// </remarks>
internal sealed class SourceFileManifest
{
    /// <summary>默认完整内容校验周期。</summary>
    internal static readonly TimeSpan DefaultFullVerificationInterval = TimeSpan.FromHours(1);

    private readonly Dictionary<string, SourceFileEntry> _entries = new(StringComparer.Ordinal);
    private readonly TimeSpan _fullVerificationInterval;
    private readonly TimeProvider _timeProvider;
    private DateTimeOffset _lastFullVerificationUtc;

    internal SourceFileManifest(TimeSpan? fullVerificationInterval = null, TimeProvider timeProvider = null)
    {
        var interval = fullVerificationInterval ?? DefaultFullVerificationInterval;
        if (interval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(fullVerificationInterval),
                "Full verification interval must be positive.");
        }

        _fullVerificationInterval = interval;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>开始一轮文件元数据扫描。</summary>
    internal SourceFileScan BeginScan()
    {
        var now = _timeProvider.GetUtcNow();
        var forceFullVerification = _entries.Count == 0 ||
                                    now - _lastFullVerificationUtc >= _fullVerificationInterval;
        return new SourceFileScan(this, forceFullVerification);
    }

    private sealed record SourceFileEntry(long Length, DateTime LastWriteTimeUtc, byte[] Hash);

    /// <summary>单轮扫描状态；完整结束后提交清理并更新完整校验时间。</summary>
    internal sealed class SourceFileScan
    {
        private readonly SourceFileManifest _manifest;
        private readonly HashSet<string> _seen = new(StringComparer.Ordinal);

        internal SourceFileScan(SourceFileManifest manifest, bool forceFullVerification)
        {
            _manifest = manifest;
            ForceFullVerification = forceFullVerification;
        }

        /// <summary>本轮是否强制读取全部文件内容。</summary>
        internal bool ForceFullVerification { get; }

        /// <summary>尝试复用元数据匹配的历史内容哈希。</summary>
        internal bool TryGetReusableHash(string path, long length, DateTime lastWriteTimeUtc, out byte[] hash)
        {
            if (!ForceFullVerification &&
                _manifest._entries.TryGetValue(path, out var entry) &&
                entry.Length == length &&
                entry.LastWriteTimeUtc == lastWriteTimeUtc)
            {
                _seen.Add(path);
                hash = entry.Hash;
                return true;
            }

            hash = null;
            return false;
        }

        /// <summary>记录本轮读取到的最新文件元数据和内容哈希。</summary>
        internal void Store(string path, long length, DateTime lastWriteTimeUtc, byte[] hash)
        {
            _manifest._entries[path] = new SourceFileEntry(length, lastWriteTimeUtc, hash);
            _seen.Add(path);
        }

        /// <summary>移除已不存在或本轮无法读取的文件记录。</summary>
        internal void Remove(string path)
        {
            _manifest._entries.Remove(path);
            _seen.Remove(path);
        }

        /// <summary>完成本轮扫描，清理不再出现的文件并按需更新完整校验时间。</summary>
        internal void Complete()
        {
            foreach (var path in _manifest._entries.Keys.Where(path => !_seen.Contains(path)).ToList())
            {
                _manifest._entries.Remove(path);
            }

            if (ForceFullVerification)
            {
                _manifest._lastFullVerificationUtc = _manifest._timeProvider.GetUtcNow();
            }
        }
    }
}
