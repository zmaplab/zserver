using System;
using System.Linq;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetTopologySuite;
using Xunit;
using ZMap.Engine.Runtime;
using ZMap.Infrastructure;
using ZMap.Style;
using ZMap.Renderer.SkiaSharp;
using ZMap.Rendering;
using ZServer.Hosting;

namespace ZServer.Host.Tests;

/// <summary>验证宿主统一的数据源组合和候选级 Provider 生命周期。</summary>
public class HostingCompositionTests
{
    /// <summary>默认组合包含当前首版支持的全部数据源，并为每个候选创建新实例。</summary>
    [Fact]
    public void SourceProviderFactoryCreatesFreshSupportedProviders()
    {
        var factory = new SourceProviderFactory();

        var first = factory.Create();
        var second = factory.Create();

        Assert.Equal(["postgis", "shapefile", "cog", "wmts"], first.Select(provider => provider.ProviderId));
        Assert.Equal(first.Count, second.Count);
        Assert.All(first.Zip(second), pair => Assert.NotSame(pair.First, pair.Second));
        foreach (var provider in first.Concat(second))
        {
            (provider as IDisposable)?.Dispose();
        }
    }

    /// <summary>共享初始化统一默认空间参考、编码、动态编译器和日志接入。</summary>
    [Fact]
    public void InitializeRuntimeAlignsSharedHostingDefaults()
    {
        ZServerHostingExtensions.InitializeRuntime();

        Assert.Equal(4326, SpatialRuntimeInitializer.DefaultSrid);
        Assert.Equal(4326, NtsGeometryServices.Instance.CreateGeometryFactory().SRID);
        Assert.Equal(936, Encoding.GetEncoding(936).CodePage);
        var evaluator = CSharpDynamicCompiler.GetOrCreateContextFuncWithoutCache<int>("1");
        Assert.Equal(1, evaluator(new ExpressionContext()));

        SpatialRuntimeInitializer.Initialize(4490);
        Assert.Equal(4490, NtsGeometryServices.Instance.CreateGeometryFactory().SRID);
        SpatialRuntimeInitializer.Initialize();
        Assert.Equal(4326, NtsGeometryServices.Instance.CreateGeometryFactory().SRID);

        var loggerFactory = new RecordingLoggerFactory();
        try
        {
            ZServerHostingExtensions.InitializeLogging(loggerFactory);
            Log.CreateLogger("hosting-test");
            Assert.True(loggerFactory.Created);
        }
        finally
        {
            ZServerHostingExtensions.InitializeLogging(NullLoggerFactory.Instance);
        }
    }

    private sealed class RecordingLoggerFactory : ILoggerFactory
    {
        public bool Created { get; private set; }

        public void AddProvider(ILoggerProvider provider)
        {
        }

        public ILogger CreateLogger(string categoryName)
        {
            Created = true;
            return NullLogger.Instance;
        }

        public void Dispose()
        {
        }
    }

    /// <summary>组合扩展注册可替换的 Provider 工厂，而不是在宿主中重复硬编码实例。</summary>
    [Fact]
    public void AddZServerSourcesRegistersProviderFactory()
    {
        var services = new ServiceCollection();

        services.AddZServerSources();
        using var provider = services.BuildServiceProvider();

        Assert.IsType<SourceProviderFactory>(provider.GetRequiredService<ISourceProviderFactory>());
    }

    /// <summary>宿主组合根注册快照管理器与配置快照工厂，且管理器不依赖原始配置格式。</summary>
    [Fact]
    public void AddZServerRuntimeRegistersSnapshotManagerAndFactory()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddZServerRuntime(new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        var manager = provider.GetRequiredService<IRuntimeSnapshotManager>();
        var snapshots = provider.GetRequiredService<RuntimeSnapshots>();
        Assert.Same(snapshots, manager);
        Assert.IsType<RuntimeSnapshotFactory>(provider.GetRequiredService<IRuntimeSnapshotFactory>());
    }

    /// <summary>宿主组合根注册可供运行时解析的 Skia 渲染后端。</summary>
    [Fact]
    public void AddZServerRuntimeRegistersSkiaBackend()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddZServerRuntime(new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        Assert.IsType<SkiaImageRenderBackend>(scope.ServiceProvider.GetRequiredService<IImageRenderBackend>());
    }
}
