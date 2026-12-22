using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NetTopologySuite.Geometries;
using Newtonsoft.Json.Linq;
using SkiaSharp;
using Xunit;
using ZMap;
using ZMap.Infrastructure;
using ZMap.Model;
using ZMap.Ogc;
using ZMap.Renderer.SkiaSharp;
using ZMap.Runtime;
using ZMap.Source;
using ZMap.Source.CloudOptimizedGeoTIFF;
using ZMap.Style;
using ZServer.Rendering;
using ZServer.Runtime;
using ZServer.Model;
using ZServer.Secrets;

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

    /// <summary>实际 COG 的坐标系与旧配置默认样式在候选阶段正确转换。</summary>
    [Theory]
    [InlineData("missing")]
    [InlineData("empty")]
    [InlineData("null")]
    [InlineData("configured")]
    public async Task CandidateAcceptsRealCogCoordinateSystem(string styleMode)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "fixtures", "tiny-cog.tif");
        var config = CogConfiguration(path, styleMode, "cog");
        var store = new ConfigurationModelStore([new CogSourceProvider()], new EnvironmentSecretResolver());
        var model = await store.BuildAsync([config]);
        try
        {
            Assert.Equal(3857, model.Sources.SourceInfos["cog"].Srid);
            var definition = model.Layers["cog"];
            Assert.Equal("cog-default", definition.DefaultStyleSheetId);
            var rule = Assert.Single(model.StyleSheets[definition.DefaultStyleSheetId].Rules);
            if (styleMode == "configured") Assert.Empty(rule.Symbolizers);
            else Assert.IsType<RasterSymbolizer>(Assert.Single(rule.Symbolizers));
        }
        finally { model.Sources.Dispose(); }
    }

    /// <summary>真实多瓦片 COG 的完整输出与旧图层记录的 RGBA 像素基线一致。</summary>
    [Theory]
    [InlineData(3857, false)]
    [InlineData(3857, true)]
    public async Task MultiTileRenderingMatchesRecordedPixels(int outputSrid, bool cropped)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "fixtures", "tiny-cog.tif");
        var sourceExtent = cropped ? new Envelope(64, 448, 64, 448) : new Envelope(0, 512, 0, 512);
        var viewport = new Viewport
        {
            Extent = sourceExtent.Transform(3857, outputSrid), Width = 512, Height = 512, Transparent = true
        };
        var store = new ConfigurationModelStore([new CogSourceProvider()], new EnvironmentSecretResolver());
        var model = await store.BuildAsync([CogConfiguration(path, "missing", "cog")]);
        using var snapshot = new RuntimeSnapshotBuilder().Build(model, 1);
        var layer = snapshot.Layers["cog"];
        await using var sourceReader = Assert.IsAssignableFrom<ISpatialTileReader>(
            await layer.SourceProvider.OpenAsync(layer.SourceDefinition, layer.SourceInfo,
                layer.SourceOpenContext, CancellationToken.None));
        var firstTile = Assert.IsType<int[]>((await sourceReader.ReadAsync(
            new TileReadRequest(sourceReader.GridSet.Name, "0", 0, 0, "image/png"), CancellationToken.None)).Data);
        Assert.True((uint)firstTile[0] >> 24 != 0, $"Fixture alpha: {(uint)firstTile[0] >> 24}");
        var zoom = new Zoom(sourceReader.GridSet.GridLevels["0"].ScaleDenominator, ZoomUnits.Scale);
        var sheet = layer.DefaultStyleSheet;
        var request = new RenderRequest([new RuntimeLayerSelection(layer, sheet, null, 0)], 1,
            viewport, outputSrid, zoom, "image/png", true, null, 1, ImmutableDictionary<string, object>.Empty,
            CancellationToken.None);
        var renderer = new RenderService(new SkiaImageRenderBackend());
        await using var newOutput = await renderer.RenderAsync(request);
        using var newBitmap = SKBitmap.Decode(newOutput);
        Assert.NotNull(newBitmap);
        Assert.Equal(512, newBitmap.Width);
        Assert.Equal(512, newBitmap.Height);
        var hasRed = false;
        var hasGreen = false;
        for (var y = 0; y < newBitmap.Height; y++)
            for (var x = 0; x < newBitmap.Width; x++)
            {
                var newPixel = newBitmap.GetPixel(x, y);
                hasRed |= newPixel.Alpha > 0 && newPixel.Red > newPixel.Green;
                hasGreen |= newPixel.Alpha > 0 && newPixel.Green > newPixel.Red;
            }
        Assert.True(hasRed && hasGreen, "Both source tiles must contribute visible pixels.");
        var expected = cropped
            ? "7106D0A54B7831D2C87B405E3865DD2932A573E96699D6213197BCDBFAD619A9"
            : "2E214D20180C0DC3C0A3163524DFB8DB0775DE1E69DB729DEADBB48FD50A6DB0";
        Assert.Equal(expected, PixelBaseline.Digest(newBitmap));
    }

    private static JObject CogConfiguration(string path, string styleMode, string displayName)
    {
        var layer = new JObject { ["source"] = "cog", ["name"] = displayName };
        if (styleMode == "empty") layer["styleGroups"] = new JArray();
        else if (styleMode == "null") layer["styleGroups"] = JValue.CreateNull();
        else if (styleMode == "configured") layer["styleGroups"] = new JArray("empty");
        return new JObject
        {
            ["sourceSecurity"] = new JObject { ["allowedFileRoots"] = new JArray(Path.GetDirectoryName(path)) },
            ["sources"] = new JObject
            {
                ["cog"] = new JObject
                {
                    ["provider"] = "ZMap.Source.CloudOptimizedGeoTIFF.COGGeoTiffSource, ZMap.Source.CloudOptimizedGeoTIFF",
                    ["file"] = path
                }
            },
            ["styleGroups"] = new JObject { ["empty"] = new JObject { ["styles"] = new JArray() } },
            ["layers"] = new JObject { ["cog"] = layer }
        };
    }
}
