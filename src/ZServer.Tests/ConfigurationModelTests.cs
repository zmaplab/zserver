using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NetTopologySuite.Geometries;
using Newtonsoft.Json.Linq;
using Xunit;
using ZMap;
using ZMap.DynamicCompiler;
using ZMap.Engine.Runtime;
using ZMap.Infrastructure;
using ZMap.Model;
using ZMap.Source;
using ZMap.Style;
using ZMap.TileGrid;
using ZMap.Configuration;
using ZServer.Store;

namespace ZServer.Tests;

/// <summary>验证新旧混合配置构建为 V2 配置模型。</summary>
public class ConfigurationModelTests
{
    /// <summary>旧图层范围按 NTS 顺序解析，包括两种顺序都有效的数组。</summary>
    /// <param name="extent">旧格式范围 JSON。</param>
    /// <param name="minX">预期最小 X。</param>
    /// <param name="minY">预期最小 Y。</param>
    /// <param name="maxX">预期最大 X。</param>
    /// <param name="maxY">预期最大 Y。</param>
    /// <returns>异步配置验证任务。</returns>
    [Theory]
    [InlineData("[112.8,120.1,21.4,23.2]", 112.8, 21.4, 120.1, 23.2)]
    [InlineData("[0,10,2,20]", 0, 2, 10, 20)]
    public async Task LegacyLayerExtentUsesEnvelopeOrder(string extent, double minX, double minY, double maxX, double maxY)
    {
        var config = JObject.Parse("""
            {
              "sources": { "roads": { "provider": "postgis", "connectionString": "Host=test;Database=map", "tableOrView": "roads" } },
              "layers": { "roads": { "source": "roads" } }
            }
            """);
        config["layers"]["roads"]["extent"] = JToken.Parse(extent);
        var store = new ConfigurationModelStore([new FakeVectorProvider()], new FixedSecretResolver());
        var model = await store.BuildAsync([config]);
        using var sources = model.Sources;
        Assert.Equal(new ModelExtent(minX, minY, maxX, maxY), model.Layers["roads"].Envelope);
    }

    /// <summary>候选模型包含从配置解析出的网格集合，快照构建默认复用该集合。</summary>
    [Fact]
    public async Task BuildIncludesConfiguredGridSets()
    {
        var config = JObject.Parse("""
            {
              "gridSets": {
                "custom": {
                  "srid": 4326,
                  "extent": [-180, 180, -90, 90],
                  "alignTopLeft": false,
                  "levels": 2,
                  "pixelSize": 0.00028,
                  "tileSize": [256, 256],
                  "yCoordinateFirst": false
                }
              }
            }
            """);
        var store = new ConfigurationModelStore([new FakeVectorProvider()], new FixedSecretResolver());
        var model = await store.BuildAsync([config]);
        using var sources = model.Sources;

        Assert.Contains(model.GridSets, gridSet => gridSet.Name == "custom");
        var snapshot = new RuntimeSnapshotBuilder().Build(model, 1);
        Assert.True(snapshot.TryGetGridSet("custom", out _));
    }

    /// <summary>旧配置中的空 extent 数组表示未指定范围。</summary>
    [Fact]
    public async Task EmptyLegacyLayerExtentMeansUnspecified()
    {
        var config = JObject.Parse("""
            {
              "sources": { "roads": { "provider": "postgis", "connectionString": "Host=test;Database=map", "tableOrView": "roads" } },
              "layers": { "roads": { "source": "roads", "extent": [] } }
            }
            """);
        var model = await new ConfigurationModelStore([new FakeVectorProvider()], new FixedSecretResolver())
            .BuildAsync([config]);
        Assert.Null(model.Layers["roads"].Envelope);
    }

    /// <summary>无效图层范围通过配置字段路径报告。</summary>
    /// <param name="extent">无效范围 JSON。</param>
    /// <returns>异步配置验证任务。</returns>
    [Theory]
    [InlineData("[0,1,2]")]
    [InlineData("[0,0,2,3]")]
    [InlineData("[0,\"bad\",2,3]")]
    [InlineData("{}")]
    public async Task InvalidLegacyLayerExtentReportsFieldPath(string extent)
    {
        var config = JObject.Parse("""
            {
              "sources": { "roads": { "provider": "postgis", "connectionString": "Host=test;Database=map", "tableOrView": "roads" } },
              "layers": { "roads": { "source": "roads" } }
            }
            """);
        config["layers"]["roads"]["extent"] = JToken.Parse(extent);
        var store = new ConfigurationModelStore([new FakeVectorProvider()], new FixedSecretResolver());
        var error = await Assert.ThrowsAsync<ModelValidationException>(() => store.BuildAsync([config]));
        Assert.Equal("layers.roads.extent", error.Path);
    }

    /// <summary>旧 styleGroups、source 和 layer/group 配置可构建。</summary>
    [Fact]
    public async Task BuildsLegacyLayerGraph()
    {
        var store = new ConfigurationModelStore(
            [new FakeVectorProvider()],
            new FixedSecretResolver());
        var model = await store.BuildAsync([JObject.Parse("""
            {
              "resourceGroups": { "main": { "name": "Main" } },
              "sources": {
                "roads": {
                  "provider": "postgis",
                  "connectionString": "Host=test;Database=map",
                  "tableOrView": "roads"
                }
              },
              "styleGroups": {
                "roads-style": {
                  "description": "Roads description",
                  "styles": [{ "type": "fill", "color": "#ffffff" }]
                }
              },
              "layers": {
                "roads": {
                  "resourceGroup": "main",
                  "source": "roads",
                  "styleGroups": ["roads-style"]
                }
              },
              "layerGroups": {
                "transport": {
                  "resourceGroup": "main",
                  "layers": ["roads"]
                }
              }
            }
            """)]);

        Assert.Single(model.Layers);
        Assert.Single(model.Groups);
        Assert.Contains("roads-default", model.StyleSheets.Keys);
        Assert.Equal("roads-style", model.StyleSheets["roads-default"].Name);
        Assert.Equal("Roads description", model.StyleSheets["roads-default"].Description);
        var mapping = Assert.Single(model.StyleMigrationDiagnostics);
        Assert.Equal("roads-default", mapping.StyleSheetId);
        Assert.Equal("roads-style", mapping.SourceId);
        Assert.Equal("Roads description", mapping.Description);
        Assert.Equal("roads", model.Layers["roads"].DataBinding.SourceId);
        Assert.Equal("roads-default", model.Layers["roads"].DefaultStyleSheetId);
        Assert.Equal("main", model.Groups["transport"].ResourceGroupId);
    }

    /// <summary>合并旧样式组时保留规则说明和有序来源记录。</summary>
    /// <returns>候选模型验证任务。</returns>
    [Fact]
    public async Task MergedLegacyStylesRetainDescriptionsAndSources()
    {
        var config = JObject.Parse("""
            {
              "sources": { "roads": { "provider": "postgis", "connectionString": "x", "tableOrView": "roads" } },
              "styleGroups": {
                "first": { "description": "First description", "styles": [] },
                "second": { "description": "Second description", "styles": [] }
              },
              "layers": { "roads": { "source": "roads", "styleGroups": ["first", "second"] } }
            }
            """);
        var store = new ConfigurationModelStore([new FakeVectorProvider()], new FixedSecretResolver());
        var model = await store.BuildAsync([config]);
        var sheet = model.StyleSheets["roads-default"];
        Assert.Equal("roads merged styles", sheet.Name);
        Assert.NotNull(sheet.Description);
        Assert.Equal("First description", sheet.Rules[0].Description);
        Assert.Equal("Second description", sheet.Rules[1].Description);
        Assert.Equal(new[] { "first", "second" },
            System.Linq.Enumerable.Select(model.StyleMigrationDiagnostics, item => item.SourceId));
    }

    /// <summary>运行时使用捕获的 SLD 内容，并拒绝错误图层及重名引用。</summary>
    /// <param name="target">SLD 中声明的图层名称。</param>
    /// <param name="duplicate">是否同时声明同名 JSON 样式。</param>
    /// <param name="valid">该组合是否应成功构建。</param>
    [Theory]
    [InlineData("roads", false, true)]
    [InlineData("other", false, false)]
    [InlineData("roads", true, false)]
    public async Task CapturedSldResolvesOnlyUnambiguousMatchingLayer(string target, bool duplicate, bool valid)
    {
        CSharpDynamicCompiler.Load<NatashaDynamicCompiler>();
        var config = JObject.Parse("""
            {
              "resourceGroups": { "main": {} },
              "sources": { "roads": { "provider": "postgis", "connectionString": "x", "tableOrView": "roads" } },
              "layers": { "roads": { "resourceGroup": "main", "source": "roads", "styleGroups": ["sld-style"] } }
            }
            """);
        if (duplicate)
            config["styleGroups"] = JObject.Parse("""{"sld-style":{"styles":[]}}""");
        var xml = $"<StyledLayerDescriptor><Name>sld-style</Name><NamedLayer><Name>{target}</Name>" +
                  "<UserStyle><Name>user-style</Name><Description><Title>User title</Title><Abstract>User description</Abstract></Description>" +
                  "<FeatureTypeStyle><Name>features</Name><Description><Title>Feature title</Title></Description><Rule><LineSymbolizer><Stroke>" +
                  "<SvgParameter name='stroke'>#ff0000</SvgParameter></Stroke></LineSymbolizer>" +
                  "</Rule></FeatureTypeStyle></UserStyle></NamedLayer></StyledLayerDescriptor>";
        var files = new Dictionary<string, byte[]> { ["style.sld"] = System.Text.Encoding.UTF8.GetBytes(xml) };
        var store = new ConfigurationModelStore([new FakeVectorProvider()], new FixedSecretResolver());

        if (valid)
        {
            var model = await store.BuildAsync([config], sldFiles: files);
            try
            {
                Assert.Single(model.StyleSheets["roads-default"].Rules);
                Assert.Equal(2, model.StyleMigrationDiagnostics.Length);
                Assert.Equal("user-style", model.StyleMigrationDiagnostics[0].Name);
                Assert.Equal("User description", model.StyleMigrationDiagnostics[0].Description);
                Assert.Equal("features", model.StyleMigrationDiagnostics[1].Name);
                Assert.Equal("Feature title", model.StyleMigrationDiagnostics[1].Title);
            }
            finally
            {
                model.Sources.Dispose();
            }
        }
        else
        {
            var error = await Assert.ThrowsAsync<ModelValidationException>(() =>
                store.BuildAsync([config], sldFiles: files));
            Assert.Equal("layers.roads.styleGroups", error.Path);
        }
    }

    /// <summary>SLD 不同 FeatureTypeStyle 的 Else 规则只受自身规则集合影响。</summary>
    [Fact]
    public async Task CapturedSldPreservesIndependentElseScopes()
    {
        var config = JObject.Parse("""
            {
              "resourceGroups": { "main": {} },
              "sources": { "roads": { "provider": "postgis", "connectionString": "x", "tableOrView": "roads" } },
              "layers": { "roads": { "resourceGroup": "main", "source": "roads", "styleGroups": ["sld-style"] } }
            }
            """);
        const string xml = """
            <StyledLayerDescriptor><Name>sld-style</Name><NamedLayer><Name>roads</Name><UserStyle>
              <FeatureTypeStyle><Rule><Name>ordinary</Name></Rule></FeatureTypeStyle>
              <FeatureTypeStyle><Rule><Name>otherwise</Name><ElseFilter>true</ElseFilter></Rule></FeatureTypeStyle>
            </UserStyle></NamedLayer></StyledLayerDescriptor>
            """;
        var files = new Dictionary<string, byte[]> { ["style.sld"] = System.Text.Encoding.UTF8.GetBytes(xml) };
        var store = new ConfigurationModelStore([new FakeVectorProvider()], new FixedSecretResolver());
        var model = await store.BuildAsync([config], sldFiles: files);
        try
        {
            var matches = model.StyleSheets["roads-default"].MatchRules(
                new ExpressionContext(), new Zoom(1, ZoomUnits.Scale));
            Assert.Equal(new[] { "ordinary", "otherwise" }, System.Linq.Enumerable.Select(matches, rule => rule.Name));
        }
        finally
        {
            model.Sources.Dispose();
        }
    }

    /// <summary>显式样式表可引用 SLD，图层绑定和重名冲突在候选阶段验证。</summary>
    /// <param name="target">SLD 声明的目标图层。</param>
    /// <param name="duplicate">是否存在同名 JSON 规则。</param>
    /// <param name="expectedPath">失败时预期的配置字段路径；成功时为空。</param>
    [Theory]
    [InlineData("roads", false, null)]
    [InlineData("other", false, "layers.roads.availableStyles")]
    [InlineData("roads", true, "styleSheets.named.rules")]
    public async Task ExplicitStyleSheetResolvesSldAndValidatesTarget(
        string target, bool duplicate, string expectedPath)
    {
        var config = JObject.Parse("""
            {
              "resourceGroups": { "main": {} },
              "sources": { "roads": { "provider": "postgis", "connectionString": "x", "tableOrView": "roads" } },
              "styleSheets": { "named": { "rules": ["sld-style"] } },
              "layers": { "roads": { "resourceGroup": "main", "source": "roads",
                                     "availableStyles": ["named"], "defaultStyle": "named" } }
            }
            """);
        if (duplicate)
            config["styleGroups"] = JObject.Parse("""{"sld-style":{"styles":[]}}""");
        var xml = $"<StyledLayerDescriptor><Name>sld-style</Name><NamedLayer><Name>{target}</Name>" +
                  "<UserStyle><FeatureTypeStyle><Rule><Name>ordinary</Name></Rule></FeatureTypeStyle>" +
                  "</UserStyle></NamedLayer></StyledLayerDescriptor>";
        var files = new Dictionary<string, byte[]> { ["style.sld"] = System.Text.Encoding.UTF8.GetBytes(xml) };
        var store = new ConfigurationModelStore([new FakeVectorProvider()], new FixedSecretResolver());
        if (expectedPath != null)
        {
            var error = await Assert.ThrowsAsync<ModelValidationException>(() =>
                store.BuildAsync([config], sldFiles: files));
            Assert.Equal(expectedPath, error.Path);
            return;
        }

        var model = await store.BuildAsync([config], sldFiles: files);
        try
        {
            Assert.Equal("ordinary", Assert.Single(model.StyleSheets["named"].Rules).Name);
        }
        finally
        {
            model.Sources.Dispose();
        }
    }

    /// <summary>全局重名图层被拒绝并报告图层字段路径。</summary>
    [Fact]
    public async Task RejectsDuplicateLayerNamesAcrossDocuments()
    {
        var provider = new FakeVectorProvider { ThrowOnDispose = true };
        var otherProvider = new FakeVectorProvider("other");
        var store = new ConfigurationModelStore(
            [provider, otherProvider],
            new FixedSecretResolver());
        var first = JObject.Parse("""
            {
              "resourceGroups": { "main": {} },
              "sources": { "roads": { "provider": "postgis", "connectionString": "x", "tableOrView": "roads" } },
              "styleGroups": { "road-style": { "styles": [] } },
              "layers": { "a": { "resourceGroup": "main", "source": "roads", "styleGroups": ["road-style"] } }
            }
            """);
        var second = JObject.Parse("""
            {
              "layers": { "b": { "resourceGroup": "main", "source": "roads", "name": "a", "availableStyles": ["a-default"] } }
            }
            """);

        var exception = await Assert.ThrowsAsync<ModelValidationException>(() =>
            store.BuildAsync([first, second]));
        Assert.Equal("layers.b.name", exception.Path);
        Assert.Equal(1, provider.DisposeCount);
        Assert.Equal(1, otherProvider.DisposeCount);
    }

    /// <summary>数据源目录构建前的配置错误会释放候选独占的 Provider。</summary>
    [Fact]
    public async Task FailureBeforeCatalogCreationDisposesProvider()
    {
        var provider = new FakeVectorProvider { ThrowOnDispose = true };
        var otherProvider = new FakeVectorProvider("other");
        var store = new ConfigurationModelStore([provider, otherProvider], new FixedSecretResolver());
        var config = JObject.Parse("""{"sourceSecurity":{"allowedFileRoots":["relative"]}}""");

        await Assert.ThrowsAsync<ModelValidationException>(() => store.BuildAsync([config]));
        Assert.Equal(1, provider.DisposeCount);
        Assert.Equal(1, otherProvider.DisposeCount);
    }

    /// <summary>重复使用构建器会被拒绝，避免两个候选共享 Provider。</summary>
    [Fact]
    public async Task BuilderCannotReuseProvidersAcrossCandidates()
    {
        var provider = new FakeVectorProvider();
        var store = new ConfigurationModelStore([provider], new FixedSecretResolver());
        var model = await store.BuildAsync([new JObject()]);
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.BuildAsync([new JObject()]));
            Assert.Equal(0, provider.DisposeCount);
        }
        finally
        {
            model.Sources.Dispose();
        }
        Assert.Equal(1, provider.DisposeCount);
    }

    /// <summary>候选发现及后续打开数据源时均能使用宿主提供的 HTTP 工厂。</summary>
    [Fact]
    public async Task PassesHttpFactoryToSourceDiscoveryAndOpenContext()
    {
        var factory = new FakeHttpClientFactory();
        var provider = new FakeVectorProvider();
        var store = new ConfigurationModelStore([provider], new FixedSecretResolver(), new SourceRemoteClient(factory));
        var model = await store.BuildAsync([JObject.Parse("""
            {
              "sources": { "roads": { "provider": "postgis", "connectionString": "x", "tableOrView": "roads" } },
              "styleGroups": { "road-style": { "styles": [] } },
              "layers": { "roads": { "source": "roads", "styleGroups": ["road-style"] } }
            }
            """)]);
        try
        {
            Assert.NotNull(provider.DiscoveryRemoteClient);
            Assert.Same(provider.DiscoveryRemoteClient, model.Sources.CreateOpenContext("roads").RemoteClient);
        }
        finally
        {
            model.Sources.Dispose();
        }
    }

    /// <summary>不提供源网格的瓦片 Reader 在候选构建阶段被拒绝，并返回数据源字段路径。</summary>
    [Fact]
    public async Task RejectsTileReaderWithoutSourceGrid()
    {
        var provider = new FakeTileProvider(false);
        var store = new ConfigurationModelStore([provider], new FixedSecretResolver());
        var error = await Assert.ThrowsAsync<ModelValidationException>(() => store.BuildAsync([TileConfiguration()]));
        Assert.Equal("sources.remote.provider", error.Path);
        Assert.Equal(1, provider.OpenCount);
        Assert.Equal(1, provider.ReaderDisposeCount);
        Assert.Equal(1, provider.DisposeCount);
    }

    /// <summary>多个图层共享瓦片源时只验证一次 Reader，并在候选成功后保留 Provider。</summary>
    [Fact]
    public async Task ValidatesSharedTileReaderOnceAndReleasesProbe()
    {
        var provider = new FakeTileProvider(true);
        var store = new ConfigurationModelStore([provider], new FixedSecretResolver());
        var model = await store.BuildAsync([TileConfiguration()]);
        Assert.Equal(1, provider.OpenCount);
        Assert.Equal(1, provider.ReaderDisposeCount);
        Assert.Equal(0, provider.DisposeCount);
        model.Sources.Dispose();
        Assert.Equal(1, provider.DisposeCount);
    }

    /// <summary>比例尺、矩阵索引、范围和坐标系不合法时在发布前返回对应字段路径。</summary>
    [Theory]
    [InlineData("nan", "sources.remote.gridSet")]
    [InlineData("negative", "sources.remote.gridSet")]
    [InlineData("name", "sources.remote.gridSet")]
    [InlineData("index", "sources.remote.gridSet")]
    [InlineData("bounds", "sources.remote.gridSet")]
    [InlineData("srid", "sources.remote.sourceSrid")]
    [InlineData("custom", "sources.remote.sourceSrid")]
    [InlineData("mismatch", "sources.remote.sourceSrid")]
    public async Task RejectsUnusableTileGrid(string mode, string expectedPath)
    {
        var provider = new FakeTileProvider(true) { GridMode = mode };
        var store = new ConfigurationModelStore([provider], new FixedSecretResolver());
        var error = await Assert.ThrowsAsync<ModelValidationException>(() => store.BuildAsync([TileConfiguration()]));
        Assert.Equal(expectedPath, error.Path);
        Assert.Equal(1, provider.ReaderDisposeCount);
        Assert.Equal(1, provider.DisposeCount);
    }

    /// <summary>探测 Reader 异步释放期间取消时，候选不能构建成功且资源仍被清理。</summary>
    [Fact]
    public async Task CancellationDuringTileProbeDisposalRejectsCandidate()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new FakeTileProvider(true)
        {
            OnReaderDispose = async () => { entered.SetResult(); await finish.Task; }
        };
        var store = new ConfigurationModelStore([provider], new FixedSecretResolver());
        using var cancellation = new CancellationTokenSource();
        var build = store.BuildAsync([TileConfiguration()], cancellation.Token);
        await entered.Task;
        cancellation.Cancel();
        finish.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => build);
        Assert.Equal(1, provider.ReaderDisposeCount);
        Assert.Equal(1, provider.DisposeCount);
    }

    /// <summary>底部起算网格的行号计算得到支持后可通过候选校验。</summary>
    [Fact]
    public async Task AcceptsBottomOriginTileGrid()
    {
        var provider = new FakeTileProvider(true) { GridMode = "bottom" };
        var model = await new ConfigurationModelStore([provider], new FixedSecretResolver())
            .BuildAsync([TileConfiguration()]);
        try { Assert.Equal(1, provider.ReaderDisposeCount); }
        finally { model.Sources.Dispose(); }
    }

    private static JObject TileConfiguration() => JObject.Parse("""
        {
          "sourceSecurity": { "allowedRemoteEndpoints": [ "https://allowed.example/tiles/" ] },
          "remoteEndpointProfiles": { "ep": { "baseUri": "https://allowed.example/tiles/" } },
          "sources": { "remote": { "provider": "wmts", "endpointProfileId": "ep", "layer": "base", "style": "default",
                                    "matrixSet": "grid", "format": "png" } },
          "styleGroups": { "empty": { "styles": [] } },
          "layers": {
            "one": { "source": "remote", "styleGroups": ["empty"] },
            "two": { "source": "remote", "styleGroups": ["empty"] }
          }
        }
        """);

    /// <summary>旧 sourceTable/sourceSRID 被转为图层独立数据源标识。</summary>
    [Fact]
    public async Task ConvertsLegacyDatasetOverride()
    {
        var store = new ConfigurationModelStore(
            [new FakeVectorProvider()],
            new FixedSecretResolver());
        var model = await store.BuildAsync([JObject.Parse("""
            {
              "sources": {
                "roads": {
                  "provider": "postgis",
                  "connectionString": "Host=test;Database=map"
                }
              },
              "styleGroups": { "roads-style": { "styles": [] } },
              "layers": {
                "roads": {
                  "source": "roads",
                  "sourceTable": "roads_2026",
                  "sourceSRID": 3857,
                  "styleGroups": ["roads-style"]
                }
              }
            }
            """)]);

        Assert.Equal("roads__source", model.Layers["roads"].DataBinding.SourceId);
        var source = Assert.IsType<DatabaseSourceDefinition>(
            model.Sources.Sources["roads__source"]);
        Assert.Equal("roads_2026", source.TableOrView);
        Assert.Equal(3857, source.SourceSrid);
    }

    /// <summary>跨文档源引用及旧图层数据集覆盖独立解析，保持共享源和输入文档不变。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ResolvesCrossDocumentSourceAndDatasetOverride(bool sourceFirst)
    {
        var sourceDocument = JObject.Parse("""
            {"sources":{"shared":{"provider":"postgis","connectionString":"x","tableOrView":"original"}}}
            """);
        var layerDocument = JObject.Parse("""
            {"layers":{"base":{"source":"shared"},"override":{"source":"shared","sourceTable":"alternate","sourceSRID":3857}}}
            """);
        var documents = sourceFirst ? new[] { sourceDocument, layerDocument } : new[] { layerDocument, sourceDocument };
        var model = await new ConfigurationModelStore([new FakeVectorProvider()], new FixedSecretResolver())
            .BuildAsync(documents);
        try
        {
            Assert.Equal("shared", model.Layers["base"].DataBinding.SourceId);
            Assert.Equal("override__source", model.Layers["override"].DataBinding.SourceId);
            Assert.Equal("original", Assert.IsType<DatabaseSourceDefinition>(model.Sources.Sources["shared"]).TableOrView);
            var changed = Assert.IsType<DatabaseSourceDefinition>(model.Sources.Sources["override__source"]);
            Assert.Equal("alternate", changed.TableOrView);
            Assert.Equal(3857, changed.SourceSrid);
            Assert.Null(sourceDocument["sources"]["override__source"]);
            Assert.Equal("shared", layerDocument["layers"]["override"]["source"].Value<string>());
        }
        finally { model.Sources.Dispose(); }
    }

    /// <summary>自动生成的数据源标识不能覆盖配置中已有的数据源。</summary>
    [Fact]
    public async Task RejectsGeneratedDatasetOverrideCollision()
    {
        var config = JObject.Parse("""
            {
              "sources":{
                "shared":{"provider":"postgis","connectionString":"x","tableOrView":"original"},
                "roads__source":{"provider":"postgis","connectionString":"y","tableOrView":"existing"}
              },
              "layers":{"roads":{"source":"shared","sourceTable":"alternate"}}
            }
            """);
        var store = new ConfigurationModelStore([new FakeVectorProvider()], new FixedSecretResolver());
        var error = await Assert.ThrowsAsync<ModelValidationException>(() => store.BuildAsync([config]));
        Assert.Equal("layers.roads.source", error.Path);
    }

    /// <summary>数据库数据源支持 overlapOperator，非法值在候选阶段拒绝。</summary>
    [Fact]
    public async Task ParsesDatabaseOverlapOperatorAndRejectsInvalidValue()
    {
        var configuration = JObject.Parse("""
            {
              "sources": {
                "roads": {
                  "provider": "postgis",
                  "connectionString": "Host=test;Database=map",
                  "tableOrView": "roads",
                  "overlapOperator": "st_intersects"
                }
              },
              "layers": { "roads": { "source": "roads" } }
            }
            """);
        var model = await new ConfigurationModelStore([new FakeVectorProvider()], new FixedSecretResolver())
            .BuildAsync([configuration]);
        try
        {
            var source = Assert.IsType<DatabaseSourceDefinition>(model.Sources.Sources["roads"]);
            Assert.Equal("ST_Intersects", source.OverlapOperator);
        }
        finally
        {
            model.Sources.Dispose();
        }

        configuration["sources"]["roads"]["overlapOperator"] = "&&&";
        var error = await Assert.ThrowsAsync<ModelValidationException>(() =>
            new ConfigurationModelStore([new FakeVectorProvider()], new FixedSecretResolver())
                .BuildAsync([configuration]));
        Assert.Equal("sources.roads.overlapOperator", error.Path);
    }

    /// <summary>旧图层 sourceOverlapOperator 被拒绝时给出可执行的迁移字段说明。</summary>
    [Fact]
    public async Task RejectsLegacySourceOverlapOperatorWithMigrationGuidance()
    {
        var configuration = JObject.Parse("""
            {
              "sources": {
                "roads": {
                  "provider": "postgis",
                  "connectionString": "Host=test;Database=map",
                  "tableOrView": "roads"
                }
              },
              "layers": {
                "roads": {
                  "source": "roads",
                  "sourceOverlapOperator": "ST_Intersects"
                }
              }
            }
            """);
        var error = await Assert.ThrowsAsync<ModelValidationException>(() =>
            new ConfigurationModelStore([new FakeVectorProvider()], new FixedSecretResolver())
                .BuildAsync([configuration]));
        Assert.Equal("layers.roads.sourceOverlapOperator", error.Path);
        Assert.Equal("migration", error.Code);
        Assert.Contains("sources.roads.overlapOperator", error.Message, StringComparison.Ordinal);
        Assert.Contains("ST_Intersects", error.Message, StringComparison.Ordinal);
    }

    /// <summary>尚未安全转换的旧过滤和源覆盖字段必须在候选阶段拒绝。</summary>
    [Theory]
    [InlineData("definitionFilter")]
    [InlineData("sourceWhere")]
    [InlineData("sourceWHERE")]
    [InlineData("sourceKey")]
    [InlineData("sourceUnsupported")]
    public async Task RejectsUnconvertedLegacySourceFields(string field)
    {
        var layer = new JObject { ["source"] = "roads", [field] = "configured-value" };
        var config = new JObject
        {
            ["sources"] = JObject.Parse("""{"roads":{"provider":"postgis","connectionString":"x","tableOrView":"roads"}}"""),
            ["layers"] = new JObject { ["roads"] = layer }
        };
        var error = await Assert.ThrowsAsync<ModelValidationException>(() =>
            new ConfigurationModelStore([new FakeVectorProvider()], new FixedSecretResolver()).BuildAsync([config]));
        var expectedField = field.Equals("sourceWHERE", StringComparison.OrdinalIgnoreCase)
            ? "sourceWhere"
            : field;
        Assert.Equal($"layers.roads.{expectedField}", error.Path);
    }

    /// <summary>固定过滤只来自 sourceWhere，并在候选阶段验证。</summary>
    [Fact]
    public async Task ValidatedFixedFiltersArePreservedPerLayer()
    {
        var provider = new FakeVectorProvider { SupportsFixedFiltering = true };
        var config = JObject.Parse("""
            {
              "sources":{"roads":{"provider":"postgis","connectionString":"x","tableOrView":"roads"}},
              "layers":{
                "restricted":{"source":"roads","sourceWhere":"kind = 1"},
                "other":{"source":"roads"}
              }
            }
            """);
        var model = await new ConfigurationModelStore([provider], new FixedSecretResolver()).BuildAsync([config]);
        try
        {
            Assert.Equal("kind = 1", model.Layers["restricted"].DataBinding.FixedFilter);
            Assert.Null(model.Layers["other"].DataBinding.FixedFilter);
            Assert.Equal(1, provider.FixedFilterChecks);
        }
        finally { model.Sources.Dispose(); }
    }

    /// <summary>旧图层字段及 ID 覆盖只影响对应数据集，保留源字段限制。</summary>
    [Fact]
    public async Task LegacySourcePropertyOverridesCreateIndependentDataset()
    {
        var provider = new FakeVectorProvider { SupportsProperties = true };
        var config = JObject.Parse("""
            {
              "sources":{"roads":{"provider":"postgis","connectionString":"x","tableOrView":"roads"}},
              "layers":{
                "limited":{"source":"roads","sourceId":"gid","sourceProperties":["name","kind"]},
                "original":{"source":"roads"}
              }
            }
            """);
        var model = await new ConfigurationModelStore([provider], new FixedSecretResolver()).BuildAsync([config]);
        try
        {
            var limited = Assert.IsType<DatabaseSourceDefinition>(model.Sources.Sources["limited__source"]);
            Assert.Equal("gid", limited.IdColumn);
            Assert.Equal(new[] { "name", "kind" }, limited.Properties);
            var original = Assert.IsType<DatabaseSourceDefinition>(model.Sources.Sources["roads"]);
            Assert.Empty(original.Properties);
            Assert.Null(original.IdColumn);
        }
        finally { model.Sources.Dispose(); }
    }

    /// <summary>未声明属性投影能力的 Provider 不能丢弃字段限制后发布。</summary>
    [Fact]
    public async Task SourcePropertiesRequireProviderSupport()
    {
        var config = JObject.Parse("""
            {
              "sources":{"roads":{"provider":"postgis","connectionString":"x","tableOrView":"roads",
                                  "id":"gid","properties":["name"]}},
              "layers":{"roads":{"source":"roads"}}
            }
            """);
        var error = await Assert.ThrowsAsync<ModelValidationException>(() =>
            new ConfigurationModelStore([new FakeVectorProvider()], new FixedSecretResolver()).BuildAsync([config]));
        Assert.Equal("sources.roads.properties", error.Path);
    }

    /// <summary>合成数据集失败时，错误映射回原图层字段而非内部生成的标识。</summary>
    [Fact]
    public async Task UnsupportedSourcePropertyOverrideReportsOriginalField()
    {
        var config = JObject.Parse("""
            {
              "sources":{"roads":{"provider":"postgis","connectionString":"x","tableOrView":"roads"}},
              "layers":{"limited":{"source":"roads","sourceId":"gid","sourceProperties":["name"]}}
            }
            """);
        var error = await Assert.ThrowsAsync<ModelValidationException>(() =>
            new ConfigurationModelStore([new FakeVectorProvider()], new FixedSecretResolver()).BuildAsync([config]));
        Assert.Equal("layers.limited.sourceProperties", error.Path);
    }

    /// <summary>图层覆盖继承的无效源字段仍报告原数据源路径，不暴露内部合成标识。</summary>
    [Fact]
    public async Task InvalidInheritedSourceFieldReportsOriginalSourcePath()
    {
        var config = JObject.Parse("""
            {
              "sources":{"roads":{"provider":"postgis","connectionString":"x","table":"roads","schema":" "}},
              "layers":{"limited":{"source":"roads","sourceTable":"alternate"}}
            }
            """);
        var error = await Assert.ThrowsAsync<ModelValidationException>(() =>
            new ConfigurationModelStore([new FakeVectorProvider()], new FixedSecretResolver()).BuildAsync([config]));
        Assert.Equal("sources.roads.schema", error.Path);
    }

    /// <summary>重复字段和缺失 ID 不能通过数据源覆盖发布。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InvalidSourceProjectionReportsLayerField(bool duplicate)
    {
        var layer = new JObject
        {
            ["source"] = "roads",
            ["sourceProperties"] = duplicate ? new JArray("name", "NAME") : new JArray("name")
        };
        if (duplicate) layer["sourceId"] = "gid";
        var config = new JObject
        {
            ["sources"] = JObject.Parse("""{"roads":{"provider":"postgis","connectionString":"x","tableOrView":"roads"}}"""),
            ["layers"] = new JObject { ["limited"] = layer }
        };
        var error = await Assert.ThrowsAsync<ModelValidationException>(() =>
            new ConfigurationModelStore([new FakeVectorProvider { SupportsProperties = true }], new FixedSecretResolver())
                .BuildAsync([config]));
        Assert.Equal("layers.limited.sourceProperties", error.Path);
    }

    /// <summary>非法旧覆盖不能被当作未配置而静默忽略。</summary>
    [Theory]
    [InlineData("sourceId")]
    [InlineData("sourceTable")]
    [InlineData("sourceGeometry")]
    [InlineData("sourceSRID")]
    public async Task InvalidLegacyOverrideReportsOriginalField(string field)
    {
        var layer = new JObject { ["source"] = "roads", [field] = field == "sourceSRID" ? "bad" : " " };
        var config = new JObject
        {
            ["sources"] = JObject.Parse("""{"roads":{"provider":"postgis","connectionString":"x","tableOrView":"roads"}}"""),
            ["layers"] = new JObject { ["roads"] = layer }
        };
        var error = await Assert.ThrowsAsync<ModelValidationException>(() =>
            new ConfigurationModelStore([new FakeVectorProvider()], new FixedSecretResolver()).BuildAsync([config]));
        Assert.Equal($"layers.roads.{field}", error.Path);
    }

    /// <summary>旧矢量和栅格图层省略样式或使用空样式组时保持空绘制样式。</summary>
    [Theory]
    [InlineData(SourceDataKind.Vector, "missing")]
    [InlineData(SourceDataKind.Vector, "empty")]
    [InlineData(SourceDataKind.Vector, "null")]
    [InlineData(SourceDataKind.Raster, "missing")]
    [InlineData(SourceDataKind.Raster, "empty")]
    [InlineData(SourceDataKind.Raster, "null")]
    public async Task StylelessLegacyNonTileLayerUsesEmptyStyle(SourceDataKind kind, string groupMode)
    {
        var provider = new FakeVectorProvider(kind == SourceDataKind.Raster ? "gdal" : "postgis") { Kind = kind };
        var layer = new JObject { ["source"] = "roads", ["name"] = "roads" };
        if (groupMode == "empty") layer["styleGroups"] = new JArray();
        else if (groupMode == "null") layer["styleGroups"] = JValue.CreateNull();
        var file = Path.Combine(AppContext.BaseDirectory, "fixtures", "tiny-cog.tif");
        var source = kind == SourceDataKind.Raster
            ? new JObject { ["provider"] = "gdal", ["file"] = file }
            : JObject.Parse("""{"provider":"postgis","connectionString":"x","tableOrView":"roads"}""");
        var config = new JObject
        {
            ["sourceSecurity"] = new JObject { ["allowedFileRoots"] = new JArray(Path.GetDirectoryName(file)) },
            ["sources"] = new JObject { ["roads"] = source },
            ["layers"] = new JObject { ["roads"] = layer }
        };
        var model = await new ConfigurationModelStore([provider], new FixedSecretResolver()).BuildAsync([config]);
        try
        {
            var definition = model.Layers["roads"];
            Assert.Equal("roads-default", definition.DefaultStyleSheetId);
            Assert.Empty(model.StyleSheets[definition.DefaultStyleSheetId].Rules);
        }
        finally { model.Sources.Dispose(); }
    }

    /// <summary>显式样式配置错误不能被旧配置默认样式掩盖。</summary>
    [Theory]
    [InlineData("available", "layers.roads.availableStyles")]
    [InlineData("default", "layers.roads.defaultStyle")]
    public async Task RejectsMalformedExplicitStyles(string mode, string expectedPath)
    {
        var layer = new JObject { ["source"] = "roads" };
        if (mode == "available")
        {
            layer["styleGroups"] = new JArray();
            layer["availableStyles"] = "invalid";
        }
        else layer["defaultStyle"] = "missing";
        var config = new JObject
        {
            ["sources"] = JObject.Parse("""{"roads":{"provider":"postgis","connectionString":"x","tableOrView":"roads"}}"""),
            ["layers"] = new JObject { ["roads"] = layer }
        };
        var store = new ConfigurationModelStore([new FakeVectorProvider()], new FixedSecretResolver());
        var error = await Assert.ThrowsAsync<ModelValidationException>(() => store.BuildAsync([config]));
        Assert.Equal(expectedPath, error.Path);
    }

    /// <summary>排序配置只能在 Provider 声明支持时发布。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OrderByRequiresProviderSupport(bool supportsOrder)
    {
        var provider = new FakeVectorProvider { SupportsOrdering = supportsOrder };
        var config = JObject.Parse("""
            {
              "sources":{"roads":{"provider":"postgis","connectionString":"x","tableOrView":"roads"}},
              "layers":{"roads":{"source":"roads","orderBy":"name asc"}}
            }
            """);
        var store = new ConfigurationModelStore([provider], new FixedSecretResolver());
        if (!supportsOrder)
        {
            var error = await Assert.ThrowsAsync<ModelValidationException>(() => store.BuildAsync([config]));
            Assert.Equal("layers.roads.orderBy", error.Path);
            return;
        }
        var model = await store.BuildAsync([config]);
        try { Assert.Equal("name asc", model.Layers["roads"].DataBinding.QueryOptions.OrderBy); }
        finally { model.Sources.Dispose(); }
    }

    /// <summary>无法确定源坐标系时不能发布图层并将坐标误当作请求坐标。</summary>
    [Fact]
    public async Task RejectsReferencedSourceWithoutSrid()
    {
        var config = JObject.Parse("""
            {
              "sources":{"roads":{"provider":"postgis","connectionString":"x","tableOrView":"roads"}},
              "layers":{"roads":{"source":"roads"}}
            }
            """);
        var store = new ConfigurationModelStore([new FakeVectorProvider { MissingSrid = true }], new FixedSecretResolver());
        var error = await Assert.ThrowsAsync<ModelValidationException>(() => store.BuildAsync([config]));
        Assert.Equal("sources.roads.sourceSrid", error.Path);
    }

    /// <summary>请求过滤不能写入图层配置，必须从请求接口传入。</summary>
    [Fact]
    public async Task ConfiguredFilterMustComeFromRequest()
    {
        var layer = new JObject
        {
            ["source"] = "roads",
            ["filter"] = """{"Field":"kind","Operator":"Equal","Value":1}"""
        };
        var config = new JObject
        {
            ["sources"] = JObject.Parse("""{"roads":{"provider":"postgis","connectionString":"x","tableOrView":"roads"}}"""),
            ["layers"] = new JObject { ["roads"] = layer }
        };
        var store = new ConfigurationModelStore([new FakeVectorProvider()], new FixedSecretResolver());
        var error = await Assert.ThrowsAsync<ModelValidationException>(() => store.BuildAsync([config]));
        Assert.Equal("layers.roads.filter", error.Path);
        Assert.Equal("unsupported", error.Code);
    }

    /// <summary>图层和组的可见范围按指定单位与半开边界进入运行时模型。</summary>
    [Fact]
    public async Task ParsesLayerAndGroupVisibleLimits()
    {
        var config = JObject.Parse("""
            {
              "sources":{"roads":{"provider":"postgis","connectionString":"x","tableOrView":"roads"}},
              "layers":{"roads":{"source":"roads","visibleLimit":{"units":"scale","min":1000,"max":2000}}},
              "layerGroups":{"group":{"layers":["roads"],"visibleLimit":{"units":"matrix","min":2,"max":5}}}
            }
            """);
        var model = await new ConfigurationModelStore([new FakeVectorProvider()], new FixedSecretResolver())
            .BuildAsync([config]);
        try
        {
            Assert.Equal(new VisibleLimit(VisibleLimitUnits.Scale, 1000, 2000), model.Layers["roads"].VisibleLimit);
            Assert.Equal(new VisibleLimit(VisibleLimitUnits.Matrix, 2, 5), model.Groups["group"].VisibleLimit);
        }
        finally { model.Sources.Dispose(); }
    }

    /// <summary>无效范围或未知字段在发布前返回可定位路径。</summary>
    [Theory]
    [InlineData("""{"units":"unknown","min":1}""", "layers.roads.visibleLimit.units")]
    [InlineData("""{"units":"scale","min":5,"max":2}""", "layers.roads.visibleLimit")]
    [InlineData("""{"units":"scale","min":"bad"}""", "layers.roads.visibleLimit.min")]
    [InlineData("""{"units":"scale","minimum":1}""", "layers.roads.visibleLimit.minimum")]
    public async Task RejectsInvalidVisibleLimits(string rawLimit, string expectedPath)
    {
        var layer = new JObject { ["source"] = "roads", ["visibleLimit"] = JObject.Parse(rawLimit) };
        var config = new JObject
        {
            ["sources"] = JObject.Parse("""{"roads":{"provider":"postgis","connectionString":"x","tableOrView":"roads"}}"""),
            ["layers"] = new JObject { ["roads"] = layer }
        };
        var error = await Assert.ThrowsAsync<ModelValidationException>(() =>
            new ConfigurationModelStore([new FakeVectorProvider()], new FixedSecretResolver()).BuildAsync([config]));
        Assert.Equal(expectedPath, error.Path);
    }

    /// <summary>显式样式不会生成未使用的旧默认样式，也不会与同名样式表冲突。</summary>
    [Fact]
    public async Task ExplicitStylesDoNotCreateUnusedLegacyDefault()
    {
        var config = JObject.Parse("""
            {
              "sources": {"roads":{"provider":"postgis","connectionString":"x","tableOrView":"roads"}},
              "styleSheets": {"roads-default":{"rules":[]}},
              "layers": {"roads":{"source":"roads","styleGroups":[],"availableStyles":["roads-default"],"defaultStyle":"roads-default"}}
            }
            """);
        var model = await new ConfigurationModelStore([new FakeVectorProvider()], new FixedSecretResolver()).BuildAsync([config]);
        try { Assert.Equal("roads-default", model.Layers["roads"].DefaultStyleSheetId); }
        finally { model.Sources.Dispose(); }
    }

    /// <summary>显式样式列表不能引用另一图层自动生成的旧默认样式。</summary>
    [Fact]
    public async Task ExplicitStylesCannotReferenceAnotherLayersImplicitDefault()
    {
        var config = JObject.Parse("""
            {
              "sources": {"roads":{"provider":"postgis","connectionString":"x","tableOrView":"roads"}},
              "layers": {
                "a":{"source":"roads"},
                "b":{"source":"roads","availableStyles":["a-default"],"defaultStyle":"a-default"}
              }
            }
            """);
        var provider = new FakeVectorProvider();
        var store = new ConfigurationModelStore([provider], new FixedSecretResolver());
        var error = await Assert.ThrowsAsync<ModelValidationException>(() => store.BuildAsync([config]));
        Assert.Equal("layers.b.availableStyles", error.Path);
        Assert.Equal(1, provider.DisposeCount);
    }

    /// <summary>显式样式可以跨文档引用，定义与引用的输入顺序不影响候选解析。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExplicitStyleReferencesWorkAcrossDocuments(bool definitionsFirst)
    {
        var definitions = JObject.Parse("""{"styleSheets":{"published":{"rules":[]}}}""");
        var layers = JObject.Parse("""
            {
              "sources": {"roads":{"provider":"postgis","connectionString":"x","tableOrView":"roads"}},
              "layers": {"roads":{"source":"roads","availableStyles":["published"],"defaultStyle":"published"}}
            }
            """);
        var documents = definitionsFirst ? new[] { definitions, layers } : new[] { layers, definitions };
        var model = await new ConfigurationModelStore([new FakeVectorProvider()], new FixedSecretResolver())
            .BuildAsync(documents);
        try { Assert.Equal("published", model.Layers["roads"].DefaultStyleSheetId); }
        finally { model.Sources.Dispose(); }
    }

    /// <summary>与旧路径不等价的名称、样式字段或不可表示的默认样式冲突在候选阶段拒绝。</summary>
    [Theory]
    [InlineData("name", "layers.roads.name")]
    [InlineData("no-default", "layers.roads.defaultStyle")]
    [InlineData("bad-groups", "layers.roads.styleGroups")]
    [InlineData("collision", "layers.roads")]
    [InlineData("empty-available", "layers.roads.availableStyles")]
    public async Task RejectsNonEquivalentLegacyStyles(string mode, string expectedPath)
    {
        var layer = new JObject { ["source"] = "roads" };
        var config = new JObject
        {
            ["sources"] = JObject.Parse("""{"roads":{"provider":"postgis","connectionString":"x","tableOrView":"roads"}}"""),
            ["styleSheets"] = JObject.Parse("""{"roads-default":{"rules":[]}}"""),
            ["layers"] = new JObject { ["roads"] = layer }
        };
        if (mode == "name")
        {
            config.Remove("styleSheets");
            layer["name"] = "display-roads";
        }
        else if (mode == "no-default") layer["availableStyles"] = new JArray("roads-default");
        else if (mode == "bad-groups")
        {
            layer["availableStyles"] = new JArray("roads-default");
            layer["defaultStyle"] = "roads-default";
            layer["styleGroups"] = 3;
        }
        else if (mode == "empty-available") layer["availableStyles"] = new JArray();
        var store = new ConfigurationModelStore([new FakeVectorProvider()], new FixedSecretResolver());
        var error = await Assert.ThrowsAsync<ModelValidationException>(() => store.BuildAsync([config]));
        Assert.Equal(expectedPath, error.Path);
    }

    private sealed class FakeTileProvider(bool spatial) : ISourceProvider, IDisposable
    {
        public int OpenCount { get; private set; }
        public int ReaderDisposeCount { get; private set; }
        public int DisposeCount { get; private set; }
        public string GridMode { get; init; }
        public Func<ValueTask> OnReaderDispose { get; init; }
        public string ProviderId => "wmts";
        public SourceDataKind DataKind => SourceDataKind.Tile;
        public Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
            CancellationToken cancellationToken) => Task.FromResult(new SourceInfo
            {
                Srid = GridMode is "srid" or "custom" ? 999999 : GridMode == "mismatch" ? 3857 : 4326,
                Extent = new ModelExtent(0, 0, 1, 1), Format = "png", GridSet = "grid"
            });
        public Task<ISourceReader> OpenAsync(SourceDefinition definition, SourceInfo info,
            SourceOpenContext context, CancellationToken cancellationToken)
        {
            OpenCount++;
            return Task.FromResult<ISourceReader>(spatial ? new SpatialReader(this, info) : new Reader(this, info));
        }
        public void Dispose() => DisposeCount++;

        private class Reader(FakeTileProvider owner, SourceInfo info) : ITileReader
        {
            public SourceInfo Info => info;
            public Task<ImageData> ReadAsync(TileReadRequest request, CancellationToken cancellationToken) =>
                Task.FromResult<ImageData>(null);
            public async ValueTask DisposeAsync()
            {
                owner.ReaderDisposeCount++;
                if (owner.OnReaderDispose != null) await owner.OnReaderDispose();
            }
        }

        private sealed class SpatialReader : Reader, ISpatialTileReader
        {
            private readonly FakeTileProvider _owner;

            public SpatialReader(FakeTileProvider owner, SourceInfo info) : base(owner, info)
            {
                _owner = owner;
                GridSet = new GridSet { Name = "grid", SRID = info.Srid.Value, TileWidth = 256, TileHeight = 256,
                    YBaseToggle = owner.GridMode == "bottom",
                    Extent = owner.GridMode == "bounds" ? new Envelope(0, 0, 0, 1) : new Envelope(0, 1, 0, 1) };
                var grid = new Grid(0) { Name = "0", Resolution = 1,
                    ScaleDenominator = owner.GridMode == "nan" ? double.NaN : owner.GridMode == "negative" ? -1 : 1,
                    NumTilesWidth = 1, NumTilesHeight = 1 };
                GridSet.AppendGrid(grid);
                if (owner.GridMode == "name") grid.Name = "other";
                if (owner.GridMode == "index") grid.ScaleDenominator = 2;
            }
            public GridSet GridSet { get; }
            public ProjNet.CoordinateSystems.CoordinateSystem CoordinateSystem =>
                _owner.GridMode == "srid" ? null : CoordinateReferenceSystem.Get(4326);
        }
    }

    private sealed class FixedSecretResolver : ISecretResolver
    {
        public Task<string> ResolveAsync(string secretRef, CancellationToken cancellationToken = default)
        {
            return Task.FromResult("secret");
        }
    }

    private sealed class FakeVectorProvider(string providerId = "postgis") : ISourceProvider, IDisposable
    {
        public int DisposeCount { get; private set; }
        public bool ThrowOnDispose { get; init; }
        public ISourceRemoteClient DiscoveryRemoteClient { get; private set; }
        public SourceDataKind Kind { get; init; } = SourceDataKind.Vector;
        public bool SupportsOrdering { get; init; }
        public bool SupportsFiltering { get; init; }
        public bool SupportsFixedFiltering { get; init; }
        public bool SupportsProperties { get; init; }
        public bool MissingSrid { get; init; }
        public int FixedFilterChecks { get; private set; }
        public string ProviderId => providerId;
        public SourceDataKind DataKind => Kind;
        public bool SupportsOrderBy => SupportsOrdering;
        public bool SupportsRequestFilter => SupportsFiltering;
        public void ValidateRequestFilter(string filter)
        {
            try { JObject.Parse(filter); }
            catch (Newtonsoft.Json.JsonException exception)
            {
                throw new ArgumentException("Invalid filter.", exception);
            }
        }
        public bool SupportsFixedFilter => SupportsFixedFiltering;
        public bool SupportsSourceProperties => SupportsProperties;
        public void ValidateFixedFilter(string filter, SourceInfo info)
        {
            if (string.IsNullOrWhiteSpace(filter)) throw new ArgumentException("filter is empty");
            FixedFilterChecks++;
        }

        public void Dispose()
        {
            DisposeCount++;
            if (ThrowOnDispose) throw new InvalidOperationException("Simulated disposal failure.");
        }

        public Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
            CancellationToken cancellationToken)
        {
            DiscoveryRemoteClient = context.RemoteClient;
            var srid = definition is DatabaseSourceDefinition database
                ? database.SourceSrid ?? 4326
                : 4326;
            return Task.FromResult(new SourceInfo
            {
                Srid = MissingSrid ? null : srid,
                Extent = new ModelExtent(0, 0, 10, 10),
                Format = "postgis"
            });
        }

        public Task<ISourceReader> OpenAsync(SourceDefinition definition, SourceInfo info,
            SourceOpenContext context, CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }
    }

    private sealed class FakeHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }
}
