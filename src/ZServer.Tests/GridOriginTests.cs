using NetTopologySuite.Geometries;
using Xunit;
using ZMap.TileGrid;

namespace ZServer.Tests;

/// <summary>验证源网格的顶部和底部起算方向与瓦片范围相互对应。</summary>
public class GridOriginTests
{
    /// <summary>同一地理位置在两种起算方向下对应正确行号，并能反推出相同范围。</summary>
    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public void TileCoordinatesAndBoundsRespectOrigin(bool bottomOrigin, int expectedRow)
    {
        var gridSet = new GridSet
        {
            Name = "test", SRID = 4326, Extent = new Envelope(0, 20, 0, 20),
            TileWidth = 10, TileHeight = 10, YBaseToggle = bottomOrigin
        };
        var grid = new Grid(0)
        {
            Name = "0", Resolution = 1, ScaleDenominator = 1, NumTilesWidth = 2, NumTilesHeight = 2
        };
        gridSet.AppendGrid(grid);

        var coordinate = gridSet.GetTileCoordForXyAndZ(5, 15, "0");
        Assert.Equal((0, expectedRow), (coordinate.X, coordinate.Y));
        var extent = gridSet.GetEnvelope("0", coordinate.X, coordinate.Y).Extent;
        Assert.True(extent.Contains(5, 15));
        var range = gridSet.GetGridArea(new Envelope(1, 9, 11, 19), grid);
        Assert.Equal((0, 0, expectedRow, expectedRow),
            (range.MinX, range.MaxX, range.MinY, range.MaxY));
        var levels = gridSet.GetGridAreas(new Envelope(1, 9, 11, 19), "0", "0");
        Assert.Equal((expectedRow, expectedRow), (levels[0].MinY, levels[0].MaxY));
    }

    /// <summary>视口边界与瓦片边界重合时不包含仅相切的右侧或下方瓦片。</summary>
    [Theory]
    [InlineData(false, 0, 10, 10, 20)]
    [InlineData(true, 0, 10, 0, 10)]
    public void IntersectingRangeExcludesTouchingTiles(bool bottomOrigin, double minX, double maxX,
        double minY, double maxY)
    {
        var gridSet = new GridSet
        {
            Name = "test", SRID = 4326, Extent = new Envelope(0, 20, 0, 20),
            TileWidth = 10, TileHeight = 10, YBaseToggle = bottomOrigin
        };
        var grid = new Grid(0)
        {
            Name = "0", Resolution = 1, ScaleDenominator = 1, NumTilesWidth = 2, NumTilesHeight = 2
        };
        gridSet.AppendGrid(grid);
        var range = gridSet.GetIntersectingGridArea(new Envelope(minX, maxX, minY, maxY), grid);
        Assert.Equal((0, 0, 0, 0), (range.MinX, range.MaxX, range.MinY, range.MaxY));
    }
}
