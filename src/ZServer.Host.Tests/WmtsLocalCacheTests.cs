using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Newtonsoft.Json.Linq;
using Orleans;
using Xunit;
using ZMap;
using ZMap.Model;
using ZMap.Permission;
using ZMap.Source;
using ZServer.Caching;
using ZServer.Interfaces;
using ZServer.Interfaces.WMTS;
using ZServer.Store;
using ZServer.Tests;

namespace ZServer.Host.Tests;

/// <summary>验证 API 入口的本地缓存快捷路径命中后不再调用 Orleans Grain。</summary>
public class WmtsLocalCacheTests
{
    private const string TileUrl =
        "/wmts?layer=roads&style=&format=image/png&tileMatrixSet=EPSG:4326&tileMatrix=0&tileRow=0&tileCol=0";

    [Fact]
    public async Task SecondRequestHitsApiLocalCacheWithoutCallingGrain()
    {
        var cacheRoot = Path.Combine(Path.GetTempPath(), "zserver-api-cache-" + Guid.NewGuid().ToString("N"));
        var body = new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4 };
        var cluster = DispatchProxy.Create<IClusterClient, FakeClusterClientProxy>();
        var clusterProxy = (FakeClusterClientProxy)(object)cluster;
        clusterProxy.TileBody = body;
        using var cache = new FileTileCache(cacheRoot);
        try
        {
            using var factory = new LocalCacheFactory(cluster, cache);
            using var client = factory.CreateClient();
            await PublishSnapshotAsync(factory);

            using (var first = await client.GetAsync(TileUrl))
            {
                first.EnsureSuccessStatusCode();
                Assert.Equal(body, await first.Content.ReadAsByteArrayAsync());
            }
            Assert.Equal(1, clusterProxy.GetGrainCalls);
            Assert.Equal(1, clusterProxy.GrainTileCalls);

            using (var second = await client.GetAsync(TileUrl))
            {
                second.EnsureSuccessStatusCode();
                Assert.Equal("image/png", second.Content.Headers.ContentType?.MediaType);
                Assert.Equal(body, await second.Content.ReadAsByteArrayAsync());
            }
            Assert.Equal(1, clusterProxy.GetGrainCalls);
            Assert.Equal(1, clusterProxy.GrainTileCalls);
        }
        finally
        {
            if (Directory.Exists(cacheRoot)) Directory.Delete(cacheRoot, true);
        }
    }

    private static async Task PublishSnapshotAsync(WebApplicationFactory<ZServer.API.Program> factory)
    {
        var configuration = JObject.Parse("""
            {
              "sourceSecurity": { "allowedFileRoots": ["/"] },
              "sources": { "roads": { "provider": "counting", "file": "/tmp/roads.tif" } },
              "styleGroups": { "raster": { "styles": [{ "type": "Raster" }] } },
              "layers": { "roads": { "source": "roads", "styleGroups": ["raster"], "services": ["WMTS"] } }
            }
            """);
        await RuntimeSnapshotTestHelpers.PublishAsync(factory.Services, configuration);
    }

    private sealed class LocalCacheFactory(IClusterClient clusterClient, ITileCache cache)
        : WebApplicationFactory<ZServer.API.Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string>
                {
                    ["standalone"] = "true"
                }));
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IJsonStoreProvider>();
                services.AddSingleton<IJsonStoreProvider>(new EmptyConfiguration());
                services.Replace(ServiceDescriptor.Singleton<RefreshConfigService>(provider =>
                    new NoopRefreshConfigService(provider)));
                services.RemoveAll<ISourceProviderFactory>();
                services.AddSingleton<ISourceProviderFactory>(new FixedProviderFactory(new CountingRasterProvider()));
                services.RemoveAll<ITileCache>();
                services.AddSingleton(cache);
                services.RemoveAll<IPermissionService>();
                services.AddSingleton<IPermissionService>(new AllowAllPermissionService());
                services.RemoveAll<IClusterClient>();
                services.AddSingleton(clusterClient);
            });
        }
    }

    private sealed class NoopRefreshConfigService(IServiceProvider serviceProvider)
        : RefreshConfigService(serviceProvider, "sld-unconfigured-for-local-cache-tests")
    {
        protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.CompletedTask;
    }

    private sealed class FixedProviderFactory(ISourceProvider provider) : ISourceProviderFactory
    {
        public IReadOnlyList<ISourceProvider> Create() => [provider];
    }

    private sealed class EmptyConfiguration : IJsonStoreProvider
    {
        public Task<List<JObject>> GetConfigurationAsync() =>
            Task.FromResult(new List<JObject> { new() });

        public void Check()
        {
        }
    }

    private sealed class CountingRasterProvider : ISourceProvider
    {
        public string ProviderId => "counting";
        public SourceDataKind DataKind => SourceDataKind.Raster;
        public SourceStorageKind StorageKind => SourceStorageKind.File;

        public Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
            CancellationToken cancellationToken) =>
            Task.FromResult(new SourceInfo
            {
                Srid = 4326,
                Format = "synthetic",
                Extent = new ModelExtent(-180, -90, 180, 90)
            });

        public Task<ISourceReader> OpenAsync(SourceDefinition definition, SourceInfo info,
            SourceOpenContext context, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("API local cache hit must not open the data source.");
    }

    public class FakeClusterClientProxy : DispatchProxy
    {
        public byte[] TileBody { get; set; }
        public int GetGrainCalls { get; private set; }
        public int GrainTileCalls { get; private set; }
        private IWMTSGrain _grain;

        protected override object Invoke(MethodInfo targetMethod, object[] args)
        {
            if (targetMethod.Name == nameof(IClusterClient.GetGrain) && targetMethod.IsGenericMethod &&
                targetMethod.GetGenericArguments()[0] == typeof(IWMTSGrain))
            {
                GetGrainCalls++;
                _grain ??= FakeGrainProxy.Create(TileBody, () => GrainTileCalls++);
                return _grain;
            }

            if (targetMethod.ReturnType == typeof(void)) return null;
            return targetMethod.ReturnType.IsValueType ? Activator.CreateInstance(targetMethod.ReturnType) : null;
        }
    }

    public class FakeGrainProxy : DispatchProxy
    {
        private byte[] _body;
        private Action _onTile;

        public static IWMTSGrain Create(byte[] body, Action onTile)
        {
            var proxy = DispatchProxy.Create<IWMTSGrain, FakeGrainProxy>();
            var fake = (FakeGrainProxy)(object)proxy;
            fake._body = body;
            fake._onTile = onTile;
            return proxy;
        }

        protected override object Invoke(MethodInfo targetMethod, object[] args)
        {
            if (targetMethod.Name == nameof(IWMTSGrain.GetTileAsync))
            {
                _onTile?.Invoke();
                return ValueTask.FromResult(ZServerResponseFactory.Ok(_body, "image/png"));
            }

            if (targetMethod.ReturnType == typeof(void)) return null;
            if (targetMethod.ReturnType.IsGenericType &&
                targetMethod.ReturnType.GetGenericTypeDefinition() == typeof(ValueTask<>))
                return Activator.CreateInstance(targetMethod.ReturnType, new object[] { null });
            return targetMethod.ReturnType.IsValueType ? Activator.CreateInstance(targetMethod.ReturnType) : null;
        }
    }
}
