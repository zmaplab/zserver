using System;
using System.IO;
using Dapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using ZMap.Configuration;
using ZMap.Engine.Runtime;
using ZMap.Infrastructure;
using ZMap.Rendering;
using ZMap.Renderer.SkiaSharp;
using ZMap.Source;
using ZMap.Source.ShapeFile;
using ZServer.Caching;
using ZServer.Secrets;
using ZServer.Store;

namespace ZServer.Hosting;

/// <summary>
/// API 与独立 Silo 共用的运行时组合扩展。
/// </summary>
public static class ZServerHostingExtensions
{
    /// <summary>
    /// 初始化 API 与 SiloHost 共享的进程级运行时。
    /// </summary>
    /// <remarks>统一空间参考、编码、字体、动态编译器和 Dapper 命名约定，避免两个宿主产生不同默认行为。</remarks>
    public static void InitializeRuntime()
    {
        SpatialRuntimeInitializer.Initialize();
        RenderingRuntimeInitializer.Initialize();
        DefaultTypeMap.MatchNamesWithUnderscores = true;
        if (!Directory.Exists("cache"))
        {
            Directory.CreateDirectory("cache");
        }
    }

    /// <summary>
    /// 把宿主日志工厂接入 ZMap 内部日志抽象。
    /// </summary>
    /// <param name="loggerFactory">宿主日志工厂；不得为 null。</param>
    /// <exception cref="ArgumentNullException"><paramref name="loggerFactory"/> 为 null。</exception>
    public static void InitializeLogging(ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(loggerFactory);
        Log.SetLoggerFactory(loggerFactory);
    }

    /// <summary>
    /// 注册 ZServer 运行时服务、统一数据源 Provider 组合和运行时快照构建器。
    /// </summary>
    /// <param name="services">宿主服务集合；不得为 null。</param>
    /// <param name="configuration">宿主配置；不得为 null。</param>
    /// <returns>原服务集合，便于链式注册。</returns>
    public static IServiceCollection AddZServerRuntime(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddZServer(configuration);
        services.AddZServerSources();
        services.TryAddScoped<IImageRenderBackend, SkiaImageRenderBackend>();
        services.TryAddSingleton<IVectorFilePreloader, ShapeFilePreloader>();
        services.AddHostedService<PreloadService>();
        services.TryAddSingleton<ISecretResolver, EnvironmentSecretResolver>();
        services.TryAddSingleton<ISourceRemoteClient, SourceRemoteClient>();
        services.TryAddSingleton<ITileCache, FileTileCache>();
        services.TryAddSingleton<IRuntimeSnapshotFactory, RuntimeSnapshotFactory>();
        services.TryAddSingleton<RuntimeSnapshots>();
        services.TryAddSingleton<IRuntimeSnapshotManager>(provider =>
            provider.GetRequiredService<RuntimeSnapshots>());
        return services;
    }

    /// <summary>
    /// 注册数据源 Provider 工厂；测试可按需替换该工厂注入假实现。
    /// </summary>
    /// <param name="services">宿主服务集合；不得为 null。</param>
    /// <returns>原服务集合，便于链式注册。</returns>
    public static IServiceCollection AddZServerSources(this IServiceCollection services)
    {
        services.TryAddSingleton<ISourceProviderFactory, SourceProviderFactory>();
        return services;
    }
}
