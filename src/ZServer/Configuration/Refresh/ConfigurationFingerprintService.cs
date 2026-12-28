using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ZMap.Configuration;
using ZMap.Source;

namespace ZServer.Configuration.Refresh;

/// <summary>一次配置读取得到的配置摘要与完整指纹。</summary>
/// <param name="ConfigurationHash">仅包含配置 JSON 和 SLD 的摘要。</param>
/// <param name="Fingerprint">包含配置、SLD 和本地数据文件指纹的完整摘要。</param>
internal sealed record ConfigurationFingerprints(string ConfigurationHash, string Fingerprint);

/// <summary>基于 ZMap.Configuration 规范化结果计算配置与本地文件依赖的内容指纹。</summary>
internal sealed class ConfigurationFingerprintService
{
    private readonly SourceFileManifest _sourceFileManifest;

    /// <summary>创建配置指纹服务。</summary>
    /// <param name="sourceFileManifest">本地文件哈希清单；为空时创建默认清单。</param>
    internal ConfigurationFingerprintService(SourceFileManifest sourceFileManifest = null)
    {
        _sourceFileManifest = sourceFileManifest ?? new SourceFileManifest();
    }

    /// <summary>计算同一批次配置输入的摘要和完整指纹。</summary>
    /// <param name="input">已读取并规范化的配置输入；不得为 null。</param>
    /// <param name="cancellationToken">文件读取取消信号。</param>
    /// <returns>配置摘要和完整指纹。</returns>
    internal async Task<ConfigurationFingerprints> ComputeAsync(ConfigurationInput input,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        digest.AppendData(Encoding.UTF8.GetBytes(input.Json));
        if (input.SldFiles != null)
        {
            foreach (var file in input.SldFiles.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                var name = Encoding.UTF8.GetBytes(file.Key);
                digest.AppendData(BitConverter.GetBytes(name.Length));
                digest.AppendData(name);
                digest.AppendData(BitConverter.GetBytes(file.Value.Length));
                digest.AppendData(file.Value);
            }
        }

        var configurationHash = Convert.ToHexString(digest.GetCurrentHash());
        await AppendSourceFilesAsync(digest, input.Configuration, _sourceFileManifest, cancellationToken);
        var fingerprint = Convert.ToHexString(digest.GetHashAndReset());
        return new ConfigurationFingerprints(configurationHash, fingerprint);
    }

    /// <summary>将规范化数据源的文件及关联依赖指纹加入刷新摘要。</summary>
    /// <param name="digest">待更新的哈希实例。</param>
    /// <param name="configurations">原始配置文档；将在 ZMap.Configuration 中规范化后计算依赖。</param>
    /// <param name="providers">已注册 Provider；由其解析数据源语义与文件依赖。</param>
    /// <param name="cancellationToken">文件读取的取消信号。</param>
    /// <param name="manifest">本地文件元数据清单；为空时执行一次完整内容校验。</param>
    /// <returns>所有受支持文件的指纹更新任务。</returns>
    internal static async Task AppendSourceFilesAsync(IncrementalHash digest, List<Newtonsoft.Json.Linq.JObject> configurations,
        IReadOnlyList<ISourceProvider> providers, CancellationToken cancellationToken,
        SourceFileManifest manifest = null)
    {
        ArgumentNullException.ThrowIfNull(digest);
        var normalized = ConfigurationNormalizer.Normalize(configurations ?? [], providers);
        await AppendSourceFilesAsync(digest, normalized, manifest ?? new SourceFileManifest(), cancellationToken);
    }

    private static async Task AppendSourceFilesAsync(IncrementalHash digest, NormalizedConfiguration configuration,
        SourceFileManifest manifest, CancellationToken cancellationToken)
    {
        var scan = manifest.BeginScan();
        foreach (var source in configuration.Sources.Values.OrderBy(source => source.Id, StringComparer.Ordinal))
        {
            if (source.StorageKind != SourceStorageKind.File || source.FileDependencies.IsDefaultOrEmpty)
            {
                continue;
            }

            foreach (var candidate in source.FileDependencies)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string path = null;
                try
                {
                    path = configuration.FilePolicy.Validate(candidate);
                    var encoded = Encoding.UTF8.GetBytes(path);
                    digest.AppendData(BitConverter.GetBytes(encoded.Length));
                    digest.AppendData(encoded);
                    var before = new FileInfo(path);
                    if (!before.Exists)
                    {
                        scan.Remove(path);
                        digest.AppendData([0]);
                        continue;
                    }

                    digest.AppendData([1]);
                    var length = before.Length;
                    var lastWriteTimeUtc = before.LastWriteTimeUtc;
                    if (scan.TryGetReusableHash(path, length, lastWriteTimeUtc, out var cachedHash))
                    {
                        digest.AppendData(cachedHash);
                        continue;
                    }

                    var stamp = (length, lastWriteTimeUtc);
                    await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                        81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
                    var hash = await SHA256.HashDataAsync(stream, cancellationToken);
                    var after = new FileInfo(path);
                    if (!after.Exists || (after.Length, after.LastWriteTimeUtc) != stamp)
                        throw new InvalidOperationException("Source file changed while reading.");
                    digest.AppendData(hash);
                    scan.Store(path, length, lastWriteTimeUtc, hash);
                }
                catch (Exception exception) when (exception is ArgumentException or IOException or
                                                  UnauthorizedAccessException)
                {
                    if (path != null) scan.Remove(path);
                    // 保留稳定的失败指纹，后续候选发现仍执行文件策略和存在性校验并报告源级错误。
                    digest.AppendData([2]);
                    digest.AppendData(Encoding.UTF8.GetBytes(source.Id));
                }
            }
        }

        scan.Complete();
    }
}
