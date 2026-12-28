using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Newtonsoft.Json.Linq;
using Xunit;
using ZMap;
using ZMap.Engine.Runtime;
using ZMap.Model;
using ZMap.Permission;
using ZMap.Rendering;
using ZMap.Renderer.SkiaSharp;
using ZMap.Source;
using ZMap.Style;
using ZServer.API;
using ZServer.Caching;
using ZServer.Store;
using ZServer.Tests;

namespace ZServer.Host.Tests;

/// <summary>验证同一瓦片经 Orleans Grain 串行调度、缓存命中与取消后恢复。</summary>
public class WmtsTileConcurrencyTests
{
    private const string TileUrl =
        "/wmts?layer=roads&style=&format=image/png&tileMatrixSet=EPSG:4326&tileMatrix=0&tileRow=0&tileCol=0";

    /// <summary>同一快照、初始空缓存的 100 个并发同瓦片请求只渲染并读取数据源一次。</summary>
    [Fact]
    public async Task ConcurrentSameTileRequestsRenderOnceAndShareCompleteCache()
    {
        var cacheRoot = Path.Combine(Path.GetTempPath(), "zserver-tile-concurrency-" +
                                                     Guid.NewGuid().ToString("N"));
        try
        {
            var provider = new CountingRasterProvider { Delay = TimeSpan.FromMilliseconds(100) };
            var backend = new CountingImageRenderBackend();
            using var cache = new FileTileCache(cacheRoot);
            using var factory = new TileConcurrencyFactory(provider, backend, cache);
            using var client = factory.CreateClient();
            await PublishSnapshotAsync(factory);
            using (var lease = factory.Services.GetRequiredService<IRuntimeSnapshotManager>().Acquire())
            {
                Assert.Same(provider, lease.Snapshot.Layers["roads"].SourceBinding.Provider);
            }
            Assert.Same(cache, factory.Services.GetRequiredService<ITileCache>());
            using (var scope = factory.Services.CreateScope())
            {
                Assert.Same(backend, scope.ServiceProvider.GetRequiredService<IImageRenderBackend>());
            }

            var responses = await Task.WhenAll(Enumerable.Range(0, 100)
                .Select(_ => client.GetAsync(TileUrl)));
            try
            {
                Assert.All(responses, response => Assert.True(response.IsSuccessStatusCode));
                Assert.All(responses, response => Assert.Equal("image/png",
                    response.Content.Headers.ContentType?.MediaType));
                foreach (var response in responses)
                {
                    var bytes = await response.Content.ReadAsByteArrayAsync();
                    Assert.True(bytes.Length > 8);
                    Assert.Equal(new byte[] { 137, 80, 78, 71 }, bytes.Take(4).ToArray());
                }
            }
            finally
            {
                foreach (var response in responses)
                {
                    response.Dispose();
                }
            }

            Assert.Equal(1, provider.OpenCount);
            Assert.Equal(1, provider.ReadCount);
            Assert.Equal(1, backend.TargetsCreated);
            var files = Directory.GetFiles(cacheRoot, "*", SearchOption.AllDirectories);
            var tile = Assert.Single(files, file => file.EndsWith(".png", StringComparison.Ordinal));
            Assert.True(new FileInfo(tile).Length > 8);
            Assert.DoesNotContain(files, file => file.EndsWith(".tmp", StringComparison.Ordinal));
        }
        finally
        {
            if (Directory.Exists(cacheRoot))
            {
                Directory.Delete(cacheRoot, true);
            }
        }
    }

    /// <summary>首个渲染请求取消后不留下缓存文件，后续请求可以重新渲染并发布完整缓存。</summary>
    [Fact]
    public async Task CancelledTileRenderReleasesResourcesAndNextRequestRecovers()
    {
        var cacheRoot = Path.Combine(Path.GetTempPath(), "zserver-tile-cancel-" +
                                                     Guid.NewGuid().ToString("N"));
        try
        {
            var provider = new CountingRasterProvider { BlockFirstRead = true };
            var backend = new CountingImageRenderBackend();
            using var cache = new FileTileCache(cacheRoot);
            using var factory = new TileConcurrencyFactory(provider, backend, cache);
            using var client = factory.CreateClient();
            await PublishSnapshotAsync(factory);

            using var cancellation = new CancellationTokenSource();
            var pending = client.GetAsync(TileUrl, cancellation.Token);
            await provider.FirstReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
            await provider.ReaderDisposed.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Empty(Directory.GetFiles(cacheRoot, "*.png", SearchOption.AllDirectories));
            Assert.Empty(Directory.GetFiles(cacheRoot, "*.tmp", SearchOption.AllDirectories));

            using var recovered = await client.GetAsync(TileUrl);
            Assert.True(recovered.IsSuccessStatusCode);
            var bytes = await recovered.Content.ReadAsByteArrayAsync();
            Assert.True(bytes.Length > 8);
            Assert.Equal(new byte[] { 137, 80, 78, 71 }, bytes.Take(4).ToArray());
            Assert.Equal(2, provider.OpenCount);
            Assert.Equal(2, provider.ReadCount);
            var tile = Assert.Single(Directory.GetFiles(cacheRoot, "*.png", SearchOption.AllDirectories));
            Assert.True(new FileInfo(tile).Length > 8);
            Assert.Empty(Directory.GetFiles(cacheRoot, "*.tmp", SearchOption.AllDirectories));
        }
        finally
        {
            if (Directory.Exists(cacheRoot))
            {
                Directory.Delete(cacheRoot, true);
            }
        }
    }

    private static async Task PublishSnapshotAsync(WebApplicationFactory<Program> factory)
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

    private sealed class TileConcurrencyFactory(
        ISourceProvider provider,
        IImageRenderBackend backend,
        ITileCache cache) : WebApplicationFactory<Program>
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
                services.AddSingleton<ISourceProviderFactory>(new FixedProviderFactory(provider));
                services.RemoveAll<IImageRenderBackend>();
                services.AddScoped<IImageRenderBackend>(_ => backend);
                services.RemoveAll<ITileCache>();
                services.AddSingleton(cache);
                services.RemoveAll<IPermissionService>();
                services.AddSingleton<IPermissionService>(new AllowAllPermissionService());
            });
        }
    }

    private sealed class NoopRefreshConfigService(IServiceProvider serviceProvider)
        : RefreshConfigService(serviceProvider, "sld-unconfigured-for-concurrency-tests")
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
        private int _openCount;
        private int _readCount;
        private int _blockedReads;

        public TimeSpan Delay { get; init; }
        public bool BlockFirstRead { get; init; }
        public TaskCompletionSource FirstReadStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReaderDisposed { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int OpenCount => Volatile.Read(ref _openCount);
        public int ReadCount => Volatile.Read(ref _readCount);
        public string ProviderId => "counting";
        public SourceDataKind DataKind => SourceDataKind.Raster;
        public SourceStorageKind StorageKind => SourceStorageKind.File;

        public Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(new SourceInfo
            {
                Srid = 4326,
                Format = "synthetic",
                Extent = new ModelExtent(-180, -90, 180, 90)
            });
        }

        public Task<ISourceReader> OpenAsync(SourceDefinition definition, SourceInfo info,
            SourceOpenContext context, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _openCount);
            return Task.FromResult<ISourceReader>(new Reader(this, info));
        }

        private sealed class Reader(CountingRasterProvider owner, SourceInfo info) : IRasterReader
        {
            public SourceInfo Info => info;

            public async Task<ImageData> ReadAsync(RasterReadRequest request,
                CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref owner._readCount);
                try
                {
                    if (owner.BlockFirstRead && Interlocked.Increment(ref owner._blockedReads) == 1)
                    {
                        owner.FirstReadStarted.TrySetResult();
                        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                    }
                    else if (owner.Delay > TimeSpan.Zero)
                    {
                        await Task.Delay(owner.Delay, cancellationToken);
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }

                var pixels = new byte[4];
                pixels[3] = 255;
                return new ImageData(pixels, ImageDataType.Pixels, 1, 1);
            }

            public ValueTask DisposeAsync()
            {
                owner.ReaderDisposed.TrySetResult();
                return ValueTask.CompletedTask;
            }
        }
    }

    private sealed class CountingImageRenderBackend : IImageRenderBackend
    {
        private readonly SkiaImageRenderBackend _inner = new();
        private int _targetsCreated;

        public int TargetsCreated => Volatile.Read(ref _targetsCreated);
        public string Id => "counting-skia";
        public ImageBackendCapabilities Capabilities => _inner.Capabilities;
        public bool CanEncode(string format, bool transparent) => _inner.CanEncode(format, transparent);

        public bool SupportsSymbolizer(Symbolizer symbolizer) => _inner.SupportsSymbolizer(symbolizer);

        public bool ValidateSymbolizer(Symbolizer symbolizer, SourceFilePolicy resourcePolicy, out string reason) =>
            _inner.ValidateSymbolizer(symbolizer, resourcePolicy, out reason);

        public IRenderTarget CreateTarget(RenderTargetDescriptor descriptor)
        {
            Interlocked.Increment(ref _targetsCreated);
            return _inner.CreateTarget(descriptor);
        }
    }
}
