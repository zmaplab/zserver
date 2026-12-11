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
using ZMap.Model;

namespace ZServer;

/// <summary>在启动前发布首版配置，并在后台串行刷新完整配置图。</summary>
public class RefreshConfigService(IServiceProvider serviceProvider) : BackgroundService
{
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private string _lastPublishedHash;

    /// <summary>验证并发布首版配置，失败时阻止主机启动。</summary>
    /// <param name="cancellationToken">启动取消信号。</param>
    /// <returns>启动任务。</returns>
    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        var provider = serviceProvider.GetRequiredService<IJsonStoreProvider>();
        provider.Check();
        await RefreshAsync(provider, serviceProvider.GetRequiredService<ILogger<RefreshConfigService>>(), cancellationToken);
        await base.StartAsync(cancellationToken);
    }

    /// <summary>周期性构建候选配置，失败时保留当前版本。</summary>
    /// <param name="stoppingToken">停止信号。</param>
    /// <returns>后台刷新任务。</returns>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var logger = serviceProvider.GetRequiredService<ILogger<RefreshConfigService>>();
        var provider = serviceProvider.GetRequiredService<IJsonStoreProvider>();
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
            var snapshots = serviceProvider.GetRequiredService<ConfigurationSnapshots>();
            var sldFiles = snapshots.CaptureSldFiles();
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
            if (hash == _lastPublishedHash)
                return;
            var runtimeSnapshots = serviceProvider.GetService<Runtime.RuntimeSnapshots>();
            if (runtimeSnapshots != null)
            {
                try
                {
                    await runtimeSnapshots.PublishAsync(configurations, cancellationToken);
                }
                catch (Exception exception) when (exception is ModelValidationException or InvalidOperationException)
                {
                    logger.LogWarning(exception,
                        "V2 runtime snapshot rejected; retaining the legacy configuration path during migration");
                    await snapshots.PublishAsync(configurations, sldFiles, cancellationToken);
                }
            }
            else
            {
                await snapshots.PublishAsync(configurations, sldFiles, cancellationToken);
            }
            _lastPublishedHash = hash;
            logger.LogDebug("配置快照发布完成");
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    // 文件内容进入刷新指纹，避免相同路径替换后被误判为未变。
    private static async Task AppendSourceFilesAsync(IncrementalHash digest, List<JObject> configurations,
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
                if (property.Value is not JObject definition ||
                    definition.GetValue("provider", StringComparison.OrdinalIgnoreCase)?.Type != JTokenType.String)
                    continue;
                var type = Type.GetType(definition.GetValue("provider", StringComparison.OrdinalIgnoreCase)!.Value<string>());
                if (type == null || !typeof(IFilePolicySource).IsAssignableFrom(type)) continue;
                var file = definition.GetValue("file", StringComparison.OrdinalIgnoreCase)?.Value<string>();
                if (string.IsNullOrWhiteSpace(file)) continue;
                var paths = new List<string> { file };
                if (type.Name == "ShapeFileSource")
                    paths.AddRange(new[] { ".dbf", ".shx", ".prj" }.Select(extension => Path.ChangeExtension(file, extension)));
                else if (type.Name == "GDALSource")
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
