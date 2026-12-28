using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;
using Xunit;
using ZMap.Infrastructure;
using ZMap.Model;
using ZMap.DynamicCompiler;
using ZMap.Engine.Runtime;
using ZMap.Source.Postgre;
using ZMap.Source.CloudOptimizedGeoTIFF;
using ZMap.Source.ShapeFile;
using ZMap.Source;
using ZMap.Source.Wmts;
using ZServer.Store;
using ZMap.Configuration;
using ZServer.Caching;
using ZServer.Secrets;

namespace ZServer.Tests;

public class ConfigurationSnapshotsTests
{
    /// <summary>首次加载隔离失败源，同一配置可逐步恢复且不发布缺失成员的图层组。</summary>
    [Fact]
    public async Task FirstLoadPublishesAvailableSourcesAndRecoversIncrementally()
    {
        var failing = new HashSet<string>(StringComparer.Ordinal) { "offline-a", "offline-b" };
        JObject built = null;
        using var snapshots = new TestRuntimeSnapshots(async (documents, version, cancellationToken) =>
        {
            var sources = (JObject)documents[0]["sources"];
            foreach (var name in new[] { "offline-a", "offline-b" })
                if (sources[name] != null && failing.Contains(name))
                    throw new ModelValidationException($"sources.{name}.provider", "invalid", "unavailable");
            built = (JObject)documents[0].DeepClone();
            var store = new ConfigurationModelStore([new WmtsSourceProvider()], new EnvironmentSecretResolver());
            var model = await store.BuildAsync([new JObject()], cancellationToken);
            return new RuntimeSnapshotBuilder().Build(model, version);
        });
        var registrations = new ServiceCollection();
        registrations.AddTestSnapshots(snapshots);
        using var services = registrations.BuildServiceProvider();
        var refresher = new RefreshConfigService(services, "unconfigured-sld");
        var document = JObject.Parse("""
            {"sources":{"good":{},"offline-a":{},"offline-b":{}},
             "layers":{"good":{"source":"good"},"a":{"source":"offline-a"},"b":{"source":"offline-b"}},
             "layerGroups":{"mixed":{"layers":["good","b"]}}}
            """);
        var provider = new FixedConfigurationProvider(document);

        await refresher.RefreshAsync(provider, NullLogger.Instance);
        using (var first = snapshots.Acquire())
            Assert.Equal(2, first.Snapshot.UnavailableSources.Count);
        Assert.NotNull(built["layers"]["good"]);
        Assert.Null(built["layerGroups"]["mixed"]);
        Assert.NotNull(document["layers"]["a"]);

        failing.Remove("offline-a");
        await refresher.RefreshAsync(provider, NullLogger.Instance);
        using (var second = snapshots.Acquire())
            Assert.Equal(["offline-b"], second.Snapshot.UnavailableSources);
        Assert.NotNull(built["layers"]["a"]);

        failing.Clear();
        await refresher.RefreshAsync(provider, NullLogger.Instance);
        using var complete = snapshots.Acquire();
        Assert.Empty(complete.Snapshot.UnavailableSources);
        Assert.NotNull(built["layerGroups"]["mixed"]);
    }

    /// <summary>首版候选仍在等待数据源时宿主可以启动，停止信号能取消候选。</summary>
    [Fact]
    public async Task HostStartsWhileFirstConfigurationIsLoading()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var host = new HostBuilder().ConfigureServices(services =>
        {
            services.AddLogging();
            services.AddSingleton<IJsonStoreProvider, RepeatedProvider>();
            var snapshots = new TestRuntimeSnapshots(async (_, _, token) =>
            {
                entered.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                throw new InvalidOperationException();
            });
            services.AddTestSnapshots(snapshots);
            services.AddSingleton(provider => new RefreshConfigService(provider, "unconfigured-sld"));
            services.AddHostedService(provider => provider.GetRequiredService<RefreshConfigService>());
        }).Build();

        await host.StartAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(host.Services.GetRequiredService<IRuntimeSnapshotManager>().IsReady);
        await host.StopAsync();
    }

    /// <summary>真实配置构建链在源发现失败时仍发布其他图层，并在恢复后发布完整快照。</summary>
    [Fact]
    public async Task SourceDiscoveryFailureIsolatesOnlyItsDependentLayers()
    {
        var failing = new HashSet<string>(StringComparer.Ordinal) { "offline" };
        using var snapshots = new TestRuntimeSnapshots(async (documents, version, cancellationToken) =>
        {
            var store = new ConfigurationModelStore([new FailingFileProvider(failing)],
                new EnvironmentSecretResolver());
            var model = await store.BuildAsync(documents, cancellationToken);
            return new RuntimeSnapshotBuilder().Build(model, version);
        });
        var registrations = new ServiceCollection();
        registrations.AddTestSnapshots(snapshots);
        using var services = registrations.BuildServiceProvider();
        var refresher = new RefreshConfigService(services, "unconfigured-sld");
        var provider = new FixedConfigurationProvider(JObject.Parse("""
            {"sources":{"good":{"provider":"shapefile","file":"good.shp"},
                        "offline":{"provider":"shapefile","file":"offline.shp"}},
             "layers":{"good":{"source":"good"},"offline":{"source":"offline"}}}
            """));

        await refresher.RefreshAsync(provider, NullLogger.Instance);
        using (var partial = snapshots.Acquire())
        {
            Assert.True(partial.Snapshot.Layers.ContainsKey("good"));
            Assert.False(partial.Snapshot.Layers.ContainsKey("offline"));
            Assert.Contains("offline", partial.Snapshot.UnavailableSources);
        }

        failing.Clear();
        await refresher.RefreshAsync(provider, NullLogger.Instance);
        using var recovered = snapshots.Acquire();
        Assert.True(recovered.Snapshot.Layers.ContainsKey("offline"));
        Assert.Empty(recovered.Snapshot.UnavailableSources);
    }

    /// <summary>文件内容变化不妨碍同一份部分快照逐步恢复其他数据源。</summary>
    [Fact]
    public async Task PartialConfigurationRecoversWhenSourceFileFingerprintChanges()
    {
        var directory = Path.Combine(Path.GetTempPath(), "zserver-partial-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var failing = new HashSet<string>(StringComparer.Ordinal) { "offline-a", "offline-b" };
            using var snapshots = new TestRuntimeSnapshots(async (documents, version, cancellationToken) =>
            {
                var store = new ConfigurationModelStore([new FailingFileProvider(failing)],
                    new EnvironmentSecretResolver());
                var model = await store.BuildAsync(documents, cancellationToken);
                return new RuntimeSnapshotBuilder().Build(model, version);
            });
            var registrations = new ServiceCollection();
            registrations.AddTestSnapshots(snapshots);
            registrations.AddSingleton<ISourceProviderFactory, ShapeFileProviderFactory>();
            using var services = registrations.BuildServiceProvider();
            var refresher = new RefreshConfigService(services, "unconfigured-sld");
            var document = JObject.Parse("""
                {"sourceSecurity":{"allowedFileRoots":[]},
                 "sources":{"good":{"provider":"shapefile","file":"good.shp"},
                            "offline-a":{"provider":"shapefile","file":"a.shp"},
                            "offline-b":{"provider":"shapefile","file":"b.shp"}},
                 "layers":{"good":{"source":"good"},"a":{"source":"offline-a"},"b":{"source":"offline-b"}}}
                """);
            document["sourceSecurity"]["allowedFileRoots"] = new JArray(directory);
            document["sources"]["good"]["file"] = Path.Combine(directory, "good.shp");
            document["sources"]["offline-a"]["file"] = Path.Combine(directory, "a.shp");
            document["sources"]["offline-b"]["file"] = Path.Combine(directory, "b.shp");
            var provider = new FixedConfigurationProvider(document);
            await refresher.RefreshAsync(provider, NullLogger.Instance);

            await File.WriteAllTextAsync(Path.Combine(directory, "a.shp"), "recovered");
            failing.Remove("offline-a");
            await refresher.RefreshAsync(provider, NullLogger.Instance);
            using var recovered = snapshots.Acquire();
            Assert.True(recovered.Snapshot.Layers.ContainsKey("a"));
            Assert.Contains("offline-b", recovered.Snapshot.UnavailableSources);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    /// <summary>首版构建失败后相同配置可重试，成功后相同指纹不会再次构建。</summary>
    [Fact]
    public async Task FailedFirstPublicationRetriesSameConfiguration()
    {
        var attempts = 0;
        var snapshots = new TestRuntimeSnapshots(async (_, version, cancellationToken) =>
        {
            attempts++;
            if (attempts == 1)
                throw new InvalidOperationException("Simulated initial build failure.");
            var store = new ConfigurationModelStore([new WmtsSourceProvider()], new EnvironmentSecretResolver());
            var model = await store.BuildAsync([new JObject()], cancellationToken);
            return new RuntimeSnapshotBuilder().Build(model, version);
        });
        var registrations = new ServiceCollection();
        registrations.AddTestSnapshots(snapshots);
        using var services = registrations.BuildServiceProvider();
        var refresher = new RefreshConfigService(services, "unconfigured-sld");
        var provider = new RepeatedProvider();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            refresher.RefreshAsync(provider, NullLogger.Instance));
        Assert.Throws<InvalidOperationException>(() => snapshots.Acquire());
        await refresher.RefreshAsync(provider, NullLogger.Instance);
        using var first = snapshots.Acquire();
        await refresher.RefreshAsync(provider, NullLogger.Instance);
        using var second = snapshots.Acquire();
        Assert.Same(first.Snapshot, second.Snapshot);
        Assert.Equal(2, attempts);
    }

    /// <summary>运行时候选构建失败时不发布快照，并允许重试相同配置。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RuntimeValidationFailureAllowsRetry(bool invalidOperation)
    {
        var attempts = 0;
        var runtime = new TestRuntimeSnapshots((_, _, _) =>
        {
            attempts++;
            Exception error = invalidOperation
                ? new InvalidOperationException("Runtime candidate failed.")
                : new ModelValidationException("layers.roads.source", "invalid", "Invalid source.");
            return Task.FromException<RuntimeSnapshot>(error);
        });
        var registrations = new ServiceCollection();
        registrations.AddTestSnapshots(runtime);
        using var services = registrations.BuildServiceProvider();
        var refresher = new RefreshConfigService(services, "unconfigured-sld");
        var provider = new RepeatedProvider();

        for (var i = 0; i < 2; i++)
        {
            if (invalidOperation)
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    refresher.RefreshAsync(provider, NullLogger.Instance));
            }
            else
            {
                var error = await Assert.ThrowsAsync<ModelValidationException>(() =>
                    refresher.RefreshAsync(provider, NullLogger.Instance));
                Assert.Equal("layers.roads.source", error.Path);
            }
        }

        Assert.Throws<InvalidOperationException>(() => runtime.Acquire());
        Assert.Equal(2, attempts);
    }

    /// <summary>已发布 V2 版本在新候选被拒绝后保持可用，已发布指纹不被失败候选覆盖。</summary>
    [Fact]
    public async Task RejectedRefreshRetainsPublishedRuntimeAndFingerprint()
    {
        var attempts = 0;
        var runtime = new TestRuntimeSnapshots(async (_, version, cancellationToken) =>
        {
            attempts++;
            if (attempts > 1)
                throw new ModelValidationException("layers.roads.source", "invalid", "Invalid source.");

            var store = new ConfigurationModelStore([new WmtsSourceProvider()], new EnvironmentSecretResolver());
            var model = await store.BuildAsync([new JObject()], cancellationToken);
            return new RuntimeSnapshotBuilder().Build(model, version);
        });
        var registrations = new ServiceCollection();
        registrations.AddTestSnapshots(runtime);
        using var services = registrations.BuildServiceProvider();
        var refresher = new RefreshConfigService(services, "unconfigured-sld");
        var provider = new MutableProvider();
        await refresher.RefreshAsync(provider, NullLogger.Instance);
        using var original = runtime.Acquire();

        provider.Revision = 2;
        await Assert.ThrowsAsync<ModelValidationException>(() => refresher.RefreshAsync(provider, NullLogger.Instance));
        using (var retained = runtime.Acquire())
            Assert.Same(original.Snapshot, retained.Snapshot);

        provider.Revision = 1;
        await refresher.RefreshAsync(provider, NullLogger.Instance);
        Assert.Equal(2, attempts);
        provider.Revision = 2;
        await Assert.ThrowsAsync<ModelValidationException>(() => refresher.RefreshAsync(provider, NullLogger.Instance));
        Assert.Equal(3, attempts);
        using var current = runtime.Acquire();
        Assert.Same(original.Snapshot, current.Snapshot);
    }

    /// <summary>构建结束前取消刷新时保留已发布版本，并允许使用相同配置重新发布。</summary>
    [Fact]
    public async Task CancelledRefreshRetainsRuntimeAndCanRetry()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = 0;
        var runtime = new TestRuntimeSnapshots(async (_, version, _) =>
        {
            attempts++;
            var store = new ConfigurationModelStore([new WmtsSourceProvider()], new EnvironmentSecretResolver());
            var model = await store.BuildAsync([new JObject()]);
            var candidate = new RuntimeSnapshotBuilder().Build(model, version);
            if (attempts == 2)
            {
                entered.SetResult();
                await finish.Task;
            }
            return candidate;
        });
        var registrations = new ServiceCollection();
        registrations.AddTestSnapshots(runtime);
        using var services = registrations.BuildServiceProvider();
        var refresher = new RefreshConfigService(services, "unconfigured-sld");
        var provider = new MutableProvider();
        await refresher.RefreshAsync(provider, NullLogger.Instance);
        using var original = runtime.Acquire();

        provider.Revision = 2;
        using var cancellation = new CancellationTokenSource();
        var refresh = refresher.RefreshAsync(provider, NullLogger.Instance, cancellation.Token);
        await entered.Task;
        cancellation.Cancel();
        finish.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => refresh);
        using (var retained = runtime.Acquire())
            Assert.Same(original.Snapshot, retained.Snapshot);

        await refresher.RefreshAsync(provider, NullLogger.Instance);
        using var current = runtime.Acquire();
        Assert.NotSame(original.Snapshot, current.Snapshot);
        Assert.Equal(3, attempts);
    }

    /// <summary>运行时快照被独立发布后，即使配置指纹未变也必须重新发布。</summary>
    [Fact]
    public async Task IndependentPublicationInvalidatesRefreshFingerprint()
    {
        var builds = 0;
        var runtime = new TestRuntimeSnapshots(async (_, version, token) =>
        {
            builds++;
            var store = new ConfigurationModelStore([new WmtsSourceProvider()], new EnvironmentSecretResolver());
            var model = await store.BuildAsync([new JObject()], token);
            return new RuntimeSnapshotBuilder().Build(model, version);
        });
        var registrations = new ServiceCollection();
        registrations.AddTestSnapshots(runtime);
        using var services = registrations.BuildServiceProvider();
        var refresher = new RefreshConfigService(services, "unconfigured-sld");
        var provider = new MutableProvider();
        await refresher.RefreshAsync(provider, NullLogger.Instance);
        await runtime.PublishAsync([]);
        using var independentRuntime = runtime.Acquire();

        await refresher.RefreshAsync(provider, NullLogger.Instance);
        using var restoredRuntime = runtime.Acquire();
        Assert.NotSame(independentRuntime.Snapshot, restoredRuntime.Snapshot);
        Assert.Equal(3, builds);
    }

    /// <summary>被并发发布超越的刷新不得记录其指纹，后续相同配置仍会重试。</summary>
    [Fact]
    public async Task SupersededRefreshDoesNotClaimPublishedFingerprint()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var builds = 0;
        var runtime = new TestRuntimeSnapshots(async (_, version, token) =>
        {
            var attempt = Interlocked.Increment(ref builds);
            var store = new ConfigurationModelStore([new WmtsSourceProvider()], new EnvironmentSecretResolver());
            var model = await store.BuildAsync([new JObject()], token);
            var candidate = new RuntimeSnapshotBuilder().Build(model, version);
            if (attempt == 2)
            {
                entered.SetResult();
                await finish.Task;
            }
            return candidate;
        });
        var registrations = new ServiceCollection();
        registrations.AddTestSnapshots(runtime);
        using var services = registrations.BuildServiceProvider();
        var refresher = new RefreshConfigService(services, "unconfigured-sld");
        var provider = new MutableProvider();
        await refresher.RefreshAsync(provider, NullLogger.Instance);
        provider.Revision = 2;
        var refresh = refresher.RefreshAsync(provider, NullLogger.Instance);
        await entered.Task;
        await runtime.PublishAsync([]);
        using var independent = runtime.Acquire();
        finish.SetResult();
        await Assert.ThrowsAsync<InvalidOperationException>(() => refresh);
        using (var retained = runtime.Acquire())
            Assert.Same(independent.Snapshot, retained.Snapshot);
        await refresher.RefreshAsync(provider, NullLogger.Instance);
        using var current = runtime.Acquire();
        Assert.NotSame(independent.Snapshot, current.Snapshot);
        Assert.Equal(4, builds);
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
            var captured = new List<string>();
            using var cache = new FileTileCache();
            using var snapshots = new TestRuntimeSnapshots(async (configurations, version, files, cancellationToken) =>
            {
                captured.Add(System.Text.Encoding.UTF8.GetString(files["style.sld"]));
                var store = new ConfigurationModelStore([new WmtsSourceProvider()], new EnvironmentSecretResolver());
                var model = await store.BuildAsync(configurations, cancellationToken, files);
                var snapshot = new RuntimeSnapshotBuilder().Build(model, version);
                cache.GetOrCreateVersion(snapshot);
                return snapshot;
            });
            services.AddTestSnapshots(snapshots);
            using var container = services.BuildServiceProvider();
            var refresh = new RefreshConfigService(container, directory);
            var provider = new RepeatedProvider();
            await refresh.RefreshAsync(provider, NullLogger.Instance);
            using var old = snapshots.Acquire();
            await File.WriteAllTextAsync(file, prefix + "#00ff00" + suffix);
            await refresh.RefreshAsync(provider, NullLogger.Instance);
            using var current = snapshots.Acquire();
            Assert.NotEqual(old.Snapshot.Version, current.Snapshot.Version);
            var key = new TileCacheKey("roads", null, "image/png", "EPSG:4326", "0", 0, 0, false, null);
            var oldPath = cache.GetPath(key, old.Snapshot.GetResource<TileCacheVersion>());
            var newPath = cache.GetPath(key, current.Snapshot.GetResource<TileCacheVersion>());
            Assert.NotEqual(oldPath, newPath);
            await refresh.RefreshAsync(provider, NullLogger.Instance);
            using var unchanged = snapshots.Acquire();
            Assert.Equal(current.Snapshot.Version, unchanged.Snapshot.Version);
            Assert.Equal(new[] { prefix + "#ff0000" + suffix, prefix + "#00ff00" + suffix }, captured);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task MissingCogDoesNotReplaceHealthySnapshot()
    {
        var created = new List<CogSourceProvider>();
        using var snapshots = new TestRuntimeSnapshots(async (configurations, version, cancellationToken) =>
        {
            var provider = new CogSourceProvider();
            created.Add(provider);
            var store = new ConfigurationModelStore([provider], new EnvironmentSecretResolver());
            var model = await store.BuildAsync(configurations, cancellationToken);
            return new RuntimeSnapshotBuilder().Build(model, version);
        });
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
            },
            ["layers"] = new JObject { ["missing"] = new JObject { ["source"] = "missing" } }
        };
        var error = await Assert.ThrowsAsync<ModelValidationException>(() => snapshots.PublishAsync([candidate]));
        Assert.StartsWith("sources.missing", error.Path);
        using var current = snapshots.Acquire();
        Assert.Same(old.Snapshot, current.Snapshot);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => created[1].OpenAsync(
            new FileSourceDefinition { Id = "missing" }, new SourceInfo(), null, CancellationToken.None));
    }

    [Fact]
    public async Task UnreachableDatabaseRejectsCandidateAndKeepsOldVersion()
    {
        var created = new List<PostgreSourceProvider>();
        using var snapshots = CreatePostgreSnapshots(created);
        await snapshots.PublishAsync([new JObject()]);
        using var old = snapshots.Acquire();
        var configuration = LayerConfiguration("roads");
        configuration["connectionProfiles"]["shared"]["passwordSecretRef"] = "test";
        configuration["connectionProfiles"]["shared"]["host"] = "127.0.0.1";
        configuration["connectionProfiles"]["shared"]["port"] = 1;
        configuration["connectionProfiles"]["shared"]["connectionTimeout"] = 1;
        var error = await Assert.ThrowsAsync<ModelValidationException>(() => snapshots.PublishAsync([configuration]));
        Assert.StartsWith("sources.source", error.Path);
        using var current = snapshots.Acquire();
        Assert.Same(old.Snapshot, current.Snapshot);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => created[1].OpenAsync(
            new DatabaseSourceDefinition { Id = "source" }, new SourceInfo(), null, CancellationToken.None));
    }

    [Fact]
    public async Task CancellingDatabaseHandshakeDiscardsCandidate()
    {
        var created = new List<PostgreSourceProvider>();
        using var snapshots = CreatePostgreSnapshots(created);
        await snapshots.PublishAsync([new JObject()]);
        using var old = snapshots.Acquire();
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var configuration = LayerConfiguration("roads");
            configuration["connectionProfiles"]["shared"]["passwordSecretRef"] = "test";
            configuration["connectionProfiles"]["shared"]["host"] = "127.0.0.1";
            configuration["connectionProfiles"]["shared"]["port"] = ((IPEndPoint)listener.LocalEndpoint).Port;
            using var cancellation = new CancellationTokenSource();
            var publishing = snapshots.PublishAsync([configuration], cancellation.Token);
            using var accepted = await listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(10));
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => publishing);
            using var current = snapshots.Acquire();
            Assert.Same(old.Snapshot, current.Snapshot);
            await Assert.ThrowsAsync<ObjectDisposedException>(() => created[1].OpenAsync(
                new DatabaseSourceDefinition { Id = "source" }, new SourceInfo(), null, CancellationToken.None));
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task InvalidSldDoesNotBlockHostAndFailedRefreshRetainsVersion()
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
                await invalidHost.StartAsync();
                var manager = invalidHost.Services.GetRequiredService<IRuntimeSnapshotManager>();
                var failedRefresher = invalidHost.Services.GetRequiredService<RefreshConfigService>();
                await Assert.ThrowsAnyAsync<Exception>(() => failedRefresher.RefreshAsync(
                    invalidHost.Services.GetRequiredService<IJsonStoreProvider>(), NullLogger.Instance));
                Assert.Throws<InvalidOperationException>(() => manager.Acquire());
                await invalidHost.StopAsync();
            }
            await File.WriteAllTextAsync(path,
                "<StyledLayerDescriptor><Name>valid</Name><NamedLayer><Name>roads</Name>" +
                "<UserStyle><FeatureTypeStyle><Rule><LineSymbolizer><Stroke>" +
                "<SvgParameter name='stroke'>#ff0000</SvgParameter>" +
                "</Stroke></LineSymbolizer></Rule></FeatureTypeStyle></UserStyle></NamedLayer></StyledLayerDescriptor>");
            using var host = CreateHost(directory);
            await host.StartAsync();
            var snapshots = host.Services.GetRequiredService<IRuntimeSnapshotManager>();
            var refresher = host.Services.GetRequiredService<RefreshConfigService>();
            await refresher.RefreshAsync(host.Services.GetRequiredService<IJsonStoreProvider>(), NullLogger.Instance);
            using var old = snapshots.Acquire();
            await File.WriteAllTextAsync(path, "<not-valid");
            await Assert.ThrowsAnyAsync<Exception>(() =>
                refresher.RefreshAsync(host.Services.GetRequiredService<IJsonStoreProvider>(), NullLogger.Instance));
            using var current = snapshots.Acquire();
            Assert.Equal(old.Snapshot.Version, current.Snapshot.Version);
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
            var snapshots = new TestRuntimeSnapshots(async (configurations, version, files, cancellationToken) =>
            {
                var store = new ConfigurationModelStore([new WmtsSourceProvider()], new EnvironmentSecretResolver());
                var model = await store.BuildAsync(configurations, cancellationToken, files);
                return new RuntimeSnapshotBuilder().Build(model, version);
            });
            services.AddTestSnapshots(snapshots);
            services.AddSingleton(provider => new RefreshConfigService(provider, sldDirectory));
            services.AddHostedService(provider => provider.GetRequiredService<RefreshConfigService>());
        }).Build();

    private static JObject LayerConfiguration(string table) => JObject.Parse($$"""
    {
      "connectionProfiles": { "shared": { "provider": "postgis", "host": "localhost", "database": "maps", "username": "reader" } },
      "sources": { "source": { "profile": "shared", "table": "{{table}}" } },
      "layers": { "roads": { "source": "source" } }
    }
    """);

    private static TestRuntimeSnapshots CreatePostgreSnapshots(List<PostgreSourceProvider> created) =>
        new(async (configurations, version, cancellationToken) =>
        {
            var provider = new PostgreSourceProvider();
            created.Add(provider);
            var store = new ConfigurationModelStore([provider], new FixedSecretResolver());
            var model = await store.BuildAsync(configurations, cancellationToken);
            return new RuntimeSnapshotBuilder().Build(model, version);
        });

    /// <summary>为离线测试提供模拟连接凭据。</summary>
    private sealed class FixedSecretResolver : ISecretResolver
    {
        /// <inheritdoc />
        public Task<string> ResolveAsync(string secretRef, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult("test");
        }
    }

    private sealed class RepeatedProvider : IJsonStoreProvider
    {
        public Task<List<JObject>> GetConfigurationAsync() => Task.FromResult(new List<JObject> { new() });
        public void Check() { }
    }

    private sealed class FixedConfigurationProvider(JObject document) : IJsonStoreProvider
    {
        public Task<List<JObject>> GetConfigurationAsync() => Task.FromResult(new List<JObject> { document });
        public void Check() { }
    }

    private sealed class ShapeFileProviderFactory : ISourceProviderFactory
    {
        public IReadOnlyList<ISourceProvider> Create() => [new ShapeFileSourceProvider()];
    }

    private sealed class FailingFileProvider(HashSet<string> failing) : ISourceProvider
    {
        public string ProviderId => "shapefile";
        public SourceStorageKind StorageKind => SourceStorageKind.File;
        public SourceDataKind DataKind => SourceDataKind.Vector;

        public Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (failing.Contains(definition.Id))
                throw new TaskCanceledException("Simulated source timeout.");
            return Task.FromResult(new SourceInfo { Srid = 4326, Format = "shapefile" });
        }

        public Task<ISourceReader> OpenAsync(SourceDefinition definition, SourceInfo info,
            SourceOpenContext context, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class MutableProvider : IJsonStoreProvider
    {
        public int Revision { get; set; } = 1;
        public Task<List<JObject>> GetConfigurationAsync() =>
            Task.FromResult(new List<JObject> { new() { ["revision"] = Revision } });
        public void Check() { }
    }

}
