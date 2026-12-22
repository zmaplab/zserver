using System;
using System.Net.Http;
using System.Runtime.CompilerServices;
using Dapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using ZMap.Rendering;
using ZMap.Renderer.SkiaSharp;
using ZServer.Rendering;
using ZServer.Runtime;
using ZServer.Store;

[assembly: InternalsVisibleTo("ZServer.Tests")]

namespace ZServer;

public static class ServiceCollectionExtensions
{
    public static ZServerBuilder AddZServer(this IServiceCollection serviceCollection,
        IConfiguration configuration)
    {
        DefaultTypeMap.MatchNamesWithUnderscores = true;

        serviceCollection.Configure<ServerOptions>(configuration);
        var configSection = configuration.GetSection("config");
        var configOptions = configSection.Get<StoreConfigOptions>();
        if (configOptions == null)
        {
            serviceCollection.AddSingleton<IJsonStoreProvider>(provider =>
                new FileJsonStoreProvider("conf/zserver.json",
                    provider.GetRequiredService<ILogger<FileJsonStoreProvider>>()));
        }
        else
        {
            serviceCollection.Configure<StoreConfigOptions>(configSection);
            var configProvider = "socodb".Equals(configOptions.Provider, StringComparison.OrdinalIgnoreCase)
                ? "socodb"
                : "file";

            switch (configProvider)
            {
                case "socodb":
                    if (string.IsNullOrEmpty(configOptions.Address))
                    {
                        throw new ArgumentNullException(nameof(configOptions.Address));
                    }

                    serviceCollection.AddSingleton<IJsonStoreProvider>(provider =>
                        new SocoStoreProvider(configOptions.Address, configOptions,
                            provider.GetRequiredService<IHttpClientFactory>(),
                            provider.GetRequiredService<ILogger<SocoStoreProvider>>()));
                    break;
                default:
                    var configAddr = string.IsNullOrEmpty(configOptions.Address)
                        ? "conf/zserver.json"
                        : configOptions.Address;
                    serviceCollection.AddSingleton<IJsonStoreProvider>(provider =>
                        new FileJsonStoreProvider(configAddr,
                            provider.GetRequiredService<ILogger<FileJsonStoreProvider>>()));
                    break;
            }
        }

        // 生产配置刷新使用 RuntimeSnapshots；旧快照仅由兼容调用方显式注册。
        serviceCollection.TryAddSingleton<RefreshConfigService>();
        serviceCollection.AddHostedService(provider => provider.GetRequiredService<RefreshConfigService>());
        serviceCollection.AddHostedService<PreloadService>();
        serviceCollection.TryAddScoped<IImageRenderBackend, SkiaImageRenderBackend>();
        serviceCollection.TryAddScoped<RenderService>();
        serviceCollection.TryAddScoped<RuntimeWmsRenderService>();
        serviceCollection.TryAddScoped<RuntimeWmsFeatureInfoService>();
        serviceCollection.TryAddScoped<RuntimeWmtsRenderService>();
        serviceCollection.AddMemoryCache();
        serviceCollection.AddHttpClient("ZServer.RemoteWmts")
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        return new ZServerBuilder(serviceCollection);
    }
}
