using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;
using ZMap.Model;
using ZMap.Source;
using ZMap.Source.ShapeFile;
using ZMap.Configuration;
using ZMap.Configuration.Stores;

namespace ZServer.Tests;

/// <summary>验证旧数据源 JSON 转换为 V2 数据源目录及发现元数据。</summary>
public class SourceStoreTests
{
    /// <summary>同一目录保留数据库档案、表名及本地 ShapeFile 的路径和坐标系。</summary>
    /// <returns>异步配置验证任务。</returns>
    [Fact]
    public async Task LoadFromJson()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "shapes");
        var path = Path.Combine(root, "osmbuildings.shp");
        var configuration = new JObject
        {
            ["sourceSecurity"] = new JObject { ["allowedFileRoots"] = new JArray(root) },
            ["connectionProfiles"] = new JObject
            {
                ["db"] = new JObject
                {
                    ["provider"] = "postgis", ["host"] = "localhost", ["database"] = "maps",
                    ["username"] = "reader", ["passwordSecretRef"] = "test-password"
                }
            },
            ["sources"] = new JObject
            {
                ["database"] = new JObject { ["provider"] = "postgis", ["profile"] = "db", ["tableOrView"] = "roads" },
                ["shape"] = new JObject { ["provider"] = "shapefile", ["file"] = path }
            }
        };
        var databaseProvider = new SimulatedPostgreProvider();
        var store = new SourceCatalogStore([databaseProvider, new ShapeFileSourceProvider()], new FixedSecretResolver());
        using var catalog = await store.BuildAsync([configuration]);

        Assert.Equal(2, catalog.Sources.Count);
        var database = Assert.IsType<DatabaseSourceDefinition>(catalog.Sources["database"]);
        Assert.Equal("roads", database.TableOrView);
        Assert.Equal("db", database.ConnectionProfileId);
        Assert.Same(catalog.ResolveConnection("database"), databaseProvider.Connection);
        var shape = Assert.IsType<FileSourceDefinition>(catalog.Sources["shape"]);
        Assert.EndsWith("osmbuildings.shp", shape.Uri);
        Assert.Equal(4326, catalog.SourceInfos["shape"].Srid);
        Assert.Equal("shapefile", catalog.SourceInfos["shape"].Format);
    }

    /// <summary>为离线测试提供固定的模拟密钥。</summary>
    private sealed class FixedSecretResolver : ISecretResolver
    {
        /// <inheritdoc />
        public Task<string> ResolveAsync(string secretRef, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult("test-password");
        }
    }

    /// <summary>记录数据库连接档案并提供离线元数据，不创建数据库连接。</summary>
    private sealed class SimulatedPostgreProvider : ISourceProvider
    {
        /// <summary>发现时接收的连接档案。</summary>
        public ResolvedConnectionProfile Connection { get; private set; }
        /// <inheritdoc />
        public string ProviderId => "postgis";
        /// <inheritdoc />
        public SourceDataKind DataKind => SourceDataKind.Vector;
        /// <inheritdoc />
        public Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Connection = context.Connection;
            return Task.FromResult(new SourceInfo { Srid = 4326, Format = "postgis" });
        }
        /// <inheritdoc />
        public Task<ISourceReader> OpenAsync(SourceDefinition definition, SourceInfo info, SourceOpenContext context,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
