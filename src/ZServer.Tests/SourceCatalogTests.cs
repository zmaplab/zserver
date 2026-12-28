using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;
using ZMap;
using ZMap.Engine.Runtime;
using ZMap.Model;
using ZMap.Source;
using ZMap.Configuration;
using ZMap.Configuration.Stores;

namespace ZServer.Tests;

/// <summary>
/// 验证 V2 数据源目录的档案解析、连接共享、旧连接串迁移与错误路径。
/// </summary>
public class SourceCatalogTests
{
    /// <summary>支持批量发现的 Provider 按同一连接档案合并请求，目录仍按源标识保存结果。</summary>
    [Fact]
    public async Task BatchProviderDiscoversSameProfileAsOneRequest()
    {
        using var provider = new BatchFakeProvider();
        using var catalog = await CreateStore(provider).BuildAsync([Parse("""
            {
              "connectionProfiles": {
                "db": { "provider": "postgis", "host": "db", "database": "maps",
                        "username": "reader", "passwordSecretRef": "db-password" }
              },
              "sources": {
                "roads": { "provider": "postgis", "profile": "db", "tableOrView": "roads" },
                "buildings": { "provider": "postgis", "profile": "db", "tableOrView": "buildings" }
              }
            }
            """)]);

        Assert.Equal(1, provider.BatchCalls);
        Assert.Equal(0, provider.SingleCalls);
        Assert.Equal(["roads", "buildings"], provider.BatchIds);
        Assert.Equal(4326, catalog.SourceInfos["roads"].Srid);
        Assert.Equal(4326, catalog.SourceInfos["buildings"].Srid);
    }

    /// <summary>批量发现错误索引映射回对应的 sources 字段路径。</summary>
    [Fact]
    public async Task BatchProviderErrorMapsDatasetIndexToSourcePath()
    {
        using var provider = new BatchFakeProvider { FailureIndex = 1 };
        var error = await Assert.ThrowsAsync<ModelValidationException>(() =>
            CreateStore(provider).BuildAsync([Parse("""
                {
                  "connectionProfiles": {
                    "db": { "provider": "postgis", "host": "db", "database": "maps",
                            "username": "reader", "passwordSecretRef": "db-password" }
                  },
                  "sources": {
                    "roads": { "provider": "postgis", "profile": "db", "tableOrView": "roads" },
                    "buildings": { "provider": "postgis", "profile": "db", "tableOrView": "buildings" }
                  }
                }
                """)]));

        Assert.Equal("sources.buildings.Geometry", error.Path);
    }

    /// <summary>批量发现失败时保留已发布快照，并释放失败候选的数据源 Provider。</summary>
    [Fact]
    public async Task FailedBatchDiscoveryRetainsRuntimeSnapshot()
    {
        var providers = new List<BatchFakeProvider>();
        using var snapshots = new TestRuntimeSnapshots(async (documents, version, cancellationToken) =>
        {
            var provider = new BatchFakeProvider { FailureIndex = version == 1 ? -1 : 1 };
            providers.Add(provider);
            var model = await new ConfigurationModelStore([provider], new FixedSecretResolver())
                .BuildAsync(documents, cancellationToken);
            return new RuntimeSnapshotBuilder().Build(model, version);
        });
        var configuration = Parse("""
            {
              "connectionProfiles": {
                "db": { "provider": "postgis", "host": "db", "database": "maps",
                        "username": "reader", "passwordSecretRef": "db-password" }
              },
              "sources": {
                "roads": { "provider": "postgis", "profile": "db", "tableOrView": "roads" },
                "buildings": { "provider": "postgis", "profile": "db", "tableOrView": "buildings" }
              },
              "layers": {
                "roads": { "source": "roads" },
                "buildings": { "source": "buildings" }
              }
            }
            """);
        await snapshots.PublishAsync([configuration]);
        using var old = snapshots.Acquire();
        var error = await Assert.ThrowsAsync<ModelValidationException>(() => snapshots.PublishAsync([configuration]));
        Assert.Equal("sources.buildings.Geometry", error.Path);
        using var current = snapshots.Acquire();
        Assert.Same(old.Snapshot, current.Snapshot);
        Assert.Equal(1, providers[0].BatchCalls);
        Assert.Equal(1, providers[1].BatchCalls);
        Assert.Equal(["roads", "buildings"], providers[1].BatchIds);
        Assert.Equal(0, providers[0].DisposeCount);
        Assert.Equal(1, providers[1].DisposeCount);
    }

    /// <summary>刷新期间的图层选择继续使用其租约内的数据源，后续请求使用新版本。</summary>
    [Fact]
    public async Task InFlightRuntimeQueryUsesOriginalSource()
    {
        var providers = new List<BatchFakeProvider>();
        using var snapshots = new TestRuntimeSnapshots(async (documents, version, cancellationToken) =>
        {
            var provider = new BatchFakeProvider();
            providers.Add(provider);
            var model = await new ConfigurationModelStore([provider], new FixedSecretResolver())
                .BuildAsync(documents, cancellationToken);
            return new RuntimeSnapshotBuilder().Build(model, version);
        });
        var original = Parse("""
            {"sources":{"roads":{"provider":"postgis",
              "connectionString":"Host=db;Database=maps;Username=reader","tableOrView":"old_data"}},
             "layers":{"roads":{"source":"roads"}}}
            """);
        await snapshots.PublishAsync([original]);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var request = Task.Run(async () =>
        {
            using var lease = snapshots.Acquire();
            entered.SetResult();
            await release.Task;
            var result = await new RuntimeLayerQueryService(lease.Snapshot).SelectAsync(["roads"], ServiceType.WMS);
            return Assert.IsType<DatabaseSourceDefinition>(Assert.Single(result.Selections).Layer.SourceDefinition).TableOrView;
        });
        await entered.Task;
        var replacement = (JObject)original.DeepClone();
        replacement["sources"]["roads"]["tableOrView"] = "new_data";
        await snapshots.PublishAsync([replacement]);
        using (var current = snapshots.Acquire())
        {
            var result = await new RuntimeLayerQueryService(current.Snapshot).SelectAsync(["roads"], ServiceType.WMS);
            Assert.Equal("new_data", Assert.IsType<DatabaseSourceDefinition>(
                Assert.Single(result.Selections).Layer.SourceDefinition).TableOrView);
        }
        Assert.Equal(0, providers[0].DisposeCount);
        release.SetResult();
        Assert.Equal("old_data", await request);
        Assert.Equal(1, providers[0].DisposeCount);
    }

    /// <summary>旧版限定和未限定成员保留顺序、重复成员及各图层的资源组。</summary>
    [Fact]
    public async Task RuntimeGroupResolvesLegacyQualifiedMembers()
    {
        using var snapshots = CreateGroupSnapshots(new List<BatchFakeProvider>());
        await snapshots.PublishAsync([LegacyGroupConfiguration()]);
        using var lease = snapshots.Acquire();
        var group = lease.Snapshot.Groups["composite"];
        Assert.Equal("owner", group.ResourceGroup.Name);
        Assert.Collection(group.Layers,
            layer => { Assert.Equal("foreign", layer.Name); Assert.Equal("other", layer.ResourceGroup.Name); Assert.Equal("foreign", layer.AuthorizationResourceId); Assert.Equal("other", layer.ResourceGroupAuthorizationResourceId); },
            layer => { Assert.Equal("foreign", layer.Name); Assert.Equal("other", layer.ResourceGroup.Name); Assert.Equal("foreign", layer.AuthorizationResourceId); Assert.Equal("other", layer.ResourceGroupAuthorizationResourceId); },
            layer => { Assert.Equal("free", layer.Name); Assert.Null(layer.ResourceGroup); Assert.Equal("free", layer.AuthorizationResourceId); },
            layer => { Assert.Equal("local", layer.Name); Assert.Equal("owner", layer.ResourceGroup.Name); Assert.Equal("local", layer.AuthorizationResourceId); Assert.Equal("owner", layer.ResourceGroupAuthorizationResourceId); });
    }

    /// <summary>图层授权使用自身标识，不以所属资源组标识替代。</summary>
    [Fact]
    public async Task RuntimeAuthorizationUsesLayerIdentifiers()
    {
        using var snapshots = CreateGroupSnapshots(new List<BatchFakeProvider>());
        var configuration = LegacyGroupConfiguration();
        configuration["resourceGroups"]["idless"] = new JObject();
        configuration["layers"]["plain"] = JObject.Parse("""{"resourceGroup":"idless","source":"source"}""");
        await snapshots.PublishAsync([configuration]);
        using var lease = snapshots.Acquire();
        var checkedIds = new List<string>();
        var query = new RuntimeLayerQueryService(lease.Snapshot, (kind, id) =>
        {
            checkedIds.Add(id);
            return Task.FromResult(id is "other" or "foreign" or "free" or "idless" or "plain" or "owner");
        });
        var result = await query.SelectAsync(["other:foreign", "free", "idless:plain"], ServiceType.WMS);
        Assert.Equal(3, result.Selections.Length);
        Assert.Equal(["other", "foreign", "free", "idless", "plain"], checkedIds);
        await Assert.ThrowsAsync<RuntimeSelectionException>(() => query.SelectAsync(["owner:local"], ServiceType.WMS));
        Assert.Equal("local", checkedIds[^1]);
    }

    /// <summary>旧版错误成员引用按组字段报错，释放候选并保留健康快照。</summary>
    /// <param name="reference">不存在或资源组不匹配的成员引用。</param>
    [Theory]
    [InlineData("other:local")]
    [InlineData("owner:free")]
    [InlineData("default:free")]
    [InlineData("missing")]
    [InlineData("unknown:foreign")]
    [InlineData("other:foreign:extra")]
    public async Task InvalidRuntimeGroupReferenceRetainsSnapshot(string reference)
    {
        var providers = new List<BatchFakeProvider>();
        using var snapshots = CreateGroupSnapshots(providers);
        await snapshots.PublishAsync([LegacyGroupConfiguration()]);
        using var old = snapshots.Acquire();
        var candidate = LegacyGroupConfiguration();
        candidate["layerGroups"]["composite"]["layers"] = new JArray(reference);
        var error = await Assert.ThrowsAsync<ModelValidationException>(() => snapshots.PublishAsync([candidate]));
        Assert.Equal("layerGroups.composite.layers", error.Path);
        using var current = snapshots.Acquire();
        Assert.Same(old.Snapshot, current.Snapshot);
        Assert.Equal(0, providers[0].DisposeCount);
        Assert.Equal(1, providers[1].DisposeCount);
    }

    /// <summary>跨文档的重复图层名称拒绝候选，保留当前快照并释放候选资源。</summary>
    [Fact]
    public async Task DuplicateRuntimeLayerNameRetainsSnapshot()
    {
        var providers = new List<BatchFakeProvider>();
        using var snapshots = CreateGroupSnapshots(providers);
        var configuration = LegacyGroupConfiguration();
        await snapshots.PublishAsync([configuration]);
        using var old = snapshots.Acquire();
        var duplicate = Parse("""{"layers":{"local":{"resourceGroup":"other","source":"source"}}}""");
        var error = await Assert.ThrowsAsync<ModelValidationException>(() =>
            snapshots.PublishAsync([configuration, duplicate]));
        Assert.Equal("layers.local", error.Path);
        using var current = snapshots.Acquire();
        Assert.Same(old.Snapshot, current.Snapshot);
        Assert.Equal(0, providers[0].DisposeCount);
        Assert.Equal(1, providers[1].DisposeCount);
    }

    private static TestRuntimeSnapshots CreateGroupSnapshots(List<BatchFakeProvider> providers)
    {
        return new TestRuntimeSnapshots(async (documents, version, cancellationToken) =>
        {
            var provider = new BatchFakeProvider();
            providers.Add(provider);
            var model = await new ConfigurationModelStore([provider], new FixedSecretResolver())
                .BuildAsync(documents, cancellationToken);
            return new RuntimeSnapshotBuilder().Build(model, version);
        });
    }

    private static JObject LegacyGroupConfiguration() => Parse("""
        {
          "resourceGroups":{"owner":{"id":"owner-id"},"other":{"id":"other-id"}},
          "sources":{"source":{"provider":"postgis",
            "connectionString":"Host=db;Database=maps;Username=reader","tableOrView":"roads"}},
          "layers":{"local":{"resourceGroup":"owner","source":"source"},
            "foreign":{"resourceGroup":"other","source":"source"},"free":{"source":"source"}},
          "layerGroups":{"composite":{"resourceGroup":"owner",
            "layers":["other:foreign","foreign","free","owner:local"]}}
        }
        """);

    /// <summary>批量元数据缺少 SRID 时保留显式配置，冲突时拒绝发布。</summary>
    /// <param name="discovered">发现的 SRID；零表示未发现。</param>
    /// <param name="valid">是否应成功构建数据源目录。</param>
    [Theory]
    [InlineData(0, true)]
    [InlineData(3857, true)]
    [InlineData(4326, false)]
    public async Task BatchDiscoveryRespectsConfiguredSrid(int discovered, bool valid)
    {
        using var provider = new BatchFakeProvider { Srid = discovered == 0 ? null : discovered };
        var document = Parse("""
            {"sources":{"roads":{"provider":"postgis",
              "connectionString":"Host=db;Database=maps;Username=reader",
              "tableOrView":"roads","sourceSrid":3857}}}
            """);
        if (!valid)
        {
            var error = await Assert.ThrowsAsync<ModelValidationException>(() => CreateStore(provider).BuildAsync([document]));
            Assert.Equal("sources.roads.sourceSrid", error.Path);
            return;
        }
        using var catalog = await CreateStore(provider).BuildAsync([document]);
        Assert.Equal(3857, catalog.SourceInfos["roads"].Srid);
    }

    /// <summary>批量 Provider 失败时不暴露异常中的连接凭据，取消信号保持原样。</summary>
    [Fact]
    public async Task BatchDiscoverySanitizesFailuresAndPreservesCancellation()
    {
        var document = Parse("""
            {"sources":{"roads":{"provider":"postgis",
              "connectionString":"Host=db;Database=maps;Username=reader",
              "tableOrView":"roads"}}}
            """);
        using var provider = new BatchFakeProvider { Failure = new InvalidOperationException("password=secret") };
        var error = await Assert.ThrowsAsync<ModelValidationException>(() => CreateStore(provider).BuildAsync([document]));
        Assert.Equal("sources.roads", error.Path);
        Assert.DoesNotContain("secret", error.Message, StringComparison.Ordinal);
        provider.Failure = new OperationCanceledException();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateStore(provider).BuildAsync([document]));
    }

    /// <summary>批量 Provider 未返回结果时在源字段路径拒绝候选。</summary>
    [Fact]
    public async Task BatchDiscoveryRejectsNullResults()
    {
        using var provider = new BatchFakeProvider { ReturnNull = true };
        var error = await Assert.ThrowsAsync<ModelValidationException>(() => CreateStore(provider).BuildAsync([Parse("""
            {"sources":{"roads":{"provider":"postgis",
              "connectionString":"Host=db;Database=maps;Username=reader","tableOrView":"roads"}}}
            """)]));
        Assert.Equal("sources.roads", error.Path);
    }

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

    /// <summary>新增 Provider 可按稳定标识或已注册 Provider 类型名解析，无需修改配置解析器。</summary>
    [Fact]
    public async Task NewProviderResolvesByIdOrRegisteredProviderTypeName()
    {
        using var provider = new GeopackageProvider();
        var typeName = typeof(GeopackageProvider).AssemblyQualifiedName!
            .Replace("\\", "\\\\").Replace("\"", "\\\"");
        var configuration = Parse($$"""
            {
              "sourceSecurity": { "allowedFileRoots": [ "/" ] },
              "sources": {
                "byId": { "provider": "geopackage", "file": "/tmp/map.gpkg" },
                "byType": { "provider": "{{typeName}}", "file": "/tmp/map.gpkg" }
              }
            }
            """);
        using var catalog = await CreateStore(provider).BuildAsync([configuration]);

        Assert.Same(provider, catalog.GetProvider("byId"));
        Assert.Same(provider, catalog.GetProvider("byType"));
        Assert.Equal(SourceStorageKind.File, provider.StorageKind);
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
        Assert.Same(context.RemoteEndpoint, provider.DiscoveryEndpoint);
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
        public RemoteEndpointProfileDefinition DiscoveryEndpoint { get; private set; }

        public Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            DiscoveryEndpoint = context?.RemoteEndpoint;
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

    private sealed class GeopackageProvider : ISourceProvider, IDisposable
    {
        public string ProviderId => "geopackage";
        public SourceDataKind DataKind => SourceDataKind.Vector;
        public SourceStorageKind StorageKind => SourceStorageKind.File;

        public Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
            CancellationToken cancellationToken) =>
            Task.FromResult(new SourceInfo { Srid = 4326, Format = "geopackage", Fields = [] });

        public Task<ISourceReader> OpenAsync(SourceDefinition definition, SourceInfo info,
            SourceOpenContext context, CancellationToken cancellationToken) =>
            Task.FromResult<ISourceReader>(new FakeReader(info));

        public void Dispose()
        {
        }
    }

    private sealed class BatchFakeProvider : ISourceProvider, IBatchSourceProvider, IDisposable
    {
        public string ProviderId => "postgis";
        public SourceDataKind DataKind => SourceDataKind.Vector;
        public int BatchCalls { get; private set; }
        public int SingleCalls { get; private set; }
        public List<string> BatchIds { get; } = [];
        public int FailureIndex { get; set; } = -1;
        public int? Srid { get; set; } = 4326;
        public Exception Failure { get; set; }
        public bool ReturnNull { get; set; }
        public int DisposeCount { get; private set; }

        public Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
            CancellationToken cancellationToken)
        {
            SingleCalls++;
            return Task.FromResult(new SourceInfo { Srid = 4326, Format = "postgis" });
        }

        public Task<IReadOnlyDictionary<string, SourceInfo>> DiscoverBatchAsync(
            IReadOnlyList<SourceDiscoveryRequest> requests, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Failure != null) throw Failure;
            BatchCalls++;
            foreach (var request in requests)
                BatchIds.Add(request.SourceId);
            if (FailureIndex >= 0)
                throw new DatasetValidationException(FailureIndex, "Geometry", "Simulated invalid geometry.");
            if (ReturnNull)
                return Task.FromResult<IReadOnlyDictionary<string, SourceInfo>>(null);
            return Task.FromResult<IReadOnlyDictionary<string, SourceInfo>>(
                requests.ToDictionary(request => request.SourceId,
                    _ => new SourceInfo { Srid = Srid, Format = "postgis" },
                    StringComparer.Ordinal));
        }

        public Task<ISourceReader> OpenAsync(SourceDefinition definition, SourceInfo info,
            SourceOpenContext context, CancellationToken cancellationToken)
            => Task.FromResult<ISourceReader>(new FakeReader(info));

        public void Dispose()
        {
            DisposeCount++;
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
