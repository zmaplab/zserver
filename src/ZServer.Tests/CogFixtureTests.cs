using System;
using System.IO;
using System.Threading.Tasks;
using Xunit;
using ZMap.Source.CloudOptimizedGeoTIFF;

namespace ZServer.Tests;

/// <summary>
/// 使用固定的微型 COG 验证本地 GeoTIFF 元数据和瓦片读取。
/// </summary>
public class CogFixtureTests
{
    /// <summary>
    /// 验证投影、范围、多瓦片和概览可从测试数据中读取。
    /// </summary>
    [Fact]
    public async Task ReadsMetadataAndTiles()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "fixtures", "tiny-cog.tif");
        using var source = new COGGeoTiffSource(path);
        await source.LoadAsync();

        Assert.Equal(3857, source.Srid);
        Assert.Equal(0, source.Envelope.MinX);
        Assert.Equal(512, source.Envelope.MaxX);
        Assert.Equal(0, source.Envelope.MinY);
        Assert.Equal(512, source.Envelope.MaxY);
        Assert.Equal(256, source.GridSet.TileWidth);
        Assert.Equal(256, source.GridSet.TileHeight);
        Assert.True(source.MaxZoom >= 1);

        var left = await source.GetImageAsync("0", 0, 0);
        var right = await source.GetImageAsync("0", 1, 0);
        var overview = await source.GetImageAsync("1", 0, 0);
        Assert.NotNull(left);
        Assert.NotNull(right);
        Assert.NotNull(overview);
        Assert.False(left.IsEmpty);
        Assert.False(right.IsEmpty);
        Assert.False(overview.IsEmpty);
        var leftPixels = Assert.IsType<int[]>(left.Data);
        var rightPixels = Assert.IsType<int[]>(right.Data);
        Assert.Equal(256 * 256, leftPixels.Length);
        Assert.Equal(200, leftPixels[0] & 0xff);
        Assert.Equal(0, (leftPixels[0] >> 8) & 0xff);
        Assert.Equal(0, rightPixels[0] & 0xff);
        Assert.Equal(150, (rightPixels[0] >> 8) & 0xff);
        Assert.Null(await source.GetImageAsync("0", 2, 0));
    }
}
