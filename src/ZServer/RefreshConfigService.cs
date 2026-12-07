using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ZMap.Store;
using ZServer.Store;

namespace ZServer;

public class RefreshConfigService(
    IServiceProvider serviceProvider)
    : BackgroundService
{
    private static readonly SemaphoreSlim RefreshLock = new(1, 1);
    /// <summary>在主机启动前加载并验证首次配置。</summary>
    /// <param name="cancellationToken">取消启动。</param>
    /// <returns>配置验证和后台服务启动任务。</returns>
    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        var logger = serviceProvider.GetRequiredService<ILogger<RefreshConfigService>>();
        var provider = serviceProvider.GetRequiredService<IJsonStoreProvider>();
        provider.Check();
        cancellationToken.ThrowIfCancellationRequested();
        await RefreshAsync(provider, logger);
        await base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var logger = serviceProvider.GetRequiredService<ILogger<RefreshConfigService>>();
        var configurationProvider = serviceProvider.GetRequiredService<IJsonStoreProvider>();
        configurationProvider.Check();

        var logged = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RefreshAsync(configurationProvider, logger);
                if (!logged)
                {
                    logger.LogInformation("刷新配置完成");
                    logged = true;
                }
                else
                {
                    logger.LogDebug("刷新配置完成");
                }
            }
            catch (Exception e)
            {
                logger.LogError(e, "加载配置失败");
            }

            await Task.Delay(10000, stoppingToken);
        }
    }

    public async Task RefreshAsync(IJsonStoreProvider jsonStoreProvider, ILogger logger)
    {
        await RefreshLock.WaitAsync();
        try
        {
            await RefreshCoreAsync(jsonStoreProvider, logger);
        }
        finally
        {
            RefreshLock.Release();
        }
    }

    private async Task RefreshCoreAsync(IJsonStoreProvider jsonStoreProvider, ILogger logger)
    {
        var configurations = await jsonStoreProvider.GetConfigurationAsync();
        if (configurations != null)
        {
            using var scope = serviceProvider.CreateScope();
            var gridSetStore = scope.ServiceProvider.GetRequiredService<IGridSetStore>();
            await gridSetStore.RefreshAsync(configurations);
            var sourceStore = scope.ServiceProvider.GetRequiredService<ISourceStore>();
            await sourceStore.RefreshAsync(configurations);
            try
            {
                var styleGroupStore = scope.ServiceProvider.GetRequiredService<IStyleGroupStore>();
                await styleGroupStore.RefreshAsync(configurations);
            }
            catch (Exception e)
            {
                logger.LogError("加载样式失败: {Exception}", e);
                throw;
            }

            try
            {
                var sldStore = scope.ServiceProvider.GetRequiredService<ISldStore>();
                await sldStore.RefreshAsync(configurations);
            }
            catch (Exception e)
            {
                logger.LogError("加载 SLD 样式失败: {Exception}", e);
                throw;
            }

            var resourceGroupStore = scope.ServiceProvider.GetRequiredService<IResourceGroupStore>();
            await resourceGroupStore.RefreshAsync(configurations);
            var layerStore = scope.ServiceProvider.GetRequiredService<ILayerStore>();
            await layerStore.RefreshAsync(configurations);
            var layerGroupStore = scope.ServiceProvider.GetRequiredService<ILayerGroupStore>();
            await layerGroupStore.RefreshAsync(configurations);
        }
    }
}
