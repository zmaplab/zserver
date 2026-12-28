using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using NetTopologySuite.Geometries;
using Newtonsoft.Json.Linq;
using Xunit;
using ZMap.Model;
using ZMap.Source;
using ZMap.Source.CloudOptimizedGeoTIFF;
using ZMap.Source.ShapeFile;
using ZServer.Secrets;
using ZMap.Configuration.Stores;

namespace ZServer.Tests;

/// <summary>
/// 验证 V2 Provider 的元数据发现、读取、取消、并发隔离与文件策略。
/// </summary>
public class SourceReaderTests
{
    /// <summary>从微型 COG 发现元数据并按矩阵行列读取瓦片。</summary>
    [Fact]
    public async Task ReadsCogMetadataAndTile()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "fixtures");
        var file = Path.Combine(root, "tiny-cog.tif");
        using var provider = new CogSourceProvider();
        var store = new SourceCatalogStore([provider], new EnvironmentSecretResolver());
        using var catalog = await store.BuildAsync([FileConfig("tiny", file, "cog", root)]);

        var info = catalog.SourceInfos["tiny"];
        Assert.Equal(3857, info.Srid);
        Assert.NotNull(info.Extent);
        Assert.Equal("cog", info.Format);
        Assert.True(info.Bands > 0);

        var source = catalog.Sources["tiny"];
        var reader = await catalog.GetProvider(source)
            .OpenAsync(source, info, catalog.CreateOpenContext("tiny"), CancellationToken.None);
        var tileReader = Assert.IsAssignableFrom<ITileReader>(reader);
        var image = await tileReader.ReadAsync(new TileReadRequest("0", "0", 0, 0, "png"), CancellationToken.None);
        Assert.NotNull(image);
        Assert.False(image.IsEmpty);

        // 已打开 Reader 持有旧文件快照，原型替换及 Provider 释放不能使其失效。
        await provider.DiscoverAsync(source, catalog.CreateOpenContext("tiny"), CancellationToken.None);
        provider.Dispose();
        var retained = await tileReader.ReadAsync(new TileReadRequest("0", "0", 0, 0, "png"), CancellationToken.None);
        Assert.False(retained.IsEmpty);
        await reader.DisposeAsync();
        await reader.DisposeAsync();
    }

    /// <summary>从 ShapeFile 发现字段、几何类型与范围，并允许并发读取。</summary>
    [Fact]
    public async Task ReadsShapeFileMetadataAndConcurrentFeatures()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "shapes");
        var file = Path.Combine(root, "osmbuildings.shp");
        using var provider = new ShapeFileSourceProvider();
        var store = new SourceCatalogStore([provider], new EnvironmentSecretResolver());
        using var catalog = await store.BuildAsync([FileConfig("osm", file, "shapefile", root)]);

        var info = catalog.SourceInfos["osm"];
        Assert.True(info.Srid > 0);
        Assert.NotNull(info.Extent);
        Assert.NotEmpty(info.Fields);
        Assert.NotNull(info.GeometryType);
        Assert.Equal("shapefile", info.Format);

        var source = catalog.Sources["osm"];
        var extent = info.Extent.Value;
        await using var first = Assert.IsAssignableFrom<IVectorReader>(
            await catalog.GetProvider(source)
                .OpenAsync(source, info, catalog.CreateOpenContext("osm"), CancellationToken.None));
        await using var second = Assert.IsAssignableFrom<IVectorReader>(
            await catalog.GetProvider(source)
                .OpenAsync(source, info, catalog.CreateOpenContext("osm"), CancellationToken.None));

        var counts = await Task.WhenAll(CountAsync(first, extent), CountAsync(second, extent));
        Assert.True(counts[0] > 0);
        Assert.Equal(counts[0], counts[1]);
        Assert.NotSame(first, second);
        await first.DisposeAsync();
        await provider.DiscoverAsync(source, catalog.CreateOpenContext("osm"), CancellationToken.None);
        provider.Dispose();
        Assert.Equal(counts[1], await CountAsync(second, extent));
    }

    /// <summary>ShapeFile Reader 拒绝未校验的请求过滤。</summary>
    [Fact]
    public async Task ShapeFileReaderRejectsRequestFilter()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "shapes");
        var file = Path.Combine(root, "osmbuildings.shp");
        using var provider = new ShapeFileSourceProvider();
        var store = new SourceCatalogStore([provider], new EnvironmentSecretResolver());
        using var catalog = await store.BuildAsync([FileConfig("osm", file, "shapefile", root)]);
        var source = catalog.Sources["osm"];
        var info = catalog.SourceInfos["osm"];
        await using var reader = Assert.IsAssignableFrom<IVectorReader>(
            await catalog.GetProvider(source)
                .OpenAsync(source, info, catalog.CreateOpenContext("osm"), CancellationToken.None));

        await Assert.ThrowsAsync<NotSupportedException>(async () =>
        {
            await foreach (var _ in reader.QueryAsync(
                               new VectorReadRequest(info.Extent.Value, "1=1", [], null, null, null),
                               CancellationToken.None))
            {
            }
        });
    }

    /// <summary>已取消的读取请求立即失败。</summary>
    [Fact]
    public async Task CanceledQueryThrows()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "shapes");
        var file = Path.Combine(root, "osmbuildings.shp");
        using var provider = new ShapeFileSourceProvider();
        var store = new SourceCatalogStore([provider], new EnvironmentSecretResolver());
        using var catalog = await store.BuildAsync([FileConfig("osm", file, "shapefile", root)]);
        var source = catalog.Sources["osm"];
        var info = catalog.SourceInfos["osm"];
        await using var reader = Assert.IsAssignableFrom<IVectorReader>(
            await catalog.GetProvider(source)
                .OpenAsync(source, info, catalog.CreateOpenContext("osm"), CancellationToken.None));

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in reader.QueryAsync(
                               new VectorReadRequest(info.Extent.Value, null, [], null, null, null),
                               cancellation.Token))
            {
            }
        });
    }

    /// <summary>文件数据源不能越过 sourceSecurity 允许根目录。</summary>
    [Fact]
    public async Task RejectsFileOutsideAllowedRoots()
    {
        var shapeRoot = Path.Combine(AppContext.BaseDirectory, "shapes");
        var file = Path.Combine(shapeRoot, "osmbuildings.shp");
        using var provider = new ShapeFileSourceProvider();
        var store = new SourceCatalogStore([provider], new EnvironmentSecretResolver());
        var exception = await Assert.ThrowsAsync<ModelValidationException>(() => store.BuildAsync([
            FileConfig("osm", file, "shapefile", Path.Combine(AppContext.BaseDirectory, "fixtures"))
        ]));
        Assert.Equal("sources.osm", exception.Path);
    }

    /// <summary>配置显式 sourceSRID 时覆盖 .prj 推断结果，并允许非规范 .prj 正常读取要素。</summary>
    [Fact]
    public async Task ConfiguredSridOverridesNonAuthoritativeShapeFileProjection()
    {
        var temp = OperatingSystem.IsMacOS() && Path.GetTempPath().StartsWith("/var/", StringComparison.Ordinal)
            ? "/private" + Path.GetTempPath() : Path.GetTempPath();
        var root = Path.Combine(temp, "zserver-shapefile-srid-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var fixture = Path.Combine(AppContext.BaseDirectory, "shapes");
            var file = Path.Combine(root, "buildings.shp");
            foreach (var extension in new[] { ".shp", ".shx", ".dbf" })
            {
                File.Copy(Path.Combine(fixture, "osmbuildings" + extension),
                    Path.Combine(root, "buildings" + extension));
            }

            // 不带 AUTHORITY 的 .prj 解析结果为 -1，必须由配置 sourceSRID 覆盖。
            File.WriteAllText(Path.Combine(root, "buildings.prj"),
                "GEOGCS[\"GCS_WGS_1984\",DATUM[\"D_WGS_1984\",SPHEROID[\"WGS_1984\",6378137.0,298.257223563]]," +
                "PRIMEM[\"Greenwich\",0.0],UNIT[\"Degree\",0.0174532925199433]]");

            using var provider = new ShapeFileSourceProvider();
            var store = new SourceCatalogStore([provider], new EnvironmentSecretResolver());
            using var catalog = await store.BuildAsync([
                FileConfig("buildings", file, "shapefile", root, sourceSrid: 4326)
            ]);

            var info = catalog.SourceInfos["buildings"];
            Assert.Equal(4326, info.Srid);
            var source = catalog.Sources["buildings"];
            await using var reader = Assert.IsAssignableFrom<IVectorReader>(
                await catalog.GetProvider(source)
                    .OpenAsync(source, info, catalog.CreateOpenContext("buildings"), CancellationToken.None));
            Assert.True(await CountAsync(reader, info.Extent.Value) > 0);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>配置 sourceSRID 与 .prj 不一致时以配置为准，不判定为源错误。</summary>
    [Fact]
    public async Task ConfiguredSridOverridesConflictingShapeFileProjection()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "shapes");
        var file = Path.Combine(root, "osmbuildings.shp");
        using var provider = new ShapeFileSourceProvider();
        var store = new SourceCatalogStore([provider], new EnvironmentSecretResolver());
        using var catalog = await store.BuildAsync([
            FileConfig("osm", file, "shapefile", root, sourceSrid: 3857)
        ]);

        Assert.Equal(3857, catalog.SourceInfos["osm"].Srid);
    }

    /// <summary>同一 ShapeFile 快照在克隆间共享几何有效性缓存，后续请求不重复新增校验项。</summary>
    [Fact]
    public async Task ShapeFileValidityCacheIsSharedAcrossClonesAndReused()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "shapes", "osmbuildings.shp");
        using var source = new ShapeFileSource(file);
        await source.LoadAsync();
        using var clone = (ShapeFileSource)source.Clone();
        var extent = new Envelope(-1e12, 1e12, -1e12, 1e12);

        var first = await CountSourceFeaturesAsync(source, extent);
        Assert.True(first > 0);
        var snapshot = typeof(ShapeFileSource)
            .GetField("_snapshot", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(source)!;
        var cache = snapshot.GetType()
            .GetField("GeometryValidity", BindingFlags.Instance | BindingFlags.Public)!.GetValue(snapshot)!;
        var countProperty = cache.GetType().GetProperty("Count")!;
        var cachedAfterFirst = (int)countProperty.GetValue(cache)!;
        Assert.True(cachedAfterFirst >= first);

        var second = await CountSourceFeaturesAsync(clone, extent);
        Assert.Equal(first, second);
        Assert.Equal(cachedAfterFirst, (int)countProperty.GetValue(cache)!);
    }

    private static async Task<int> CountSourceFeaturesAsync(ShapeFileSource source, Envelope extent)
    {
        var count = 0;
        await foreach (var _ in source.GetFeaturesAsync(extent, null))
        {
            count++;
        }

        return count;
    }

    private static async Task<int> CountAsync(IVectorReader reader, ModelExtent extent)
    {
        var count = 0;
        await foreach (var _ in reader.QueryAsync(
                           new VectorReadRequest(extent, null, [], null, null, null),
                           CancellationToken.None))
        {
            count++;
        }

        return count;
    }

    private static JObject FileConfig(string id, string file, string format, string root, int? sourceSrid = null)
    {
        var source = new JObject
        {
            ["provider"] = format,
            ["file"] = file,
            ["format"] = format
        };
        if (sourceSrid.HasValue)
        {
            source["sourceSrid"] = sourceSrid.Value;
        }

        return new JObject
        {
            ["sourceSecurity"] = new JObject
            {
                ["allowedFileRoots"] = new JArray(root)
            },
            ["sources"] = new JObject
            {
                [id] = source
            }
        };
    }
}
