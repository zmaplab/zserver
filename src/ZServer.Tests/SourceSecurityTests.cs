using System;
using System.Collections.Immutable;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;
using ZMap.Model;
using ZMap.Source;
using ZMap.Source.Postgre;
using ZServer.Model;
using ZServer.Runtime;
using ZServer.Secrets;
using ZServer.Store;

namespace ZServer.Tests;

/// <summary>验证数据源配置的物理连接共享、隔离与文件边界。</summary>
public class SourceSecurityTests
{
    /// <summary>仅提供元数据而不能提供矢量、栅格或瓦片的驱动不能发布。</summary>
    [Fact]
    public async Task SourceWithoutRenderingCapabilityIsRejected()
    {
        var configuration = new JObject
        {
            ["sources"] = new JObject
            {
                ["incomplete"] = new JObject { ["provider"] = "unknown-metadata-provider" }
            }
        };
        var store = new SourceCatalogStore([new SimulatedPostgreProvider()], new FixedSecretResolver());
        var error = await Assert.ThrowsAsync<ModelValidationException>(() => store.BuildAsync([configuration]));
        Assert.Equal("sources.incomplete.provider", error.Path);
    }

    /// <summary>两个数据集引用同一个连接配置，但表与字段集合独立。</summary>
    [Fact]
    public async Task ProfileSharesConnectionAndKeepsDatasetIndependent()
    {
        var configuration = JObject.Parse("""
        {
          "connectionProfiles": {
            "shared": { "provider": "postgis", "host": "localhost", "database": "maps", "username": "reader", "passwordSecretRef": "test" }
          },
          "sources": {
            "roads": { "profile": "shared", "table": "roads", "id": "id", "properties": ["name"] },
            "rivers": { "connectionProfileId": "shared", "schema": "public", "tableOrView": "rivers", "sourceSrid": 3857 }
          }
        }
        """);
        var store = new SourceCatalogStore([new SimulatedPostgreProvider()], new FixedSecretResolver());
        using var catalog = await store.BuildAsync([configuration]);
        var roads = Assert.IsType<DatabaseSourceDefinition>(catalog.Sources["roads"]);
        var rivers = Assert.IsType<DatabaseSourceDefinition>(catalog.Sources["rivers"]);
        Assert.Equal("shared", roads.ConnectionProfileId);
        Assert.Same(catalog.ResolveConnection("roads"), catalog.ResolveConnection("rivers"));
        Assert.Equal("roads", roads.TableOrView);
        Assert.Equal("public", rivers.Schema);
        Assert.Equal("rivers", rivers.TableOrView);
        Assert.Equal(3857, catalog.SourceInfos["rivers"].Srid);
        var changed = roads.Properties.Add("other");
        Assert.Contains("other", changed);
        Assert.DoesNotContain("other", roads.Properties);
    }

    /// <summary>并行刷新时读取者只看到完整的旧版或新版数据源集合。</summary>
    [Fact]
    public async Task ConcurrentRefreshPublishesCompleteSourceSets()
    {
        JObject Configuration(string table) => JObject.Parse($$"""
        {
          "connectionProfiles": { "shared": { "provider": "postgis", "host": "localhost", "database": "maps", "username": "reader", "passwordSecretRef": "test" } },
          "sources": {
            "left": { "profile": "shared", "table": "{{table}}" },
            "right": { "profile": "shared", "table": "{{table}}" }
          },
          "layers": { "left": { "source": "left" }, "right": { "source": "right" } }
        }
        """);
        using var snapshots = new RuntimeSnapshots(async (configurations, version, cancellationToken) =>
        {
            var store = new ConfigurationModelStore([new SimulatedPostgreProvider()], new FixedSecretResolver());
            var model = await store.BuildAsync(configurations, cancellationToken);
            return new RuntimeSnapshotBuilder().Build(model, version);
        });
        await snapshots.PublishAsync([Configuration("old_data")]);
        var writer = Task.Run(async () =>
        {
            for (var i = 0; i < 200; i++)
                await snapshots.PublishAsync([Configuration(i % 2 == 0 ? "new_data" : "old_data")]);
        });
        var reader = Task.Run(() =>
        {
            for (var i = 0; i < 500; i++)
            {
                using var lease = snapshots.Acquire();
                var sources = lease.Snapshot.Model.Sources.Sources;
                Assert.Equal(2, sources.Count);
                var first = Assert.IsType<DatabaseSourceDefinition>(sources["left"]);
                var second = Assert.IsType<DatabaseSourceDefinition>(sources["right"]);
                Assert.Equal(first.TableOrView, second.TableOrView);
            }
        });
        await Task.WhenAll(writer, reader);
    }

    /// <summary>无法安全解析的旧固定 SQL 在配置加载时报告其字段位置。</summary>
    [Fact]
    public async Task InvalidFixedFilterReportsField()
    {
        var config = JObject.Parse("""
        {
          "connectionProfiles": { "shared": { "provider": "postgis", "host": "localhost", "database": "maps", "username": "reader", "passwordSecretRef": "test" } },
          "sources": { "roads": { "profile": "shared", "table": "roads", "where": "id = 1 OR 1 = 1" } }
        }
        """);
        var store = new SourceCatalogStore([new SimulatedPostgreProvider()], new FixedSecretResolver());
        var exception = await Assert.ThrowsAsync<ModelValidationException>(() => store.BuildAsync([config]));
        Assert.Equal("sources.roads.where", exception.Path);
    }

    /// <summary>非法连接池配置在建立数据源之前报告 Profile 字段。</summary>
    [Fact]
    public async Task InvalidProfilePoolReportsLocation()
    {
        var config = JObject.Parse("""
        {
          "connectionProfiles": {
            "shared": {
              "provider": "postgis", "host": "localhost", "database": "maps", "username": "reader", "passwordSecretRef": "test",
              "pooling": { "minPoolSize": 4, "maxPoolSize": 2 }
            }
          },
          "sources": { "roads": { "profile": "shared", "table": "roads" } }
        }
        """);
        var store = new SourceCatalogStore([new SimulatedPostgreProvider()], new FixedSecretResolver());
        var exception = await Assert.ThrowsAsync<ModelValidationException>(() => store.BuildAsync([config]));
        Assert.Equal("connectionProfiles.shared.pooling", exception.Path);
    }

    /// <summary>旧图层表和坐标系覆盖只影响各自数据集，并与固定过滤组合。</summary>
    [Fact]
    public async Task LegacyLayerOverridesProduceIndependentDatasets()
    {
        var config = JObject.Parse("""
        {
          "connectionProfiles": { "shared": { "provider": "postgis", "host": "localhost", "database": "maps", "username": "reader", "passwordSecretRef": "test" } },
          "sources": { "sharedSource": { "profile": "shared" } },
          "layers": {
            "first": { "source":"sharedSource", "sourceTable":"roads", "sourceSRID":4326, "sourceWhere":"active = true", "definitionFilter":"id > 10" },
            "second": { "source":"sharedSource", "sourceTable":"rivers", "sourceSRID":3857, "sourceWhere":"active = true" }
          }
        }
        """);
        var model = await new ConfigurationModelStore([new SimulatedPostgreProvider()], new FixedSecretResolver())
            .BuildAsync([config]);
        using var sources = model.Sources;
        var firstLayer = model.Layers["first"];
        var secondLayer = model.Layers["second"];
        var first = Assert.IsType<DatabaseSourceDefinition>(sources.Sources[firstLayer.DataBinding.SourceId]);
        var second = Assert.IsType<DatabaseSourceDefinition>(sources.Sources[secondLayer.DataBinding.SourceId]);
        Assert.Equal("roads", first.TableOrView);
        Assert.Equal(4326, first.SourceSrid);
        Assert.Equal("active = true AND id > 10", firstLayer.DataBinding.LegacyFixedFilter);
        Assert.Equal("rivers", second.TableOrView);
        Assert.Equal(3857, second.SourceSrid);
        Assert.Equal("active = true", secondLayer.DataBinding.LegacyFixedFilter);
        Assert.Same(sources.ResolveConnection(first.Id), sources.ResolveConnection(second.Id));
    }

    /// <summary>无法迁移的图层过滤及未知覆盖精确报告配置位置。</summary>
    [Fact]
    public async Task LegacyInvalidOverridesReportLocation()
    {
        var config = JObject.Parse("""
        {
          "connectionProfiles": { "shared": { "provider": "postgis", "host": "localhost", "database": "maps", "username": "reader", "passwordSecretRef": "test" } },
          "sources": { "sharedSource": { "profile": "shared", "table": "roads" } },
          "layers": { "roads": { "source":"sharedSource", "definitionFilter":"id = 1 OR 1 = 1" } }
        }
        """);
        var filterError = await Assert.ThrowsAsync<ModelValidationException>(() =>
            new ConfigurationModelStore([new SimulatedPostgreProvider()], new FixedSecretResolver()).BuildAsync([config]));
        Assert.Equal("layers.roads.definitionFilter", filterError.Path);
        config["layers"]["roads"] = JObject.Parse("""{"source":"sharedSource","sourceUnknown":"x"}""");
        var overrideError = await Assert.ThrowsAsync<ModelValidationException>(() =>
            new ConfigurationModelStore([new SimulatedPostgreProvider()], new FixedSecretResolver()).BuildAsync([config]));
        Assert.Equal("layers.roads.sourceUnknown", overrideError.Path);
    }

    /// <summary>在离线测试中返回固定密钥，避免访问真实环境。</summary>
    private sealed class FixedSecretResolver : ISecretResolver
    {
        /// <inheritdoc />
        public Task<string> ResolveAsync(string secretRef, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult("test");
        }
    }

    /// <summary>离线发现受控字段并复用生产 PostGIS 固定过滤校验。</summary>
    private sealed class SimulatedPostgreProvider : ISourceProvider, IDisposable
    {
        private readonly PostgreSourceProvider _validator = new();
        /// <inheritdoc />
        public string ProviderId => "postgis";
        /// <inheritdoc />
        public SourceDataKind DataKind => SourceDataKind.Vector;
        /// <inheritdoc />
        public bool SupportsSourceProperties => true;
        /// <inheritdoc />
        public bool SupportsLegacyFixedFilter => true;
        /// <inheritdoc />
        public void ValidateLegacyFixedFilter(string filter, SourceInfo info) =>
            _validator.ValidateLegacyFixedFilter(filter, info);
        /// <inheritdoc />
        public Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var source = (DatabaseSourceDefinition)definition;
            return Task.FromResult(new SourceInfo
            {
                Format = "postgis",
                Srid = source.SourceSrid ?? 4326,
                Fields = ImmutableArray.Create(
                    new SourceField { Name = "id", Type = "int4", Readable = true },
                    new SourceField { Name = "name", Type = "text", Readable = true },
                    new SourceField { Name = "active", Type = "bool", Readable = true })
            });
        }
        /// <inheritdoc />
        public Task<ISourceReader> OpenAsync(SourceDefinition definition, SourceInfo info, SourceOpenContext context,
            CancellationToken cancellationToken) => throw new NotSupportedException();
        /// <inheritdoc />
        public void Dispose() => _validator.Dispose();
    }

    /// <summary>目录穿越与目录内指向外部的符号链接均被拒绝。</summary>
    [Fact]
    public void FilePolicyRejectsTraversalAndSymbolicLinks()
    {
        var temp = OperatingSystem.IsMacOS() && Path.GetTempPath().StartsWith("/var/", StringComparison.Ordinal)
            ? "/private" + Path.GetTempPath() : Path.GetTempPath();
        var sandbox = Path.Combine(temp, "zserver-policy-" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(sandbox, "root");
        var outside = Path.Combine(sandbox, "outside");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(outside);
        try
        {
            var policy = new SourceFilePolicy([root]);
            Assert.Equal(Path.Combine(root, "map.tif"), policy.Validate(Path.Combine(root, "map.tif")));
            Assert.Throws<ArgumentException>(() => policy.Validate(Path.Combine(root, "..", "outside", "map.tif")));
            var link = Path.Combine(root, "link");
            Directory.CreateSymbolicLink(link, outside);
            Assert.Throws<ArgumentException>(() => policy.Validate(Path.Combine(link, "map.tif")));
            var linkedAncestor = Path.Combine(sandbox, "ancestor");
            Directory.CreateSymbolicLink(linkedAncestor, root);
            var linkedPolicy = new SourceFilePolicy([Path.Combine(linkedAncestor, "nested")]);
            Assert.Throws<ArgumentException>(() => linkedPolicy.Validate(Path.Combine(linkedAncestor, "nested", "map.tif")));
        }
        finally
        {
            Directory.Delete(sandbox, true);
        }
    }

}
