using System.Threading.Tasks;
using NetTopologySuite.Geometries;
using Newtonsoft.Json.Linq;
using Xunit;
using ZMap.Style;
using ZMap.Configuration.Stores;

namespace ZServer.Tests;

/// <summary>
/// 验证 Symbolizer 级几何适用性及其快照复制行为。
/// </summary>
public class GeometryApplicabilityTests
{
    /// <summary>
    /// 未配置几何适用性时，符号器适用于所有几何类别。
    /// </summary>
    [Fact]
    public void MissingApplicabilityDoesNotRestrictGeometry()
    {
        var symbolizer = new FillSymbolizer();

        Assert.True(symbolizer.AppliesTo(new Point(0, 0)));
        Assert.True(symbolizer.AppliesTo(new LineString([new Coordinate(0, 0), new Coordinate(1, 1)])));
        Assert.True(symbolizer.AppliesTo(CreatePolygon()));
    }

    /// <summary>
    /// 可组合的几何适用性只匹配配置的几何类别。
    /// </summary>
    [Fact]
    public void ConfiguredApplicabilityMatchesSelectedCategories()
    {
        var symbolizer = new LineSymbolizer
        {
            GeometryApplicability = GeometryApplicability.Line | GeometryApplicability.Polygon
        };

        Assert.False(symbolizer.AppliesTo(new Point(0, 0)));
        Assert.True(symbolizer.AppliesTo(new LineString([new Coordinate(0, 0), new Coordinate(1, 1)])));
        Assert.True(symbolizer.AppliesTo(CreatePolygon()));
    }

    /// <summary>
    /// 复制符号器时保留几何适用性。
    /// </summary>
    [Fact]
    public void ClonePreservesApplicability()
    {
        var symbolizer = new TextSymbolizer
        {
            GeometryApplicability = GeometryApplicability.Point
        };

        var clone = Assert.IsType<TextSymbolizer>(symbolizer.Clone());

        Assert.Equal(GeometryApplicability.Point, clone.GeometryApplicability);
    }

    /// <summary>
    /// 旧 JSON 样式配置可以设置 Symbolizer 级几何适用性。
    /// </summary>
    [Fact]
    public async Task LegacyJsonParsesSymbolizerApplicability()
    {
        var store = new StyleRuleStore();
        await store.RefreshAsync([
            JObject.Parse("""
            {
              "styleGroups": {
                "roads": {
                  "styles": [
                    {
                      "type": "line",
                      "geometryApplicability": ["Line", "Polygon"]
                    }
                  ]
                }
              }
            }
            """)
        ]);

        var rule = await store.FindAsync("roads");
        var line = Assert.IsType<LineSymbolizer>(Assert.Single(rule.Symbolizers));

        Assert.Equal(GeometryApplicability.Line | GeometryApplicability.Polygon,
            line.GeometryApplicability);
    }

    private static Polygon CreatePolygon()
    {
        return new Polygon(new LinearRing([
            new Coordinate(0, 0),
            new Coordinate(1, 0),
            new Coordinate(1, 1),
            new Coordinate(0, 0)
        ]));
    }
}
