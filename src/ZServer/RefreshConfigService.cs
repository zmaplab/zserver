using System;
using System.Threading;
using System.Threading.Tasks;
using System.Security.Cryptography;
using System.Text;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ZServer.Store;
using ZMap.Source;

namespace ZServer;

/// <summary>在启动前发布首版配置，并在后台串行刷新完整配置图。</summary>
public class RefreshConfigService : BackgroundService
{
    private readonly IServiceProvider _serviceProvider;
    private readonly string _sldDirectory;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private string _lastPublishedHash;
    private long? _lastRuntimeVersion;

    /// <summary>创建使用工作目录下默认 SLD 目录的配置刷新服务。</summary>
    /// <param name="serviceProvider">提供配置、快照及日志服务的容器。</param>
    /// <exception cref="ArgumentNullException">服务容器为 null。</exception>
    public RefreshConfigService(IServiceProvider serviceProvider) : this(serviceProvider, "sld")
    {
    }

    /// <summary>创建使用指定 SLD 目录的配置刷新服务，供隔离环境使用。</summary>
    /// <param name="serviceProvider">提供配置、快照及日志服务的容器。</param>
    /// <param name="sldDirectory">非空 SLD 目录路径。</param>
    /// <exception cref="ArgumentNullException">服务容器或目录为 null。</exception>
    /// <exception cref="ArgumentException">目录为空白。</exception>
    internal RefreshConfigService(IServiceProvider serviceProvider, string sldDirectory)
    {
        _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
        ArgumentException.ThrowIfNullOrWhiteSpace(sldDirectory);
        _sldDirectory = sldDirectory;
    }

    /// <summary>验证并发布首版配置，失败时阻止主机启动。</summary>
    /// <param name="cancellationToken">启动取消信号。</param>
    /// <returns>启动任务。</returns>
    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        var provider = _serviceProvider.GetRequiredService<IJsonStoreProvider>();
        provider.Check();
        await RefreshAsync(provider, _serviceProvider.GetRequiredService<ILogger<RefreshConfigService>>(), cancellationToken);
        await base.StartAsync(cancellationToken);
    }

    /// <summary>周期性构建候选配置，失败时保留当前版本。</summary>
    /// <param name="stoppingToken">停止信号。</param>
    /// <returns>后台刷新任务。</returns>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var logger = _serviceProvider.GetRequiredService<ILogger<RefreshConfigService>>();
        var provider = _serviceProvider.GetRequiredService<IJsonStoreProvider>();
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
                await RefreshAsync(provider, logger, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "加载候选配置失败，继续使用当前版本");
            }
        }
    }

    /// <summary>读取配置并发布完整候选图。</summary>
    /// <param name="jsonStoreProvider">配置来源。</param>
    /// <param name="logger">刷新日志。</param>
    /// <param name="cancellationToken">取消信号。</param>
    /// <returns>刷新任务。</returns>
    /// <exception cref="InvalidOperationException">配置来源没有返回配置。</exception>
    public async Task RefreshAsync(IJsonStoreProvider jsonStoreProvider, ILogger logger,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jsonStoreProvider);
        ArgumentNullException.ThrowIfNull(logger);
        await _refreshGate.WaitAsync(cancellationToken);
        try
        {
            var configurations = await jsonStoreProvider.GetConfigurationAsync()
                ?? throw new InvalidOperationException("Configuration provider returned no configuration.");
            cancellationToken.ThrowIfCancellationRequested();
            var json = new JArray(configurations).ToString(Formatting.None);
            var sldFiles = SldFileCapture.Capture(_sldDirectory);
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            digest.AppendData(Encoding.UTF8.GetBytes(json));
            if (sldFiles != null)
                foreach (var file in sldFiles)
                {
                    var name = Encoding.UTF8.GetBytes(file.Key);
                    digest.AppendData(BitConverter.GetBytes(name.Length));
                    digest.AppendData(name);
                    digest.AppendData(BitConverter.GetBytes(file.Value.Length));
                    digest.AppendData(file.Value);
                }
            await AppendSourceFilesAsync(digest, configurations, cancellationToken);
            var hash = Convert.ToHexString(digest.GetHashAndReset());
            var runtimeSnapshots = _serviceProvider.GetRequiredService<Runtime.RuntimeSnapshots>();
            if (hash == _lastPublishedHash && _lastRuntimeVersion.HasValue &&
                runtimeSnapshots.CurrentVersion == _lastRuntimeVersion)
                return;
            using var runtimeCandidate = await runtimeSnapshots.PrepareAsync(configurations, cancellationToken, sldFiles);
            var version = runtimeCandidate.Version;
            if (!runtimeCandidate.Commit(cancellationToken))
                throw new InvalidOperationException("Configuration candidate was superseded before publication.");
            _lastRuntimeVersion = version;
            _lastPublishedHash = hash;
            logger.LogDebug("配置快照发布完成");
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    /// <summary>将数据源主文件及关联文件的内容加入刷新指纹。</summary>
    /// <param name="digest">待更新的哈希实例。</param>
    /// <param name="configurations">用于定位数据源和允许目录的配置文档。</param>
    /// <param name="cancellationToken">文件读取的取消信号。</param>
    /// <returns>所有受支持文件的指纹更新任务。</returns>
    /// <exception cref="IOException">读取期间文件发生变化或无法读取。</exception>
    /// <exception cref="OperationCanceledException">读取被取消。</exception>
    internal static async Task AppendSourceFilesAsync(IncrementalHash digest, List<JObject> configurations,
        CancellationToken cancellationToken)
    {
        var security = configurations.Select(configuration => configuration["sourceSecurity"])
            .OfType<JObject>().LastOrDefault();
        var roots = security?["allowedFileRoots"]?.ToObject<string[]>() ?? [Directory.GetCurrentDirectory()];
        var policy = new SourceFilePolicy(roots);
        foreach (var configuration in configurations)
        {
            if (configuration["sources"] is not JObject sources) continue;
            foreach (var property in sources.Properties())
            {
                if (property.Value is not JObject definition)
                    continue;
                var providerName = definition.GetValue("provider", StringComparison.OrdinalIgnoreCase)?.Value<string>()
                    ?? definition.GetValue("type", StringComparison.OrdinalIgnoreCase)?.Value<string>();
                if (string.IsNullOrWhiteSpace(providerName)) continue;
                var providerId = SourceCatalogStore.MapProviderText(providerName);
                var legacyType = providerId == null ? Type.GetType(providerName) : null;
                if (providerId is not ("shapefile" or "gdal" or "cog") &&
                    (legacyType == null || !typeof(IFilePolicySource).IsAssignableFrom(legacyType))) continue;
                var file = definition.GetValue("file", StringComparison.OrdinalIgnoreCase)?.Value<string>()
                    ?? definition.GetValue("uri", StringComparison.OrdinalIgnoreCase)?.Value<string>();
                if (string.IsNullOrWhiteSpace(file)) continue;
                var paths = new List<string> { file };
                if (providerId == "shapefile" || legacyType?.Name == "ShapeFileSource")
                    paths.AddRange(new[] { ".dbf", ".shx", ".prj" }.Select(extension => Path.ChangeExtension(file, extension)));
                else if (providerId == "gdal" || legacyType?.Name == "GDALSource")
                {
                    paths.Add(Path.ChangeExtension(file, ".prj"));
                    paths.AddRange(new[] { ".aux.xml", ".ovr", ".msk" }.Select(suffix => file + suffix));
                }
                foreach (var candidate in paths)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var path = policy.Validate(candidate);
                    var encoded = Encoding.UTF8.GetBytes(path);
                    digest.AppendData(BitConverter.GetBytes(encoded.Length));
                    digest.AppendData(encoded);
                    if (!File.Exists(path))
                    {
                        digest.AppendData([0]);
                        continue;
                    }
                    digest.AppendData([1]);
                    var before = new FileInfo(path);
                    var stamp = (before.Length, before.LastWriteTimeUtc);
                    await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                        81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
                    digest.AppendData(await SHA256.HashDataAsync(stream, cancellationToken));
                    var after = new FileInfo(path);
                    if (!after.Exists || (after.Length, after.LastWriteTimeUtc) != stamp)
                        throw new IOException($"sources.{property.Name}.file: source changed while reading.");
                }
            }
        }
    }
}
