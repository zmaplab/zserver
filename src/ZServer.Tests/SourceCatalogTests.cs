using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;
using ZMap;
using ZMap.Model;
using ZMap.Source;
using ZServer.Secrets;
using ZServer.Store;

namespace ZServer.Tests;

/// <summary>
/// 验证 V2 数据源目录的档案解析、连接共享、旧连接串迁移与错误路径。
/// </summary>
public class SourceCatalogTests
{
    /// <summary>同一档案下的多个数据集共享一个解析连接，不同档案不误共享。</summary>
    [Fact]
    public async Task SharesConnectionIdentityPerProfile()
    {
        using var provider = new FakeProvider("postgis", SourceDataKind.Vector);
        var store = CreateStore(provider);
        using var catalog = await store.BuildAsync([Parse("""
            {
              "connectionProfiles": {
                "db1": {
                  "provider": "postgis", "host": "db1", "database": "maps",
                  "username": "reader", "passwordSecretRef": "db1-password"
                },
                "db2": {
                  "provider": "postgis", "host": "db2", "database": "maps",
                  "username": "reader", "passwordSecretRef": "db2-password"
                }
              },
              "sources": {
                "roads": { "provider": "postgis", "profile": "db1", "tableOrView": "roads" },
                "buildings": { "provider": "postgis", "profile": "db1", "tableOrView": "buildings" },
                "water": { "provider": "postgis", "profile": "db2", "tableOrView": "water" }
              }
            }
            """)]);

        Assert.Equal(3, catalog.Sources.Count);
        Assert.Equal(2, catalog.Profiles.Count);
        var roads = catalog.ResolveConnection("roads");
        var buildings = catalog.ResolveConnection("buildings");
        var water = catalog.ResolveConnection("water");
        Assert.NotNull(roads);
        Assert.Same(roads, buildings);
        Assert.NotSame(roads, water);
        Assert.Equal(64, roads.Identity.Length);
        Assert.DoesNotContain("db1-password", roads.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Password", roads.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>旧 connectionString 只在运行时目录保存，不进入持久化档案集合。</summary>
    [Fact]
    public async Task LegacyConnectionStringStaysOutOfProfiles()
    {
        using var provider = new FakeProvider("postgis", SourceDataKind.Vector);
        var store = CreateStore(provider);
        using var catalog = await store.BuildAsync([Parse("""
            {
              "sources": {
                "legacy": {
                  "type": "postgis",
                  "connectionString": "Host=localhost;Database=maps;Username=reader;Password=secret",
                  "tableOrView": "roads"
                }
              }
            }
            """)]);

        Assert.Empty(catalog.Profiles);
        var connection = catalog.ResolveConnection("legacy");
        Assert.NotNull(connection);
        Assert.True(connection.IsLegacy);
        Assert.DoesNotContain("secret", connection.ToString(), StringComparison.Ordinal);
        Assert.IsType<DatabaseSourceDefinition>(catalog.Sources["legacy"]);
    }

    /// <summary>无法等价转换的旧固定过滤字段在字段路径上报错。</summary>
    [Fact]
    public async Task RejectsUnsupportedLegacySourceOption()
    {
        using var provider = new FakeProvider("postgis", SourceDataKind.Vector);
        var store = CreateStore(provider);
        var exception = await Assert.ThrowsAsync<ModelValidationException>(() => store.BuildAsync([
            Parse("""
                { "sources": { "roads": { "provider": "postgis", "connectionString": "Host=a;Database=d;Username=u", "tableOrView": "roads", "where": "kind = 1" } } }
                """)
        ]));
        Assert.Equal("sources.roads.where", exception.Path);
    }

    /// <summary>重复档案在档案路径上报错。</summary>
    [Fact]
    public async Task RejectsDuplicateConnectionProfile()
    {
        using var provider = new FakeProvider("postgis", SourceDataKind.Vector);
        var store = CreateStore(provider);
        var exception = await Assert.ThrowsAsync<ModelValidationException>(() => store.BuildAsync([
            Parse("""
                { "connectionProfiles": { "db1": { "provider": "postgis", "host": "a", "database": "d", "username": "u", "passwordSecretRef": "p" } } }
                """),
            Parse("""
                { "connectionProfiles": { "db1": { "provider": "postgis", "host": "b", "database": "d", "username": "u", "passwordSecretRef": "q" } } }
                """)
        ]));
        Assert.Equal("connectionProfiles.db1", exception.Path);
    }

    /// <summary>重复数据源在数据源路径上报错。</summary>
    [Fact]
    public async Task RejectsDuplicateSource()
    {
        using var provider = new FakeProvider("postgis", SourceDataKind.Vector);
        var store = CreateStore(provider);
        var exception = await Assert.ThrowsAsync<ModelValidationException>(() => store.BuildAsync([
            Parse("""
                { "sources": { "roads": { "provider": "postgis", "connectionString": "Host=a;Database=d;Username=u", "tableOrView": "roads" } } }
                """),
            Parse("""
                { "sources": { "roads": { "provider": "postgis", "connectionString": "Host=b;Database=d;Username=u", "tableOrView": "roads" } } }
                """)
        ]));
        Assert.Equal("sources.roads", exception.Path);
    }

    /// <summary>引用不存在的档案在 profile 路径上报错。</summary>
    [Fact]
    public async Task RejectsMissingProfile()
    {
        using var provider = new FakeProvider("postgis", SourceDataKind.Vector);
        var store = CreateStore(provider);
        var exception = await Assert.ThrowsAsync<ModelValidationException>(() => store.BuildAsync([
            Parse("""
                { "sources": { "roads": { "provider": "postgis", "profile": "missing", "tableOrView": "roads" } } }
                """)
        ]));
        Assert.Equal("sources.roads.profile", exception.Path);
    }

    /// <summary>未注册 Provider 在 provider 路径上报错。</summary>
    [Fact]
    public async Task RejectsUnknownProvider()
    {
        using var provider = new FakeProvider("postgis", SourceDataKind.Vector);
        var store = CreateStore(provider);
        var exception = await Assert.ThrowsAsync<ModelValidationException>(() => store.BuildAsync([
            Parse("""
                { "sources": { "roads": { "provider": "oracle", "connectionString": "Host=a;Database=d;Username=u", "tableOrView": "roads" } } }
                """)
        ]));
        Assert.Equal("sources.roads.provider", exception.Path);
    }

    /// <summary>非法端口在档案端口路径上报错。</summary>
    [Fact]
    public async Task RejectsInvalidPort()
    {
        using var provider = new FakeProvider("postgis", SourceDataKind.Vector);
        var store = CreateStore(provider);
        var exception = await Assert.ThrowsAsync<ModelValidationException>(() => store.BuildAsync([
            Parse("""
                { "connectionProfiles": { "db1": { "provider": "postgis", "host": "a", "port": 70000, "database": "d", "username": "u", "passwordSecretRef": "p" } } }
                """)
        ]));
        Assert.Equal("connectionProfiles.db1.port", exception.Path);
    }

    /// <summary>文件根目录必须是绝对路径。</summary>
    [Fact]
    public async Task RejectsRelativeFileRoot()
    {
        using var provider = new FakeProvider("shapefile", SourceDataKind.Vector);
        var store = CreateStore(provider);
        var exception = await Assert.ThrowsAsync<ModelValidationException>(() => store.BuildAsync([
            Parse("""
                { "sourceSecurity": { "allowedFileRoots": [ "relative/path" ] } }
                """)
        ]));
        Assert.Equal("sourceSecurity.allowedFileRoots", exception.Path);
    }

    /// <summary>允许清单内的远端端点会传入打开上下文。</summary>
    [Fact]
    public async Task AllowedRemoteEndpointIsExposedToProvider()
    {
        using var provider = new FakeProvider("wmts", SourceDataKind.Tile);
        var store = CreateStore(provider);
        using var catalog = await store.BuildAsync([
            Parse("""
                {
                  "sourceSecurity": { "allowedRemoteEndpoints": [ "https://allowed.example/tiles/" ] },
                  "remoteEndpointProfiles": {
                    "ep1": { "baseUri": "https://allowed.example/tiles/" }
                  },
                  "sources": {
                    "remote": {
                      "provider": "wmts", "endpointProfileId": "ep1", "layer": "base",
                      "style": "default", "matrixSet": "3857", "format": "png"
                    }
                  }
                }
                """)
        ]);
        var context = catalog.CreateOpenContext("remote");
        Assert.Equal("ep1", context.RemoteEndpoint.Id);
        Assert.Single(catalog.RemoteEndpointProfiles);
    }

    /// <summary>未列入允许清单的远端端点被拒绝。</summary>
    [Fact]
    public async Task RejectsRemoteEndpointOutsideAllowList()
    {
        using var provider = new FakeProvider("wmts", SourceDataKind.Tile);
        var store = CreateStore(provider);
        var exception = await Assert.ThrowsAsync<ModelValidationException>(() => store.BuildAsync([
            Parse("""
                {
                  "sourceSecurity": { "allowedRemoteEndpoints": [ "https://allowed.example/tiles/" ] },
                  "remoteEndpointProfiles": {
                    "ep1": { "baseUri": "https://evil.example/tiles/" }
                  },
                  "sources": {
                    "remote": {
                      "provider": "wmts", "profile": "ep1", "layer": "base",
                      "style": "default", "matrixSet": "3857", "format": "png"
                    }
                  }
                }
                """)
        ]));
        Assert.Equal("sources.remote.endpointProfileId", exception.Path);
    }

    /// <summary>数据集覆盖保留连接档案标识并更新表与 SRID。</summary>
    [Fact]
    public void DatasetOverrideSharesProfile()
    {
        var source = new DatabaseSourceDefinition
        {
            Id = "roads",
            Name = "Roads",
            ConnectionProfileId = "db1",
            TableOrView = "roads",
            SourceSrid = 4326
        };
        var overridden = SourceCatalogStore.BuildDatasetOverride(source, "roads_2026", 3857);
        Assert.Equal("roads", overridden.Id);
        Assert.Equal("db1", overridden.ConnectionProfileId);
        Assert.Equal("roads_2026", overridden.TableOrView);
        Assert.Equal(3857, overridden.SourceSrid);
        Assert.Equal(4326, source.SourceSrid);
    }

    private static SourceCatalogStore CreateStore(params ISourceProvider[] providers)
    {
        return new SourceCatalogStore(providers, new FixedSecretResolver(), null);
    }

    private static JObject Parse(string json)
    {
        return JObject.Parse(json);
    }

    private sealed class FixedSecretResolver : ISecretResolver
    {
        public Task<string> ResolveAsync(string secretRef, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(secretRef))
            {
                throw new InvalidOperationException("A secret reference is required.");
            }

            return Task.FromResult("p@ss-" + secretRef);
        }
    }

    private sealed class FakeProvider(string providerId, SourceDataKind dataKind) : ISourceProvider, IDisposable
    {
        public string ProviderId => providerId;
        public SourceDataKind DataKind => dataKind;

        public Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (definition is FileSourceDefinition file)
            {
                context?.FilePolicy?.Validate(file.Uri);
            }
            else if (definition is DatabaseSourceDefinition && context?.Connection == null)
            {
                throw new ArgumentException("A connection is required.", nameof(context));
            }

            return Task.FromResult(new SourceInfo
            {
                Srid = 4326,
                Extent = new ModelExtent(0, 0, 1, 1),
                Fields = [],
                Format = providerId
            });
        }

        public Task<ISourceReader> OpenAsync(SourceDefinition definition, SourceInfo info,
            SourceOpenContext context, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<ISourceReader>(new FakeReader(info));
        }

        public void Dispose()
        {
        }
    }

    private sealed class FakeReader(SourceInfo info) : IVectorReader
    {
        public SourceInfo Info { get; } = info;

        public async IAsyncEnumerable<Feature> QueryAsync(VectorReadRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.CompletedTask;
            yield break;
        }

        public ValueTask DisposeAsync()
        {
            return ValueTask.CompletedTask;
        }
    }
}
