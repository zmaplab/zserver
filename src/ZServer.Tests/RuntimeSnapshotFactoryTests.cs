using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;
using Xunit;
using ZMap;
using ZMap.Configuration;
using ZMap.Model;
using ZMap.Rendering;
using ZMap.Source;

namespace ZServer.Tests;

/// <summary>验证原始配置到运行时快照的构建边界及候选资源所有权。</summary>
public class RuntimeSnapshotFactoryTests
{
    /// <summary>构建成功后快照持有 Provider，并在快照释放时统一释放。</summary>
    [Fact]
    public async Task BuildsSnapshotAndTransfersProviderOwnership()
    {
        var provider = new TrackingProvider();
        using var services = new ServiceCollection().BuildServiceProvider();
        var factory = new RuntimeSnapshotFactory(new FixedProviderFactory(provider),
            new FixedSecretResolver(), new NullRemoteClient(),
            services.GetRequiredService<IServiceScopeFactory>());

        var snapshot = await factory.BuildAsync([Configuration()], 7, null, CancellationToken.None);
        Assert.Equal(7, snapshot.Version);
        Assert.Equal(0, provider.DisposeCount);
        snapshot.Dispose();
        Assert.Equal(1, provider.DisposeCount);
    }

    /// <summary>规范化配置构建路径将候选隔离源集合写入不可变快照。</summary>
    [Fact]
    public async Task BuildsNormalizedSnapshotWithUnavailableSources()
    {
        var provider = new TrackingProvider();
        using var services = new ServiceCollection().BuildServiceProvider();
        var factory = new RuntimeSnapshotFactory(new FixedProviderFactory(provider),
            new FixedSecretResolver(), new NullRemoteClient(),
            services.GetRequiredService<IServiceScopeFactory>());
        var configuration = JObject.Parse("""
            {
              "sourceSecurity": { "allowedFileRoots": ["/"] },
              "sources": { "roads": { "provider": "tracking", "file": "/tmp/roads.tif" } },
              "styleGroups": { "raster": { "styles": [{ "type": "Raster" }] } },
              "layers": { "roads": { "source": "roads", "styleGroups": ["raster"] } }
            }
            """);
        var normalized = ConfigurationNormalizer.Normalize([configuration], [provider]);

        var snapshot = await factory.BuildAsync(normalized, 9, null, ["offline"], CancellationToken.None);

        Assert.Equal(9, snapshot.Version);
        Assert.Equal(["offline"], snapshot.UnavailableSources);
        snapshot.Dispose();
        Assert.Equal(1, provider.DisposeCount);
    }

    /// <summary>模型构建失败时工厂释放候选 Provider，不留下半初始化资源。</summary>
    [Fact]
    public async Task DisposesProvidersWhenModelBuildFails()
    {
        var provider = new TrackingProvider { FailDiscovery = true };
        using var services = new ServiceCollection().BuildServiceProvider();
        var factory = new RuntimeSnapshotFactory(new FixedProviderFactory(provider),
            new FixedSecretResolver(), new NullRemoteClient(),
            services.GetRequiredService<IServiceScopeFactory>());

        var configuration = JObject.Parse("""
            {
              "sourceSecurity": { "allowedFileRoots": ["/"] },
              "sources": { "roads": { "provider": "tracking", "file": "/tmp/roads.tif" } },
              "layers": { "roads": { "source": "roads" } }
            }
            """);
        await Assert.ThrowsAsync<ModelValidationException>(() =>
            factory.BuildAsync([configuration], 1, null, CancellationToken.None));
        Assert.Equal(1, provider.DisposeCount);
    }

    /// <summary>宿主注册了渲染后端时，工厂在发布前执行后端样式兼容性校验。</summary>
    [Fact]
    public async Task UsesScopedBackendForStyleValidation()
    {
        var provider = new TrackingProvider();
        var services = new ServiceCollection();
        services.AddScoped<IImageRenderBackend, RejectingBackend>();
        using var container = services.BuildServiceProvider();
        var factory = new RuntimeSnapshotFactory(new FixedProviderFactory(provider),
            new FixedSecretResolver(), new NullRemoteClient(),
            container.GetRequiredService<IServiceScopeFactory>());
        var configuration = JObject.Parse("""
            {
              "sourceSecurity": { "allowedFileRoots": ["/"] },
              "sources": { "roads": { "provider": "tracking", "file": "/tmp/roads.tif" } },
              "styleGroups": { "raster": { "styles": [{ "type": "Raster" }] } },
              "layers": { "roads": { "source": "roads", "styleGroups": ["raster"] } }
            }
            """);

        await Assert.ThrowsAsync<ModelValidationException>(() =>
            factory.BuildAsync([configuration], 1, null, CancellationToken.None));
        Assert.Equal(1, provider.DisposeCount);
    }

    private static JObject Configuration() => JObject.Parse("""
        {
          "sourceSecurity": { "allowedFileRoots": ["/"] },
          "sources": { "roads": { "provider": "tracking", "file": "/tmp/roads.tif" } }
        }
        """);

    private sealed class FixedProviderFactory(ISourceProvider provider) : ISourceProviderFactory
    {
        public IReadOnlyList<ISourceProvider> Create() => [provider];
    }

    private sealed class FixedSecretResolver : ISecretResolver
    {
        public Task<string> ResolveAsync(string secretRef, CancellationToken cancellationToken = default) =>
            Task.FromResult("test");
    }

    private sealed class NullRemoteClient : ISourceRemoteClient
    {
        public Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            HttpCompletionOption completionOption, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class TrackingProvider : ISourceProvider, IDisposable
    {
        public bool FailDiscovery { get; init; }
        public int DisposeCount { get; private set; }
        public string ProviderId => "tracking";
        public SourceDataKind DataKind => SourceDataKind.Raster;
        public SourceStorageKind StorageKind => SourceStorageKind.File;

        public Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
            CancellationToken cancellationToken)
        {
            if (FailDiscovery)
                throw new InvalidOperationException("Simulated discovery failure.");
            return Task.FromResult(new SourceInfo
            {
                Srid = 4326,
                Format = "tracking",
                Extent = new ModelExtent(0, 0, 1, 1)
            });
        }

        public Task<ISourceReader> OpenAsync(SourceDefinition definition, SourceInfo info,
            SourceOpenContext context, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void Dispose() => DisposeCount++;
    }

    private sealed class RejectingBackend : IImageRenderBackend
    {
        public string Id => "rejecting";
        public ImageBackendCapabilities Capabilities => ImageBackendCapabilities.Unrestricted;
        public bool CanEncode(string format, bool transparent) => true;
        public IRenderTarget CreateTarget(RenderTargetDescriptor descriptor) =>
            throw new NotSupportedException();
    }
}
