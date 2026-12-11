using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;
using ZMap.Model;
using ZMap.Source;
using ZServer.Model;
using ZServer.Secrets;

namespace ZServer.Tests;

/// <summary>验证新旧混合配置构建为 V2 配置模型。</summary>
public class ConfigurationModelTests
{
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
        Assert.Equal("roads", model.Layers["roads"].DataBinding.SourceId);
        Assert.Equal("roads-default", model.Layers["roads"].DefaultStyleSheetId);
        Assert.Equal("main", model.Groups["transport"].ResourceGroupId);
    }

    /// <summary>全局重名图层被拒绝并报告图层字段路径。</summary>
    [Fact]
    public async Task RejectsDuplicateLayerNamesAcrossDocuments()
    {
        var store = new ConfigurationModelStore(
            [new FakeVectorProvider()],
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
    }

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

    private sealed class FixedSecretResolver : ISecretResolver
    {
        public Task<string> ResolveAsync(string secretRef, CancellationToken cancellationToken = default)
        {
            return Task.FromResult("secret");
        }
    }

    private sealed class FakeVectorProvider : ISourceProvider
    {
        public string ProviderId => "postgis";
        public SourceDataKind DataKind => SourceDataKind.Vector;

        public Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
            CancellationToken cancellationToken)
        {
            var srid = definition is DatabaseSourceDefinition database
                ? database.SourceSrid ?? 4326
                : 4326;
            return Task.FromResult(new SourceInfo
            {
                Srid = srid,
                Extent = new ModelExtent(0, 0, 10, 10),
                Format = "postgis"
            });
        }

        public Task<ISourceReader> OpenAsync(SourceDefinition definition, SourceInfo info,
            SourceOpenContext context, CancellationToken cancellationToken)
        {
            throw new System.NotSupportedException();
        }
    }
}
