using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;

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

    private static async Task<string> Fingerprint(List<JObject> documents)
    {
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await RefreshConfigService.AppendSourceFilesAsync(digest, documents, CancellationToken.None);
        return Convert.ToHexString(digest.GetHashAndReset());
    }
}
