using System;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;
using ZMap.Configuration;
using ZMap.Configuration.Migration;
using ZMap.Model;
using ZMap.Source;

namespace ZServer.Tests;

/// <summary>验证旧配置导出与 V2 运行时读取语义一致。</summary>
public class LegacyConfigurationConverterTests
{
    private const string LegacyJson = """
        {
          "sources": {
            "db": {"provider":"postgis","connectionString":"Host=example;Password=secret"},
            "unused": {"provider":"shapefile","file":"unused.shp"}
          },
          "styleGroups": {
            "base": {"styles":[{"type":"fill","color":"#ff0000"}]},
            "outline": {"styles":[{"type":"line","width":2}]}
          },
          "layers": {
            "roads": {"source":"db","sourceTable":"roads","sourceGeometry":"geom",
              "sourceSRID":4326,"sourceWhere":"deleted = false","styleGroups":["base","outline"]}
          }
        }
        """;

    [Fact]
    public async Task ConvertsAndBuildsRepresentativeConfiguration()
    {
        var input = JObject.Parse(LegacyJson);
        var output = LegacyConfigurationConverter.Convert(input);
        Assert.Equal("db", (string)input["layers"]["roads"]["source"]);
        Assert.Equal("roads__source", (string)output["layers"]["roads"]["source"]);
        Assert.Equal("Host=example;Password=secret", (string)output["sources"]["roads__source"]["connectionString"]);
        Assert.NotNull(output["sources"]["unused"]);
        Assert.Null(output["layers"]["roads"]["sourceTable"]);
        Assert.Equal("deleted = false", (string)output["layers"]["roads"]["sourceWhere"]);
        Assert.Equal(new[] { "base", "outline" }, output["styleSheets"]["roads-default"]["rules"].ToObject<string[]>());
        Assert.Equal("roads-default", (string)output["layers"]["roads"]["defaultStyle"]);

        var model = await new ConfigurationModelStore([new FakeProvider()], new FakeSecrets()).BuildAsync([output]);
        try
        {
            Assert.Equal("deleted = false", model.Layers["roads"].DataBinding.FixedFilter);
            Assert.Equal(2, model.StyleSheets["roads-default"].Rules.Length);
            Assert.Equal("roads", Assert.IsType<DatabaseSourceDefinition>(
                model.Sources.Sources["roads__source"]).TableOrView);
        }
        finally { model.Sources.Dispose(); }
    }

    [Theory]
    [InlineData("""{"sources":{},"layers":{"roads":{"source":"missing"}}}""", "layers.roads.source")]
    [InlineData("""{"sources":{"s":{"provider":"shapefile","file":"a.shp"}},"layers":{"roads":{"source":"s","sourceTable":"t"}}}""", "layers.roads.sourceTable")]
    [InlineData("""{"sources":{"s":{"provider":"postgis","connectionString":"secret"}},"styleGroups":{"x":{"styles":[{"type":"fill","width":1}]}}}""", "styleGroups.x.styles[0].width")]
    [InlineData("""{"sources":{"s":{"provider":"postgis","connectionString":"secret"}},"layers":{"r":{"source":"s","definitionFilter":"secret"}}}""", "layers.r.definitionFilter")]
    [InlineData("""{"sources":{"r__source":{"provider":"postgis"}},"layers":{"r":{"source":"r__source","sourceTable":"other"}}}""", "layers.r.source")]
    [InlineData("""{"sources":{"s":{"provider":"postgis"}},"layers":{"r":{"source":"s","availableStyles":["missing"],"defaultStyle":"missing"}}}""", "layers.r.availableStyles")]
    public void ReportsSafeFieldPaths(string json, string expectedPath)
    {
        var error = Assert.Throws<LegacyConfigurationConversionException>(() =>
            LegacyConfigurationConverter.Convert(JObject.Parse(json)));
        Assert.Equal(expectedPath, error.Path);
        Assert.DoesNotContain("secret", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PreservesExternalSldReferenceWithoutReadingFiles()
    {
        var input = JObject.Parse("""
            {"sources":{"s":{"provider":"shapefile","file":"not-present.shp"}},
             "layers":{"roads":{"source":"s","styleGroups":["external-sld"]}}}
            """);
        var output = LegacyConfigurationConverter.Convert(input);
        Assert.Equal("external-sld", (string)output["styleSheets"]["roads-default"]["rules"][0]);
    }

    private sealed class FakeSecrets : ISecretResolver
    {
        public Task<string> ResolveAsync(string secretRef, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("No secret resolution is required.");
    }

    private sealed class FakeProvider : ISourceProvider
    {
        public string ProviderId => "postgis";
        public SourceStorageKind StorageKind => SourceStorageKind.Database;
        public SourceDataKind DataKind => SourceDataKind.Vector;
        public bool SupportsFixedFilter => true;
        public void ValidateFixedFilter(string filter, SourceInfo info) { }
        public Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
            CancellationToken cancellationToken) => Task.FromResult(new SourceInfo
            {
                Srid = 4326, Extent = new ModelExtent(0, 0, 1, 1), Format = "postgis"
            });
        public Task<ISourceReader> OpenAsync(SourceDefinition definition, SourceInfo info,
            SourceOpenContext context, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
