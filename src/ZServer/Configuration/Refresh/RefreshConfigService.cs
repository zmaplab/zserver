using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Newtonsoft.Json.Linq;
using ZMap.Engine.Runtime;
using ZServer.Configuration.Refresh;
using ZServer.Store;

namespace ZServer;

/// <summary>后台定时驱动配置刷新，不阻塞宿主启动；具体刷新流程由协调器编排。</summary>
public class RefreshConfigService : BackgroundService
{
    private const string FailureMessage = "加载候选配置失败，保留当前版本；失败信息：{Failure}";
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(10);
    private readonly ConfigurationRefreshCoordinator _coordinator;
    private readonly IJsonStoreProvider _jsonStoreProvider;
    private readonly ILogger<RefreshConfigService> _logger;

    /// <summary>最近一次配置加载是否失败；失败不会替换已发布快照。</summary>
    public bool LastRefreshFailed => _coordinator.LastRefreshFailed;

    /// <summary>最近一次成功应用到本地快照的集群配置版本；单机或尚未应用时为 null。</summary>
    public long? ClusterConfigurationVersion => _coordinator.ClusterConfigurationVersion;

    /// <summary>已提交到集群但尚未成功应用到本地快照的配置版本；不存在时为 null。</summary>
    public long? UnappliedClusterConfigurationVersion => _coordinator.UnappliedClusterConfigurationVersion;

    /// <summary>创建使用工作目录下默认 SLD 目录的配置刷新服务。</summary>
    /// <param name="serviceProvider">提供配置、快照及日志服务的容器。</param>
    /// <exception cref="ArgumentNullException">服务容器为 null。</exception>
    public RefreshConfigService(IServiceProvider serviceProvider) : this(serviceProvider, "sld")
    {
    }

    /// <summary>创建使用指定 SLD 目录的配置刷新服务，供隔离环境使用。</summary>
    /// <param name="serviceProvider">提供配置、快照及日志服务的容器。</param>
    /// <param name="sldDirectory">非空 SLD 目录路径。</param>
    /// <param name="fullVerificationInterval">可选的本地文件完整校验周期；为空时读取宿主配置。</param>
    /// <param name="timeProvider">可选时间源；用于测试定期完整校验窗口。</param>
    /// <exception cref="ArgumentNullException">服务容器或目录为 null。</exception>
    /// <exception cref="ArgumentException">目录为空白。</exception>
    internal RefreshConfigService(IServiceProvider serviceProvider, string sldDirectory,
        TimeSpan? fullVerificationInterval = null, TimeProvider timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(serviceProvider);
        ArgumentException.ThrowIfNullOrWhiteSpace(sldDirectory);
        _jsonStoreProvider = serviceProvider.GetService<IJsonStoreProvider>();
        _logger = serviceProvider.GetService<ILogger<RefreshConfigService>>() ??
                  NullLogger<RefreshConfigService>.Instance;
        var runtimeSnapshots = serviceProvider.GetService<IRuntimeSnapshotManager>();
        var snapshotFactory = serviceProvider.GetService<IRuntimeSnapshotFactory>();
        var clusterCoordinator = serviceProvider.GetService<IConfigurationCoordinator>();
        var sourceProviderFactory = serviceProvider.GetService<ISourceProviderFactory>();
        var sourceFileManifest = new SourceFileManifest(
            fullVerificationInterval ?? GetConfiguredFullVerificationInterval(serviceProvider), timeProvider);
        _coordinator = new ConfigurationRefreshCoordinator(
            new ConfigurationInputLoader(sldDirectory, sourceProviderFactory),
            new ConfigurationFingerprintService(sourceFileManifest),
            new ConfigurationCandidateBuilder(snapshotFactory),
            runtimeSnapshots,
            clusterCoordinator);
    }

    private static TimeSpan GetConfiguredFullVerificationInterval(IServiceProvider serviceProvider)
    {
        var minutes = serviceProvider.GetService<IOptions<ServerOptions>>()?.Value
            ?.SourceFileFullVerificationIntervalMinutes ?? 0;
        return minutes > 0
            ? TimeSpan.FromMinutes(minutes)
            : SourceFileManifest.DefaultFullVerificationInterval;
    }

    /// <summary>启动后台配置加载，不等待配置来源或数据源发现。</summary>
    /// <param name="cancellationToken">启动取消信号。</param>
    /// <returns>启动任务。</returns>
    public override Task StartAsync(CancellationToken cancellationToken) => base.StartAsync(cancellationToken);

    /// <summary>周期性构建候选配置，失败时保留当前版本。</summary>
    /// <param name="stoppingToken">停止信号。</param>
    /// <returns>后台刷新任务。</returns>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var provider = _jsonStoreProvider ??
                               throw new InvalidOperationException("Configuration provider is not configured.");
                await _coordinator.RefreshAsync(provider, _logger, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                _coordinator.MarkRefreshFailed();
                var failure = exception switch
                {
                    ZMap.Model.ModelValidationException validation =>
                        $"{validation.Path} ({validation.Code}): {validation.Message}",
                    NotSupportedException unsupported when !string.IsNullOrWhiteSpace(unsupported.Message) =>
                        unsupported.Message,
                    InvalidOperationException operation when !string.IsNullOrWhiteSpace(operation.Message) =>
                        operation.Message,
                    _ => exception.GetType().Name
                };
                _logger.LogError(FailureMessage, failure);
            }

            try
            {
                await Task.Delay(RefreshInterval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    /// <summary>读取配置并发布完整候选图；集群模式下按管理权发布到配置协调器或获取集群版本。</summary>
    /// <param name="jsonStoreProvider">配置来源。</param>
    /// <param name="logger">刷新日志。</param>
    /// <param name="cancellationToken">取消信号。</param>
    /// <returns>刷新任务。</returns>
    /// <exception cref="InvalidOperationException">配置来源没有返回配置。</exception>
    public Task RefreshAsync(IJsonStoreProvider jsonStoreProvider, ILogger logger,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jsonStoreProvider);
        ArgumentNullException.ThrowIfNull(logger);
        return _coordinator.RefreshAsync(jsonStoreProvider, logger, cancellationToken);
    }

    /// <summary>将数据源主文件及 Provider 声明的关联文件指纹加入刷新摘要。</summary>
    /// <param name="digest">待更新的哈希实例。</param>
    /// <param name="configurations">用于定位数据源和允许目录的配置文档。</param>
    /// <param name="providers">已注册 Provider；由其描述文件依赖关系。</param>
    /// <param name="cancellationToken">文件读取的取消信号。</param>
    /// <param name="manifest">本地文件元数据清单；为空时执行一次完整内容校验。</param>
    /// <returns>所有受支持文件的指纹更新任务。</returns>
    internal static Task AppendSourceFilesAsync(
        System.Security.Cryptography.IncrementalHash digest,
        List<JObject> configurations,
        IReadOnlyList<ZMap.Source.ISourceProvider> providers,
        CancellationToken cancellationToken,
        SourceFileManifest manifest = null)
    {
        return ConfigurationFingerprintService.AppendSourceFilesAsync(digest, configurations,
            providers, cancellationToken, manifest);
    }
}
