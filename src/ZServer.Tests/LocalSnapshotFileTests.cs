using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NetTopologySuite.Geometries;
using Newtonsoft.Json.Linq;
using Xunit;
using ZMap.Engine.Runtime;
using ZMap.Infrastructure;
using ZMap.Model;
using ZMap.Runtime;
using ZMap.Source;
using ZMap.Source.CloudOptimizedGeoTIFF;
using ZMap.Source.ShapeFile;
using ZMap.Configuration;
using ZServer.Secrets;
using ZServer.Store;

namespace ZServer.Tests;

/// <summary>验证本地文件数据源直接读取原文件、不复制私有快照，并保持文件变更刷新语义。</summary>
public class LocalSnapshotFileTests
{
    /// <summary>COG 直接使用原文件路径，文件内容变化后缓存标识随文件元数据更新。</summary>
    [Fact]
    public async Task CogUsesOriginalFileAndUpdatesCacheIdentityWhenFileChanges()
    {
        var directory = Path.Combine(Path.GetTempPath(), "zserver-cog-direct-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var cacheDirectories = new List<string>();
        try
        {
            var path = Path.Combine(directory, "source.tif");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "tiny-cog.tif"), path);
            using var old = new COGGeoTiffSource(path);
            await old.LoadAsync();
            using var oldClone = old.Clone();
            var oldSnapshotFile = SnapshotFile(old);
            Assert.Equal(Path.GetFullPath(path), oldSnapshotFile);
            var oldCacheIdentity = SnapshotCacheIdentity(old);

            var replacement = Path.Combine(directory, "replacement.tif");
            File.Copy(path, replacement);
            SwapFirstTwoTiles(replacement);
            File.Move(replacement, path, overwrite: true);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(2));
            using var current = new COGGeoTiffSource(path);
            await current.LoadAsync();
            Assert.Equal(Path.GetFullPath(path), SnapshotFile(current));
            var newCacheIdentity = SnapshotCacheIdentity(current);
            Assert.NotEqual(oldCacheIdentity, newCacheIdentity);
            cacheDirectories.Add(Path.GetDirectoryName(
                Utility.GetTiffPath(path, "0", 0, 0, oldCacheIdentity).FullPath)!);
            cacheDirectories.Add(Path.GetDirectoryName(
                Utility.GetTiffPath(path, "0", 0, 0, newCacheIdentity).FullPath)!);

            var oldPixels = Assert.IsType<int[]>((await oldClone.GetImageAsync("0", 0, 0)).Data);
            var newPixels = Assert.IsType<int[]>((await current.GetImageAsync("0", 0, 0)).Data);
            Assert.Equal(200, oldPixels[0] & 0xff);
            Assert.Equal(150, (newPixels[0] >> 8) & 0xff);
            old.Dispose();
            oldClone.Dispose();
            current.Dispose();
            Assert.True(File.Exists(path));
            Assert.DoesNotContain("zserver-snapshot-", oldSnapshotFile, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, true);
            foreach (var cacheDirectory in cacheDirectories)
            {
                if (!Directory.Exists(cacheDirectory)) continue;
                try { Directory.Delete(cacheDirectory, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
    }

    /// <summary>ShapeFile 直接使用原文件路径；替换数据文件后刷新仍发布新快照并读取新属性。</summary>
    [Fact]
    public async Task ShapeUsesOriginalFileAndRefreshPublishesNewVersion()
    {
        var directory = Path.Combine(Directory.GetCurrentDirectory(), "zserver-refresh-shape-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "source.shp");
            foreach (var extension in new[] { ".shp", ".shx", ".dbf", ".prj" })
                File.Copy(Path.Combine(AppContext.BaseDirectory, "shapes", "osmbuildings" + extension),
                    Path.ChangeExtension(path, extension));
            var configuration = new JObject
            {
                ["sourceSecurity"] = new JObject { ["allowedFileRoots"] = new JArray(directory) },
                ["sources"] = new JObject
                {
                    ["buildings"] = new JObject
                    {
                        ["provider"] = "ZMap.Source.ShapeFile.ShapeFileSource, ZMap.Source.ShapeFile",
                        ["file"] = path
                    }
                },
                ["layers"] = new JObject { ["buildings"] = new JObject { ["source"] = "buildings" } }
            };
            var services = new ServiceCollection();
            services.AddSingleton<ISourceProviderFactory, ShapeFileProviderFactory>();
            using var snapshots = new TestRuntimeSnapshots(async (configurations, version, cancellationToken) =>
            {
                var store = new ConfigurationModelStore([new ShapeFileSourceProvider()], new EnvironmentSecretResolver());
                var model = await store.BuildAsync(configurations, cancellationToken);
                return new RuntimeSnapshotBuilder().Build(model, version);
            });
            services.AddTestSnapshots(snapshots);
            using var container = services.BuildServiceProvider();
            var refresher = new RefreshConfigService(container, "unconfigured-sld");
            var provider = new FixedConfiguration(configuration);
            await refresher.RefreshAsync(provider, NullLogger.Instance);
            using var old = snapshots.Acquire();
            var prototypes = (System.Collections.IDictionary)typeof(ShapeFileSourceProvider)
                .GetField("_prototypes", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(old.Snapshot.Layers["buildings"].SourceProvider)!;
            var oldSource = (ShapeFileSource)prototypes["buildings"]!;
            Assert.Equal(Path.GetFullPath(path), SnapshotFile(oldSource));
            Assert.True(File.Exists(SnapshotFile(oldSource)));

            var replacement = Path.Combine(directory, "replacement.dbf");
            File.Copy(Path.ChangeExtension(path, ".dbf"), replacement);
            RewriteHeights(replacement);
            File.Move(replacement, Path.ChangeExtension(path, ".dbf"), overwrite: true);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(2));
            await refresher.RefreshAsync(provider, NullLogger.Instance);
            using var current = snapshots.Acquire();
            Assert.NotEqual(old.Snapshot.Version, current.Snapshot.Version);
            var newHeights = await Heights(current.Snapshot.Layers["buildings"]);
            Assert.NotEmpty(newHeights);
            Assert.All(newHeights, value => Assert.Equal("999", value));
            Assert.True(File.Exists(path));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private sealed class ShapeFileProviderFactory : ISourceProviderFactory
    {
        public IReadOnlyList<ISourceProvider> Create() => [new ShapeFileSourceProvider()];
    }

    private sealed class FixedConfiguration(JObject configuration) : IJsonStoreProvider
    {
        public Task<List<JObject>> GetConfigurationAsync() => Task.FromResult(new List<JObject> { configuration });
        public void Check() { }
    }

    private static string SnapshotFile(object source)
    {
        var state = source.GetType().GetField("_snapshot", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(source)!;
        return (string)state.GetType().GetField("File")!.GetValue(state)!;
    }

    private static string SnapshotCacheIdentity(object source)
    {
        var state = source.GetType().GetField("_snapshot", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(source)!;
        return (string)state.GetType().GetField("CacheIdentity")!.GetValue(state)!;
    }

    private static async Task<List<string>> Heights(RuntimeLayer layer)
    {
        var source = layer.SourceBinding;
        await using var reader = Assert.IsAssignableFrom<IVectorReader>(
            await source.Provider.OpenAsync(source.Definition, source.Info, source.OpenContext,
                CancellationToken.None));
        var values = new List<string>();
        await foreach (var feature in reader.QueryAsync(
                           new VectorReadRequest(source.Info.Extent.Value, null, [], null, null, null),
                           CancellationToken.None))
        {
            values.Add(Convert.ToString(feature.GetAttributes()["height"]));
        }
        return values;
    }

    private static void RewriteHeights(string path)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.ReadWrite);
        using var reader = new BinaryReader(stream);
        stream.Position = 4;
        var count = reader.ReadInt32();
        var headerLength = reader.ReadUInt16();
        var recordLength = reader.ReadUInt16();
        for (var i = 0; i < count; i++)
        {
            stream.Position = headerLength + i * recordLength + 1;
            stream.Write("999"u8);
        }
    }

    private static void SwapFirstTwoTiles(string path)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.ReadWrite);
        using var reader = new BinaryReader(stream);
        using var writer = new BinaryWriter(stream);
        stream.Position = 4;
        var ifd = reader.ReadUInt32();
        stream.Position = ifd;
        var count = reader.ReadUInt16();
        var arrays = new List<uint>();
        for (var i = 0; i < count; i++)
        {
            var tag = reader.ReadUInt16();
            reader.ReadUInt16();
            reader.ReadUInt32();
            var offset = reader.ReadUInt32();
            if (tag is 324 or 325) arrays.Add(offset);
        }
        Assert.Equal(2, arrays.Count);
        foreach (var offset in arrays)
        {
            stream.Position = offset;
            var first = reader.ReadUInt32();
            var second = reader.ReadUInt32();
            stream.Position = offset;
            writer.Write(second);
            writer.Write(first);
        }
    }
}
