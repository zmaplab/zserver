using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using NetTopologySuite.Geometries;
using Newtonsoft.Json.Linq;
using Xunit;
using ZMap;
using ZMap.Ogc;
using ZMap.Infrastructure;
using ZMap.DynamicCompiler;
using ZMap.Source.Postgre;
using ZMap.Source;
using ZMap.Store;
using ZMap.TileGrid;
using ZServer.Store;

namespace ZServer.Tests;

public class ConfigurationSnapshotsTests
{
    [Fact]
    public void ProductionManagerResolvesWithHttpClientFactory()
    {
        var services = new ServiceCollection();
        services.AddHttpClient();
        services.AddSingleton<ConfigurationSnapshots>();
        using var container = services.BuildServiceProvider();
        var manager = container.GetRequiredService<ConfigurationSnapshots>();
        Assert.Throws<InvalidOperationException>(() => manager.Acquire());
    }

    [Fact]
    public async Task PublicationRetainsOldScopeUntilLastLease()
    {
        var created = new List<TrackingGrid>();
        using var services = CreateServices(created);
        var snapshots = services.GetRequiredService<ConfigurationSnapshots>();
        await snapshots.PublishAsync([new JObject()]);
        using var old = snapshots.Acquire();
        var oldGrid = created[0];
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = Task.Run(async () =>
        {
            using var lease = snapshots.Acquire();
            entered.SetResult();
            await release.Task;
            Assert.Same(oldGrid, lease.GridSets);
            Assert.False(oldGrid.Disposed);
        });
        await entered.Task;
        await snapshots.PublishAsync([new JObject()]);
        using (var current = snapshots.Acquire())
        {
            Assert.NotEqual(old.Version, current.Version);
            Assert.Same(created[1], current.GridSets);
        }
        old.Dispose();
        Assert.Throws<ObjectDisposedException>(() => old.GridSets);
        Assert.False(oldGrid.Disposed);
        release.SetResult();
        await reader;
        Assert.True(oldGrid.Disposed);
    }

    [Fact]
    public async Task InvalidCandidateIsDisposedAndOldVersionSurvives()
    {
        var created = new List<TrackingGrid>();
        using var services = CreateServices(created);
        var snapshots = services.GetRequiredService<ConfigurationSnapshots>();
        Assert.Throws<InvalidOperationException>(() => snapshots.Acquire());
        await snapshots.PublishAsync([new JObject()]);
        using var old = snapshots.Acquire();
        var invalid = JObject.Parse("""{"layers":{"broken":{"source":"missing"}}}""");
        await Assert.ThrowsAsync<ArgumentException>(() => snapshots.PublishAsync([invalid]));
        using var current = snapshots.Acquire();
        Assert.Equal(old.Version, current.Version);
        Assert.True(created[1].Disposed);
        Assert.False(created[0].Disposed);
    }

    [Fact]
    public async Task CancelledCandidateIsDisposedAndDoesNotPublish()
    {
        var created = new List<TrackingGrid>();
        using var services = CreateServices(created);
        var snapshots = services.GetRequiredService<ConfigurationSnapshots>();
        await snapshots.PublishAsync([new JObject()]);
        using var old = snapshots.Acquire();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        TrackingGrid.BlockNext = async () => { entered.SetResult(); await release.Task; };
        using var cancellation = new CancellationTokenSource();
        var publishing = snapshots.PublishAsync([new JObject()], cancellation.Token);
        await entered.Task;
        cancellation.Cancel();
        release.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => publishing);
        using var current = snapshots.Acquire();
        Assert.Equal(old.Version, current.Version);
        Assert.True(created[1].Disposed);
    }

    [Fact]
    public async Task CancelledRequestReleasesItsPinnedVersion()
    {
        var created = new List<TrackingGrid>();
        using var services = CreateServices(created);
        var snapshots = services.GetRequiredService<ConfigurationSnapshots>();
        await snapshots.PublishAsync([new JObject()]);
        using var cancellation = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var request = Task.Run(async () =>
        {
            using var lease = snapshots.Acquire();
            entered.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellation.Token);
        });
        await entered.Task;
        await snapshots.PublishAsync([new JObject()]);
        Assert.False(created[0].Disposed);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
        Assert.True(created[0].Disposed);
    }

    [Fact]
    public async Task FailedFirstPublicationRetriesSameConfiguration()
    {
        var created = new List<TrackingGrid>();
        using var services = CreateServices(created);
        var snapshots = services.GetRequiredService<ConfigurationSnapshots>();
        var refresher = new RefreshConfigService(services);
        var provider = new RepeatedProvider();
        TrackingGrid.FailNext = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            refresher.RefreshAsync(provider, NullLogger.Instance));
        Assert.Throws<InvalidOperationException>(() => snapshots.Acquire());
        Assert.True(created[0].Disposed);
        await refresher.RefreshAsync(provider, NullLogger.Instance);
        using var first = snapshots.Acquire();
        await refresher.RefreshAsync(provider, NullLogger.Instance);
        using var second = snapshots.Acquire();
        Assert.Equal(first.Version, second.Version);
        Assert.Equal(2, created.Count);
    }

    [Fact]
    public async Task InFlightQueryUsesItsOriginalLayerAndSource()
    {
        var created = new List<TrackingGrid>();
        using var services = CreateServices(created);
        var snapshots = services.GetRequiredService<ConfigurationSnapshots>();
        await snapshots.PublishAsync([LayerConfiguration("old_data")]);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = Task.Run(async () =>
        {
            using var lease = snapshots.Acquire();
            entered.SetResult();
            await release.Task;
            var layers = await lease.LayerQuery.GetLayersAsync([new LayerQuery(null, "roads", null)], new AllowAllPermissionService(), "old");
            var layer = Assert.Single(layers.Layers);
            try { Assert.Equal("old_data", Assert.IsType<PostgreSource>(layer.Source).Table); }
            finally { layer.Source.Dispose(); }
        });
        await entered.Task;
        await snapshots.PublishAsync([LayerConfiguration("new_data")]);
        using (var lease = snapshots.Acquire())
        {
            var layers = await lease.LayerQuery.GetLayersAsync([new LayerQuery(null, "roads", null)], new AllowAllPermissionService(), "new");
            var layer = Assert.Single(layers.Layers);
            try { Assert.Equal("new_data", Assert.IsType<PostgreSource>(layer.Source).Table); }
            finally { layer.Source.Dispose(); }
        }
        release.SetResult();
        await reader;
    }

    [Fact]
    public async Task DuplicateLayerNameAcrossGroupsRejectsCandidate()
    {
        var created = new List<TrackingGrid>();
        using var services = CreateServices(created);
        var snapshots = services.GetRequiredService<ConfigurationSnapshots>();
        await snapshots.PublishAsync([LayerConfiguration("old_data")]);
        using var old = snapshots.Acquire();
        var first = LayerConfiguration("new_data");
        first["resourceGroups"] = JObject.Parse("""{"a":{},"b":{}}""");
        first["layers"]["roads"]["resourceGroup"] = "a";
        var duplicate = JObject.Parse("""{"layers":{"roads":{"resourceGroup":"b","source":"source"}}}""");
        await Assert.ThrowsAsync<ArgumentException>(() => snapshots.PublishAsync([first, duplicate]));
        using var current = snapshots.Acquire();
        Assert.Equal(old.Version, current.Version);
        Assert.True(created[1].Disposed);
    }

    /// <summary>可解析的旧版跨组和无组引用保留成员自身归属，不代表请求已经通过授权。</summary>
    [Fact]
    public async Task LegacyGroupReferencesPreserveMemberOwnership()
    {
        var created = new List<TrackingGrid>();
        using var services = CreateServices(created);
        var snapshots = services.GetRequiredService<ConfigurationSnapshots>();
        await snapshots.PublishAsync([LegacyGroupConfiguration()]);
        using var lease = snapshots.Acquire();
        var group = await lease.Services.GetRequiredService<ILayerGroupStore>().FindAsync("owner", "composite");
        Assert.NotNull(group);
        try
        {
            Assert.Equal("owner", group.ResourceGroup.Name);
            Assert.Collection(group.Layers,
                layer => { Assert.Equal("foreign", layer.Name); Assert.Equal("other", layer.ResourceGroup.Name); Assert.Equal("other-id", layer.ResourceId); },
                layer => { Assert.Equal("foreign", layer.Name); Assert.Equal("other", layer.ResourceGroup.Name); Assert.Equal("other-id", layer.ResourceId); },
                layer => { Assert.Equal("free", layer.Name); Assert.Null(layer.ResourceGroup); Assert.Equal("free", layer.ResourceId); },
                layer => { Assert.Equal("local", layer.Name); Assert.Equal("owner", layer.ResourceGroup.Name); Assert.Equal("owner-id", layer.ResourceId); });
        }
        finally
        {
            foreach (var layer in group.Layers)
                layer.Source.Dispose();
        }
    }

    /// <summary>错误限定组或不存在的成员使候选失败，并保留先前健康版本。</summary>
    [Theory]
    [InlineData("other:local")]
    [InlineData("owner:free")]
    [InlineData("missing")]
    [InlineData("unknown:foreign")]
    public async Task InvalidLegacyGroupReferenceRejectsCandidate(string reference)
    {
        var created = new List<TrackingGrid>();
        using var services = CreateServices(created);
        var snapshots = services.GetRequiredService<ConfigurationSnapshots>();
        await snapshots.PublishAsync([LegacyGroupConfiguration()]);
        using var old = snapshots.Acquire();
        var candidate = LegacyGroupConfiguration();
        candidate["layerGroups"]["composite"]["layers"] = new JArray(reference);
        var error = await Assert.ThrowsAsync<ArgumentException>(() => snapshots.PublishAsync([candidate]));
        Assert.Contains(reference, error.Message);
        using var current = snapshots.Acquire();
        Assert.Equal(old.Version, current.Version);
        Assert.True(created[1].Disposed);
    }

    private static JObject LegacyGroupConfiguration()
    {
        var configuration = LayerConfiguration("roads");
        configuration["resourceGroups"] = JObject.Parse("""{"owner":{"id":"owner-id"},"other":{"id":"other-id"}}""");
        configuration["layers"] = JObject.Parse("""
            {
              "local":{"resourceGroup":"owner","source":"source"},
              "foreign":{"resourceGroup":"other","source":"source"},
              "free":{"source":"source"}
            }
            """);
        configuration["layerGroups"] = JObject.Parse("""
            {"composite":{"resourceGroup":"owner","layers":["other:foreign","foreign","free","owner:local"]}}
            """);
        return configuration;
    }

    [Fact]
    public async Task ChangedSldPublishesNewVersionAndCacheIdentity()
    {
        CSharpDynamicCompiler.Load<NatashaDynamicCompiler>();
        var directory = Path.Combine(Path.GetTempPath(), "zserver-sld-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var file = Path.Combine(directory, "style.sld");
            const string prefix = "<StyledLayerDescriptor><Name>valid</Name><NamedLayer><Name>roads</Name>" +
                                  "<UserStyle><FeatureTypeStyle><Rule><LineSymbolizer><Stroke>" +
                                  "<SvgParameter name='stroke'>";
            const string suffix = "</SvgParameter></Stroke></LineSymbolizer></Rule></FeatureTypeStyle>" +
                                  "</UserStyle></NamedLayer></StyledLayerDescriptor>";
            await File.WriteAllTextAsync(file, prefix + "#ff0000" + suffix);
            var services = new ServiceCollection();
            services.AddSingleton(provider => new ConfigurationSnapshots(provider, () => new GridSetStore(),
                () => new SldStore(directory)));
            using var container = services.BuildServiceProvider();
            var snapshots = container.GetRequiredService<ConfigurationSnapshots>();
            var refresh = new RefreshConfigService(container);
            var provider = new RepeatedProvider();
            await refresh.RefreshAsync(provider, NullLogger.Instance);
            using var old = snapshots.Acquire();
            await File.WriteAllTextAsync(file, prefix + "#00ff00" + suffix);
            await refresh.RefreshAsync(provider, NullLogger.Instance);
            using var current = snapshots.Acquire();
            Assert.NotEqual(old.Version, current.Version);
            var oldPath = Utility.GetWmtsPath("roads", null, "image/png", "EPSG:4326", "0", 0, 0, false, null, old.Version);
            var newPath = Utility.GetWmtsPath("roads", null, "image/png", "EPSG:4326", "0", 0, 0, false, null, current.Version);
            Assert.NotEqual(oldPath.FullPath, newPath.FullPath);
            await refresh.RefreshAsync(provider, NullLogger.Instance);
            using var unchanged = snapshots.Acquire();
            Assert.Equal(current.Version, unchanged.Version);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task DisposalFailureDoesNotReportSuccessfulSwapAsFailed()
    {
        var created = new List<TrackingGrid>();
        using var services = CreateServices(created);
        var snapshots = services.GetRequiredService<ConfigurationSnapshots>();
        await snapshots.PublishAsync([new JObject()]);
        using var old = snapshots.Acquire();
        created[0].ThrowOnDispose = true;
        old.Dispose();
        await snapshots.PublishAsync([new JObject()]);
        using var current = snapshots.Acquire();
        Assert.NotEqual(old.Version, current.Version);
        Assert.True(created[0].Disposed);
    }

    [Fact]
    public async Task MissingCogDoesNotReplaceHealthySnapshot()
    {
        var created = new List<TrackingGrid>();
        using var services = CreateServices(created);
        var snapshots = services.GetRequiredService<ConfigurationSnapshots>();
        await snapshots.PublishAsync([new JObject()]);
        using var old = snapshots.Acquire();
        var file = Path.Combine(Directory.GetCurrentDirectory(), "missing-" + Guid.NewGuid().ToString("N") + ".tif");
        var candidate = new JObject
        {
            ["sources"] = new JObject
            {
                ["missing"] = new JObject
                {
                    ["provider"] = "ZMap.Source.CloudOptimizedGeoTIFF.COGGeoTiffSource, ZMap.Source.CloudOptimizedGeoTIFF",
                    ["file"] = file
                }
            }
        };
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => snapshots.PublishAsync([candidate]));
        Assert.Contains("sources.missing", error.Message);
        using var current = snapshots.Acquire();
        Assert.Equal(old.Version, current.Version);
        Assert.True(created[1].Disposed);
    }

    [Fact]
    public async Task UnreachableDatabaseRejectsCandidateAndKeepsOldVersion()
    {
        var services = new ServiceCollection();
        services.AddSingleton(provider => new ConfigurationSnapshots(provider, () => new GridSetStore(),
            () => new SldStore("unconfigured-sld")));
        using var container = services.BuildServiceProvider();
        var snapshots = container.GetRequiredService<ConfigurationSnapshots>();
        await snapshots.PublishAsync([new JObject()]);
        using var old = snapshots.Acquire();
        var configuration = LayerConfiguration("roads");
        configuration["connectionProfiles"]["shared"]["host"] = "127.0.0.1";
        configuration["connectionProfiles"]["shared"]["port"] = 1;
        configuration["connectionProfiles"]["shared"]["connectionTimeout"] = 1;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => snapshots.PublishAsync([configuration]));
        Assert.Contains("layers.roads.source", error.Message);
        using var current = snapshots.Acquire();
        Assert.Equal(old.Version, current.Version);
    }

    [Fact]
    public async Task CancellingDatabaseHandshakeDiscardsCandidate()
    {
        var created = new List<TrackingGrid>();
        var services = new ServiceCollection();
        services.AddSingleton(provider => new ConfigurationSnapshots(provider, () =>
        {
            var grid = new TrackingGrid();
            created.Add(grid);
            return grid;
        }, () => new SldStore("unconfigured-sld")));
        using var container = services.BuildServiceProvider();
        var snapshots = container.GetRequiredService<ConfigurationSnapshots>();
        await snapshots.PublishAsync([new JObject()]);
        using var old = snapshots.Acquire();
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var configuration = LayerConfiguration("roads");
            configuration["connectionProfiles"]["shared"]["host"] = "127.0.0.1";
            configuration["connectionProfiles"]["shared"]["port"] = ((IPEndPoint)listener.LocalEndpoint).Port;
            using var cancellation = new CancellationTokenSource();
            var publishing = snapshots.PublishAsync([configuration], cancellation.Token);
            using var accepted = await listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(10));
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => publishing);
            using var current = snapshots.Acquire();
            Assert.Equal(old.Version, current.Version);
            Assert.True(created[1].Disposed);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task DatasetsOnOneConnectionAreValidatedInOneBatch()
    {
        var services = new ServiceCollection();
        services.AddSingleton(provider => new ConfigurationSnapshots(provider, () => new GridSetStore(),
            () => new SldStore("unconfigured-sld")));
        using var container = services.BuildServiceProvider();
        var snapshots = container.GetRequiredService<ConfigurationSnapshots>();
        var provider = typeof(BatchProbeSource).AssemblyQualifiedName;
        var configuration = new JObject
        {
            ["sources"] = new JObject
            {
                ["one"] = new JObject { ["provider"] = provider, ["connectionString"] = "shared" },
                ["two"] = new JObject { ["provider"] = provider, ["connectionString"] = "shared" }
            },
            ["layers"] = new JObject
            {
                ["first"] = new JObject { ["source"] = "one" },
                ["second"] = new JObject { ["source"] = "two" }
            }
        };
        BatchProbeSource.BatchSizes.Clear();
        BatchProbeSource.FailSecond = false;
        try
        {
            await snapshots.PublishAsync([configuration]);
            Assert.Equal([2], BatchProbeSource.BatchSizes);
            using var old = snapshots.Acquire();
            BatchProbeSource.FailSecond = true;
            var error = await Assert.ThrowsAsync<ArgumentException>(() => snapshots.PublishAsync([configuration]));
            Assert.Contains($"layers.{BatchProbeSource.FailedLayer}.source.Geometry", error.Message);
            using var current = snapshots.Acquire();
            Assert.Equal(old.Version, current.Version);
            Assert.Equal([2, 2], BatchProbeSource.BatchSizes);
        }
        finally
        {
            BatchProbeSource.FailSecond = false;
            BatchProbeSource.BatchSizes.Clear();
        }
    }

    // 可控数据源用于观察候选装配的实际批次和失败项映射，不连接外部数据库。
    private sealed class BatchProbeSource(string connectionString) : SpatialDatabaseSource(connectionString)
    {
        internal static readonly List<int> BatchSizes = [];
        internal static bool FailSecond;
        internal static string FailedLayer;
        public override Envelope Envelope => null;
        public override ISource Clone() => (ISource)MemberwiseClone();
        public override void Dispose() { }
        public override async IAsyncEnumerable<Feature> GetFeaturesAsync(Envelope extent, string fitler,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            yield break;
        }
        public override Task LoadBatchAsync(IReadOnlyList<SpatialDatabaseSource> sources, CancellationToken cancellationToken)
        {
            BatchSizes.Add(sources.Count);
            if (FailSecond)
            {
                FailedLayer = sources[1].Key;
                throw new DatasetValidationException(1, "Geometry", "Simulated missing geometry.");
            }
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task InvalidSldBlocksHostStartupAndFailedRefreshRetainsVersion()
    {
        CSharpDynamicCompiler.Load<NatashaDynamicCompiler>();
        var directory = Path.Combine(Path.GetTempPath(), "zserver-invalid-sld-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "style.sld");
        try
        {
            await File.WriteAllTextAsync(path, "<not-valid");
            using (var invalidHost = CreateHost(directory))
            {
                await Assert.ThrowsAnyAsync<Exception>(() => invalidHost.StartAsync());
                var manager = invalidHost.Services.GetRequiredService<ConfigurationSnapshots>();
                Assert.Throws<InvalidOperationException>(() => manager.Acquire());
            }
            await File.WriteAllTextAsync(path,
                "<StyledLayerDescriptor><Name>valid</Name><NamedLayer><Name>roads</Name>" +
                "<UserStyle><FeatureTypeStyle><Rule><LineSymbolizer><Stroke>" +
                "<SvgParameter name='stroke'>#ff0000</SvgParameter>" +
                "</Stroke></LineSymbolizer></Rule></FeatureTypeStyle></UserStyle></NamedLayer></StyledLayerDescriptor>");
            using var host = CreateHost(directory);
            await host.StartAsync();
            var snapshots = host.Services.GetRequiredService<ConfigurationSnapshots>();
            using var old = snapshots.Acquire();
            await File.WriteAllTextAsync(path, "<not-valid");
            var refresher = host.Services.GetRequiredService<RefreshConfigService>();
            await Assert.ThrowsAnyAsync<Exception>(() =>
                refresher.RefreshAsync(host.Services.GetRequiredService<IJsonStoreProvider>(), NullLogger.Instance));
            using var current = snapshots.Acquire();
            Assert.Equal(old.Version, current.Version);
            await host.StopAsync();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static IHost CreateHost(string sldDirectory) => new HostBuilder()
        .ConfigureServices(services =>
        {
            services.AddLogging();
            services.AddSingleton<IJsonStoreProvider, RepeatedProvider>();
            services.AddSingleton(provider => new ConfigurationSnapshots(provider, () => new GridSetStore(),
                () => new SldStore(sldDirectory)));
            services.AddSingleton<RefreshConfigService>();
            services.AddHostedService(provider => provider.GetRequiredService<RefreshConfigService>());
        }).Build();

    private static JObject LayerConfiguration(string table) => JObject.Parse($$"""
    {
      "connectionProfiles": { "shared": { "provider": "postgis", "host": "localhost", "database": "maps", "username": "reader" } },
      "sources": { "source": { "profile": "shared", "table": "{{table}}" } },
      "layers": { "roads": { "source": "source" } }
    }
    """);

    private sealed class RepeatedProvider : IJsonStoreProvider
    {
        public Task<List<JObject>> GetConfigurationAsync() => Task.FromResult(new List<JObject> { new() });
        public void Check() { }
    }

    private static ServiceProvider CreateServices(List<TrackingGrid> created)
    {
        var services = new ServiceCollection();
        services.AddScoped<IGridSetStore>(_ =>
        {
            var grid = new TrackingGrid();
            created.Add(grid);
            return grid;
        });
        services.AddScoped<ISourceStore, SourceStore>();
        services.AddScoped<IStyleGroupStore, StyleGroupStore>();
        services.AddScoped<ISldStore>(_ => new SldStore("unconfigured-sld"));
        services.AddScoped<IResourceGroupStore, ResourceGroupStore>();
        services.AddScoped<ILayerStore, LayerStore>();
        services.AddScoped<ILayerGroupStore, LayerGroupStore>();
        services.AddScoped<ILayerQueryService, LayerQueryService>();
        services.AddSingleton(provider => new ConfigurationSnapshots(provider, () =>
        {
            var grid = new TrackingGrid();
            created.Add(grid);
            return grid;
        }, () => new SldStore("unconfigured-sld"), (_, _) => Task.CompletedTask));
        return services.BuildServiceProvider();
    }

    private sealed class TrackingGrid : IGridSetStore, IDisposable
    {
        public static Func<Task> BlockNext;
        public static bool FailNext;
        public bool Disposed { get; private set; }
        public bool ThrowOnDispose { get; set; }
        public async Task RefreshAsync(List<JObject> configurations)
        {
            if (FailNext)
            {
                FailNext = false;
                throw new InvalidOperationException("Candidate build failed.");
            }
            var block = Interlocked.Exchange(ref BlockNext, null);
            if (block != null) await block();
        }
        public Task<GridSet> FindAsync(string name) => Task.FromResult<GridSet>(null);
        public Task<IReadOnlyList<GridSet>> GetAllAsync()
            => Task.FromResult<IReadOnlyList<GridSet>>([]);
        public void Dispose()
        {
            Disposed = true;
            if (ThrowOnDispose) throw new InvalidOperationException("test disposal failure");
        }
    }
}
