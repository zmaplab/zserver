using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NetTopologySuite.Geometries;
using Newtonsoft.Json.Linq;
using Xunit;
using ZMap.Infrastructure;
using ZMap.Source;
using ZMap.Source.CloudOptimizedGeoTIFF;
using ZMap.Source.ShapeFile;
using ZServer.Model;
using ZServer.Runtime;
using ZServer.Secrets;
using ZServer.Store;

namespace ZServer.Tests;

public class LocalSnapshotFileTests
{
    [Fact]
    public async Task CogReplacementKeepsOldPixelsAndReleasesFilesAfterLastClone()
    {
        var directory = Path.Combine(Path.GetTempPath(), "zserver-cog-version-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "source.tif");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "tiny-cog.tif"), path);
            using var old = new COGGeoTiffSource(path);
            await old.LoadAsync();
            using var oldClone = (COGGeoTiffSource)old.Clone();
            var oldFile = SnapshotFile(old);
            var replacement = Path.Combine(directory, "replacement.tif");
            File.Copy(path, replacement);
            SwapFirstTwoTiles(replacement);
            File.Move(replacement, path, overwrite: true);
            using var current = new COGGeoTiffSource(path);
            await current.LoadAsync();
            var newFile = SnapshotFile(current);
            Assert.NotEqual(oldFile, newFile);
            Assert.NotEqual(Utility.GetTiffPath(oldFile, "0", 0, 0).FullPath,
                Utility.GetTiffPath(newFile, "0", 0, 0).FullPath);
            var oldPixels = Assert.IsType<int[]>((await oldClone.GetImageAsync("0", 0, 0)).Data);
            var newPixels = Assert.IsType<int[]>((await current.GetImageAsync("0", 0, 0)).Data);
            Assert.Equal(200, oldPixels[0] & 0xff);
            Assert.Equal(150, (newPixels[0] >> 8) & 0xff);
            old.Dispose();
            Assert.True(File.Exists(oldFile));
            oldClone.Dispose();
            Assert.False(File.Exists(oldFile));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ShapeReplacementKeepsOriginalAttributesUntilLastClone()
    {
        var directory = Path.Combine(Path.GetTempPath(), "zserver-shape-version-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "source.shp");
            foreach (var extension in new[] { ".shp", ".shx", ".dbf", ".prj" })
                File.Copy(Path.Combine(AppContext.BaseDirectory, "shapes", "osmbuildings" + extension),
                    Path.ChangeExtension(path, extension));
            using var old = new ShapeFileSource(path);
            await old.LoadAsync();
            using var oldClone = (ShapeFileSource)old.Clone();
            var oldFile = SnapshotFile(old);
            var replacement = Path.Combine(directory, "replacement.dbf");
            File.Copy(Path.ChangeExtension(path, ".dbf"), replacement);
            RewriteHeights(replacement);
            File.Move(replacement, Path.ChangeExtension(path, ".dbf"), overwrite: true);
            using var current = new ShapeFileSource(path);
            await current.LoadAsync();
            var oldHeights = await Heights(oldClone);
            var newHeights = await Heights(current);
            Assert.NotEmpty(oldHeights);
            Assert.Equal(oldHeights.Count, newHeights.Count);
            Assert.Contains(oldHeights, value => value != "999");
            Assert.All(newHeights, value => Assert.Equal("999", value));
            old.Dispose();
            Assert.True(File.Exists(oldFile));
            oldClone.Dispose();
            Assert.False(File.Exists(oldFile));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RefreshPublishesNewVersionWhenSourceFileChangesAtSamePath()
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
            services.AddSingleton(new RuntimeSnapshots(async (configurations, version, cancellationToken) =>
            {
                var store = new ConfigurationModelStore([new ShapeFileSourceProvider()], new EnvironmentSecretResolver());
                var model = await store.BuildAsync(configurations, cancellationToken);
                return new RuntimeSnapshotBuilder().Build(model, version);
            }));
            using var container = services.BuildServiceProvider();
            var snapshots = container.GetRequiredService<RuntimeSnapshots>();
            var refresher = new RefreshConfigService(container, "unconfigured-sld");
            var provider = new FixedConfiguration(configuration);
            await refresher.RefreshAsync(provider, NullLogger.Instance);
            using var old = snapshots.Acquire();
            var replacement = Path.Combine(directory, "replacement.dbf");
            File.Copy(Path.ChangeExtension(path, ".dbf"), replacement);
            RewriteHeights(replacement);
            File.Move(replacement, Path.ChangeExtension(path, ".dbf"), overwrite: true);
            await refresher.RefreshAsync(provider, NullLogger.Instance);
            using var current = snapshots.Acquire();
            Assert.NotEqual(old.Snapshot.Version, current.Snapshot.Version);
            var oldHeights = await Heights(old.Snapshot.Model.Sources);
            var newHeights = await Heights(current.Snapshot.Model.Sources);
            Assert.NotEmpty(oldHeights);
            Assert.Equal(oldHeights.Count, newHeights.Count);
            Assert.Contains(oldHeights, value => value != "999");
            Assert.All(newHeights, value => Assert.Equal("999", value));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class FixedConfiguration(JObject configuration) : IJsonStoreProvider
    {
        public Task<List<JObject>> GetConfigurationAsync() => Task.FromResult(new List<JObject> { configuration });
        public void Check() { }
    }

    private static string SnapshotFile(object source)
    {
        var state = source.GetType().GetField("_snapshot", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(source)!;
        return ((SnapshotFileSet)state.GetType().GetField("Files")!.GetValue(state)!).File;
    }

    private static async Task<List<string>> Heights(ShapeFileSource source)
    {
        var values = new List<string>();
        await foreach (var feature in source.GetFeaturesAsync(new Envelope(-1e12, 1e12, -1e12, 1e12), null))
            values.Add(Convert.ToString(feature.GetAttributes()["height"]));
        return values;
    }

    private static async Task<List<string>> Heights(SourceCatalog catalog)
    {
        var source = catalog.Sources["buildings"];
        var info = catalog.SourceInfos["buildings"];
        await using var reader = Assert.IsAssignableFrom<IVectorReader>(
            await catalog.GetProvider(source).OpenAsync(source, info, catalog.CreateOpenContext("buildings"),
                CancellationToken.None));
        var values = new List<string>();
        await foreach (var feature in reader.QueryAsync(
                           new VectorReadRequest(info.Extent.Value, null, [], null, null, null), CancellationToken.None))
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
