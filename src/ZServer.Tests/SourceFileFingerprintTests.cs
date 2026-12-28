using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;
using ZMap.Model;
using ZMap.Source;
using ZMap.Source.CloudOptimizedGeoTIFF;
using ZMap.Source.ShapeFile;

namespace ZServer.Tests;

/// <summary>验证新旧数据源配置的本地文件变化会改变刷新指纹。</summary>
public class SourceFileFingerprintTests
{
    /// <summary>替换主文件或已存在的附属文件时，文件内容而非时间戳决定指纹。</summary>
    [Theory]
    [InlineData("cog", "provider", "uri", null)]
    [InlineData("shapefile", "type", "file", ".dbf")]
    [InlineData("gdal", "provider", "uri", ".tif.aux.xml")]
    public async Task FingerprintTracksConfiguredFileAndSidecars(string provider, string providerField,
        string pathField, string sidecar)
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "zserver-fingerprint-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var file = Path.Combine(directory, provider == "shapefile" ? "map.shp" : "map.tif");
            var sidecarPath = sidecar == null ? null :
                sidecar.StartsWith(".tif", StringComparison.Ordinal)
                    ? file + sidecar[".tif".Length..]
                    : Path.ChangeExtension(file, sidecar);
            await File.WriteAllTextAsync(file, "first");
            if (sidecarPath != null) await File.WriteAllTextAsync(sidecarPath, "before");
            var documents = new List<JObject>
            {
                new()
                {
                    ["sourceSecurity"] = new JObject { ["allowedFileRoots"] = new JArray(directory) },
                    ["sources"] = new JObject
                    {
                        ["map"] = new JObject { [providerField] = provider, [pathField] = file }
                    },
                    ["layers"] = new JObject
                    {
                        ["map"] = new JObject { ["source"] = "map" }
                    }
                }
            };

            var original = await Fingerprint(documents);
            await File.WriteAllTextAsync(file, "other");
            var changed = await Fingerprint(documents);
            Assert.NotEqual(original, changed);
            if (sidecarPath != null)
            {
                await File.WriteAllTextAsync(sidecarPath, "after!");
                Assert.NotEqual(changed, await Fingerprint(documents));
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>未被图层引用的数据源文件变化不触发刷新指纹变化。</summary>
    [Fact]
    public async Task UnreferencedSourceChangesDoNotAffectFingerprint()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "zserver-unreferenced-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var referenced = Path.Combine(directory, "referenced.tif");
            var orphan = Path.Combine(directory, "orphan.tif");
            await File.WriteAllTextAsync(referenced, "first");
            await File.WriteAllTextAsync(orphan, "before");
            var documents = new List<JObject>
            {
                new()
                {
                    ["sourceSecurity"] = new JObject { ["allowedFileRoots"] = new JArray(directory) },
                    ["sources"] = new JObject
                    {
                        ["map"] = new JObject { ["provider"] = "cog", ["file"] = referenced },
                        ["orphan"] = new JObject { ["provider"] = "cog", ["file"] = orphan }
                    },
                    ["layers"] = new JObject
                    {
                        ["map"] = new JObject { ["source"] = "map" }
                    }
                }
            };

            var original = await Fingerprint(documents);
            await File.WriteAllTextAsync(orphan, "after-orphan-change");
            Assert.Equal(original, await Fingerprint(documents));
            await File.WriteAllTextAsync(referenced, "after-referenced-change");
            Assert.NotEqual(original, await Fingerprint(documents));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>新增文件 Provider 通过依赖契约参与刷新指纹，无需刷新服务认识其类型。</summary>
    [Fact]
    public async Task NewFileProviderDependenciesParticipateInFingerprint()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "zserver-custom-fingerprint-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var file = Path.Combine(directory, "map.gpkg");
            var sidecar = file + ".meta";
            await File.WriteAllTextAsync(file, "main");
            await File.WriteAllTextAsync(sidecar, "before");
            var documents = new List<JObject>
            {
                new()
                {
                    ["sourceSecurity"] = new JObject { ["allowedFileRoots"] = new JArray(directory) },
                    ["sources"] = new JObject
                    {
                        ["map"] = new JObject { ["provider"] = "geopackage", ["file"] = file }
                    },
                    ["layers"] = new JObject
                    {
                        ["map"] = new JObject { ["source"] = "map" }
                    }
                }
            };

            var original = await Fingerprint(documents, new GeopackageProvider());
            await File.WriteAllTextAsync(sidecar, "after!");
            var changed = await Fingerprint(documents, new GeopackageProvider());
            Assert.NotEqual(original, changed);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>清单元数据未变化时复用内容哈希，超过完整校验周期后检测相同大小和时间戳的内容变化。</summary>
    [Fact]
    public async Task ManifestReusesContentHashAndPeriodicFullVerificationDetectsSilentChange()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "zserver-manifest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var file = Path.Combine(directory, "map.tif");
            await File.WriteAllTextAsync(file, "first");
            var stamp = new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(file, stamp);
            var actualStamp = File.GetLastWriteTimeUtc(file);
            var clock = new ManualTimeProvider
            {
                UtcNow = new DateTimeOffset(2024, 1, 2, 0, 0, 0, TimeSpan.Zero)
            };
            var manifest = new SourceFileManifest(TimeSpan.FromMinutes(10), clock);
            var documents = CreateCogDocuments(directory, file);

            var original = await FingerprintWithManifest(documents, manifest);
            await File.WriteAllTextAsync(file, "other");
            File.SetLastWriteTimeUtc(file, actualStamp);
            var reused = await FingerprintWithManifest(documents, manifest);
            Assert.Equal(original, reused);

            clock.UtcNow = clock.UtcNow.AddMinutes(11);
            var verified = await FingerprintWithManifest(documents, manifest);
            Assert.NotEqual(original, verified);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>文件大小或时间戳变化时清单立即读取内容并更新指纹。</summary>
    [Fact]
    public async Task ManifestReadsContentImmediatelyWhenMetadataChanges()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "zserver-manifest-metadata-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var file = Path.Combine(directory, "map.tif");
            await File.WriteAllTextAsync(file, "first");
            File.SetLastWriteTimeUtc(file, new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc));
            var manifest = new SourceFileManifest(TimeSpan.FromMinutes(10), new ManualTimeProvider
            {
                UtcNow = new DateTimeOffset(2024, 1, 2, 0, 0, 0, TimeSpan.Zero)
            });
            var documents = CreateCogDocuments(directory, file);

            var original = await FingerprintWithManifest(documents, manifest);
            await File.WriteAllTextAsync(file, "changed-longer");
            var changed = await FingerprintWithManifest(documents, manifest);
            Assert.NotEqual(original, changed);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static List<JObject> CreateCogDocuments(string directory, string file)
    {
        return
        [
            new JObject
            {
                ["sourceSecurity"] = new JObject { ["allowedFileRoots"] = new JArray(directory) },
                ["sources"] = new JObject
                {
                    ["map"] = new JObject { ["provider"] = "cog", ["uri"] = file }
                },
                ["layers"] = new JObject
                {
                    ["map"] = new JObject { ["source"] = "map" }
                }
            }
        ];
    }

    private static async Task<string> FingerprintWithManifest(List<JObject> documents,
        SourceFileManifest manifest)
    {
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var cog = new CogSourceProvider();
        using var shapeFile = new ShapeFileSourceProvider();
        await RefreshConfigService.AppendSourceFilesAsync(digest, documents,
            [cog, shapeFile, new TestGdalProvider()], CancellationToken.None, manifest);
        return Convert.ToHexString(digest.GetHashAndReset());
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; }

        public override DateTimeOffset GetUtcNow() => UtcNow;
    }

    private static async Task<string> Fingerprint(List<JObject> documents, params ISourceProvider[] additionalProviders)
    {
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var cog = new CogSourceProvider();
        using var shapeFile = new ShapeFileSourceProvider();
        var providers = new List<ISourceProvider> { cog, shapeFile, new TestGdalProvider() };
        providers.AddRange(additionalProviders);
        await RefreshConfigService.AppendSourceFilesAsync(digest, documents, providers, CancellationToken.None);
        return Convert.ToHexString(digest.GetHashAndReset());
    }

    private sealed class GeopackageProvider : ISourceProvider, IFileSourceDependencies
    {
        public string ProviderId => "geopackage";
        public SourceDataKind DataKind => SourceDataKind.Vector;
        public SourceStorageKind StorageKind => SourceStorageKind.File;

        public IEnumerable<string> GetDependentFiles(FileSourceDefinition source)
        {
            yield return source.Uri + ".meta";
        }

        public Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<ISourceReader> OpenAsync(SourceDefinition definition, SourceInfo info,
            SourceOpenContext context, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class TestGdalProvider : ISourceProvider, IFileSourceDependencies
    {
        public string ProviderId => "gdal";
        public SourceDataKind DataKind => SourceDataKind.Raster;
        public SourceStorageKind StorageKind => SourceStorageKind.File;

        public IEnumerable<string> GetDependentFiles(FileSourceDefinition source)
        {
            yield return System.IO.Path.ChangeExtension(source.Uri, ".prj");
            yield return source.Uri + ".aux.xml";
            yield return source.Uri + ".ovr";
            yield return source.Uri + ".msk";
        }

        public Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<ISourceReader> OpenAsync(SourceDefinition definition, SourceInfo info,
            SourceOpenContext context, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
