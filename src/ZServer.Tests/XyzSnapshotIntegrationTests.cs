#if !DEBUG
using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;
using Xunit;
using ZMap.Infrastructure;
using ZServer.Store;

namespace ZServer.Tests;

/// <summary>通过实际 XYZ 控制器和 Orleans WMTS grain 验证快照版本进入瓦片缓存。</summary>
[Collection("WebApplication collection")]
public class XyzSnapshotIntegrationTests(WebApplicationFactoryFixture fixture)
{
    [Fact]
    public async Task XyzReadsTheWmtsCacheForThePublishedVersion()
    {
        using var client = fixture.Instance.CreateClient();
        var services = fixture.Instance.Services;
        var snapshots = services.GetRequiredService<ConfigurationSnapshots>();
        var provider = services.GetRequiredService<IJsonStoreProvider>();
        var original = await provider.GetConfigurationAsync();
        var layer = "xyzversion" + Guid.NewGuid().ToString("N");
        var configuration = JObject.Parse($$"""
        {
          "connectionProfiles": { "db": { "provider": "postgis", "host": "localhost", "database": "maps", "username": "reader" } },
          "sources": { "db": { "profile": "db", "table": "roads" } },
          "layers": { "{{layer}}": { "source": "db" } }
        }
        """);
        string oldPath = null, newPath = null;
        try
        {
            await snapshots.PublishAsync([configuration]);
            using var old = snapshots.Acquire();
            oldPath = Utility.GetWmtsPath(layer, null, "image/png", "EPSG:3857", "0", 0, 0,
                false, null, old.Version).FullPath;
            Directory.CreateDirectory(Path.GetDirectoryName(oldPath)!);
            await File.WriteAllTextAsync(oldPath, "old-version");
            Assert.Equal("old-version", await client.GetStringAsync($"/xyz/{layer}?x=0&y=0&z=0"));

            await snapshots.PublishAsync([configuration]);
            using var current = snapshots.Acquire();
            Assert.NotEqual(old.Version, current.Version);
            newPath = Utility.GetWmtsPath(layer, null, "image/png", "EPSG:3857", "0", 0, 0,
                false, null, current.Version).FullPath;
            Directory.CreateDirectory(Path.GetDirectoryName(newPath)!);
            await File.WriteAllTextAsync(newPath, "new-version");
            Assert.Equal("new-version", await client.GetStringAsync($"/xyz/{layer}?x=0&y=0&z=0"));
        }
        finally
        {
            if (oldPath != null && File.Exists(oldPath)) File.Delete(oldPath);
            if (newPath != null && File.Exists(newPath)) File.Delete(newPath);
            await snapshots.PublishAsync(original);
        }
    }
}
#endif
