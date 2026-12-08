using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using NetTopologySuite.Geometries;
using Newtonsoft.Json.Linq;
using ProjNet.CoordinateSystems;
using Xunit;
using ZMap.Source;
using ZMap.Source.Postgre;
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
                ["incomplete"] = new JObject { ["provider"] = typeof(MetadataOnlySource).AssemblyQualifiedName }
            }
        };
        var error = await Assert.ThrowsAsync<ArgumentException>(() => new SourceStore().RefreshAsync([configuration]));
        Assert.Contains("sources.incomplete.provider", error.Message);
        Assert.Contains("rendering capability", error.Message);
    }

    // 只实现基础 ISource，模拟被错误注册的元数据型驱动。
    private sealed class MetadataOnlySource : ISource
    {
        public MetadataOnlySource() { }
        public string Key { get; set; }
        public string Name { get; set; }
        public int Srid => 4326;
        public CoordinateSystem CoordinateSystem => null;
        public Envelope Envelope => null;
        public Task LoadAsync() => Task.CompletedTask;
        public ISource Clone() => new MetadataOnlySource();
        public void Dispose() { }
    }

    /// <summary>两个数据集引用同一个连接配置，但表与字段集合独立。</summary>
    [Fact]
    public async Task ProfileSharesConnectionAndKeepsDatasetIndependent()
    {
        var configuration = JObject.Parse("""
        {
          "connectionProfiles": {
            "shared": { "provider": "postgis", "host": "localhost", "database": "maps", "username": "reader" }
          },
          "sources": {
            "roads": { "profile": "shared", "table": "roads", "id": "id", "properties": ["name"] },
            "rivers": { "connectionProfileId": "shared", "schema": "public", "tableOrView": "rivers", "sourceSrid": 3857 }
          }
        }
        """);
        var store = new SourceStore();
        await store.RefreshAsync(new List<JObject> { configuration });
        var roads = (PostgreSource)await store.FindAsync("roads");
        var rivers = (PostgreSource)await store.FindAsync("rivers");
        Assert.Equal("shared", roads.ProfileId);
        Assert.Equal(roads.ConnectionString, rivers.ConnectionString);
        Assert.Equal("roads", roads.Table);
        Assert.Equal("public.rivers", rivers.Table);
        Assert.Equal(3857, rivers.Srid);
        var clone = (PostgreSource)roads.Clone();
        clone.Properties.Add("other");
        Assert.DoesNotContain("other", roads.Properties);
    }

    /// <summary>并行刷新时读取者只看到完整的旧版或新版数据源集合。</summary>
    [Fact]
    public async Task ConcurrentRefreshPublishesCompleteSourceSets()
    {
        var store = new SourceStore();
        JObject Configuration(string table) => JObject.Parse($$"""
        {
          "connectionProfiles": { "shared": { "provider": "postgis", "host": "localhost", "database": "maps", "username": "reader" } },
          "sources": {
            "left": { "profile": "shared", "table": "{{table}}" },
            "right": { "profile": "shared", "table": "{{table}}" }
          }
        }
        """);
        await store.RefreshAsync([Configuration("old_data")]);
        var writer = Task.Run(async () =>
        {
            for (var i = 0; i < 200; i++)
                await store.RefreshAsync([Configuration(i % 2 == 0 ? "new_data" : "old_data")]);
        });
        var reader = Task.Run(async () =>
        {
            for (var i = 0; i < 500; i++)
            {
                var sources = await store.GetAllAsync();
                Assert.Equal(2, sources.Count);
                var first = Assert.IsType<PostgreSource>(sources[0]);
                var second = Assert.IsType<PostgreSource>(sources[1]);
                Assert.Equal(first.Table, second.Table);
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
          "connectionProfiles": { "shared": { "provider": "postgis", "host": "localhost", "database": "maps", "username": "reader" } },
          "sources": { "roads": { "profile": "shared", "table": "roads", "where": "id = 1 OR 1 = 1" } }
        }
        """);
        var exception = await Assert.ThrowsAsync<ArgumentException>(() => new SourceStore().RefreshAsync([config]));
        Assert.Contains("sources.roads.where", exception.Message);
    }

    /// <summary>非法连接池配置在建立数据源之前报告 Profile 字段。</summary>
    [Fact]
    public async Task InvalidProfilePoolReportsLocation()
    {
        var config = JObject.Parse("""
        {
          "connectionProfiles": {
            "shared": {
              "provider": "postgis", "host": "localhost", "database": "maps", "username": "reader",
              "pooling": { "minPoolSize": 4, "maxPoolSize": 2 }
            }
          },
          "sources": { "roads": { "profile": "shared", "table": "roads" } }
        }
        """);
        var exception = await Assert.ThrowsAsync<ArgumentException>(() => new SourceStore().RefreshAsync([config]));
        Assert.Contains("connectionProfiles.shared.pooling", exception.Message);
    }

    /// <summary>旧图层表和坐标系覆盖只影响各自数据集，并与固定过滤组合。</summary>
    [Fact]
    public async Task LegacyLayerOverridesProduceIndependentDatasets()
    {
        var config = JObject.Parse("""
        {
          "connectionProfiles": { "shared": { "provider": "postgis", "host": "localhost", "database": "maps", "username": "reader" } },
          "sources": { "sharedSource": { "profile": "shared", "where": "active = true" } }
        }
        """);
        var sources = new SourceStore();
        await sources.RefreshAsync([config]);
        var layers = new LayerStore(null, null, sources, null);
        var first = (PostgreSource)await Restore(layers, "first",
            """{"source":"sharedSource","sourceTable":"roads","sourceSRID":4326,"definitionFilter":"id > 10"}""");
        var second = (PostgreSource)await Restore(layers, "second",
            """{"source":"sharedSource","sourceTable":"rivers","sourceSRID":3857}""");
        Assert.Equal("roads", first.Table);
        Assert.Equal(4326, first.Srid);
        Assert.Equal("active = true AND id > 10", first.Where);
        Assert.Equal("rivers", second.Table);
        Assert.Equal(3857, second.Srid);
        Assert.Equal("active = true", second.Where);
        Assert.Equal(first.ProfileId, second.ProfileId);
        Assert.Equal(first.ConnectionString, second.ConnectionString);
    }

    /// <summary>无法迁移的图层过滤及未知覆盖精确报告配置位置。</summary>
    [Fact]
    public async Task LegacyInvalidOverridesReportLocation()
    {
        var config = JObject.Parse("""
        {
          "connectionProfiles": { "shared": { "provider": "postgis", "host": "localhost", "database": "maps", "username": "reader" } },
          "sources": { "sharedSource": { "profile": "shared", "table": "roads" } }
        }
        """);
        var sources = new SourceStore();
        await sources.RefreshAsync([config]);
        var layers = new LayerStore(null, null, sources, null);
        var filterError = await Assert.ThrowsAsync<ArgumentException>(() => Restore(layers, "roads",
            """{"source":"sharedSource","definitionFilter":"id = 1 OR 1 = 1"}"""));
        Assert.Contains("layers.roads.definitionFilter", filterError.Message);
        var overrideError = await Assert.ThrowsAsync<ArgumentException>(() => Restore(layers, "roads",
            """{"source":"sharedSource","sourceUnknown":"x"}"""));
        Assert.Contains("layers.roads.sourceUnknown", overrideError.Message);
    }

    private static Task<ISource> Restore(LayerStore layers, string name, string configuration)
    {
        var method = typeof(LayerStore).GetMethod("RestoreSourceAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        return (Task<ISource>)method.Invoke(layers, [null, name, JObject.Parse(configuration)]);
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
