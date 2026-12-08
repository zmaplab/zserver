using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;
using SkiaSharp;
using Xunit;
using ZMap.Source.CloudOptimizedGeoTIFF;
using ZServer.API;
using ZServer.Store;

namespace ZServer.Tests;

/// <summary>
/// 验证本地 COG 数据读取及 WMTS 接口。
/// </summary>
[Collection("WebApplication collection")]
public class CogTests(WebApplicationFactoryFixture fixture)
{
    private static string FixturePath => Path.Combine(AppContext.BaseDirectory, "fixtures", "tiny-cog.tif");

    /// <summary>
    /// 验证 COG 影像中不同位置的瓦片可读取。
    /// </summary>
    [Fact]
    public async Task A()
    {
        using var cog = new COGGeoTiffSource(FixturePath);
        await cog.LoadAsync();
        for (var x = 0; x < 2; x++)
        {
            for (var y = 0; y < 2; y++)
            {
                var image = await cog.GetImageAsync("0", x, y);
                Assert.NotNull(image);
                Assert.False(image.IsEmpty);
                Assert.Equal(256 * 256, Assert.IsType<int[]>(image.Data).Length);
            }
        }
    }

    /// <summary>
    /// 验证 COG 文件头中的坐标系、范围及瓦片尺寸。
    /// </summary>
    [Fact]
    public async Task GetHeader()
    {
        using var cog = new COGGeoTiffSource(FixturePath);
        await cog.LoadAsync();
        Assert.Equal(3857, cog.Srid);
        Assert.Equal(512, cog.Envelope.MaxX);
        Assert.Equal(512, cog.Envelope.MaxY);
        Assert.Equal(256, cog.GridSet.TileWidth);
        Assert.Equal(256, cog.GridSet.TileHeight);
    }

    /// <summary>
    /// 验证完整分辨率、概览和越界瓦片的读取结果。
    /// </summary>
    [Fact]
    public async Task GetCogImage()
    {
        using var cog = new COGGeoTiffSource(FixturePath);
        await cog.LoadAsync();
        var tile = await cog.GetImageAsync("0", 0, 0);
        var overview = await cog.GetImageAsync("1", 0, 0);
        Assert.NotNull(tile);
        Assert.False(tile.IsEmpty);
        Assert.NotNull(overview);
        Assert.False(overview.IsEmpty);
        Assert.Null(await cog.GetImageAsync("0", 2, 0));
    }

    /// <summary>
    /// 请求本地 COG 图层的 Web 墨卡托瓦片。
    /// </summary>
    [Fact(DisplayName = "Get local COG tile in EPSG:3857")]
    public async Task GetRemoteWmts1Tile()
    {
        using var factory = await CreateCogHostAsync();
        using var httpClient = factory.CreateClient();
        using var response = await httpClient.GetAsync(
            "wmts?SERVICE=WMTS&REQUEST=GetTile&version=1.0.0&layer=cog_fixture&tileMatrixSet=EPSG:3857&format=image/png&TILEMATRIX=16&TILEROW=32767&TILECOL=32768");
        response.EnsureSuccessStatusCode();
        AssertPng(await response.Content.ReadAsByteArrayAsync());
    }

    /// <summary>
    /// 请求本地 COG 图层的地理坐标瓦片。
    /// </summary>
    [Fact(DisplayName = "Get local COG tile in EPSG:4326")]
    public async Task GetWmts1Tile()
    {
        using var factory = await CreateCogHostAsync();
        using var httpClient = factory.CreateClient();
        using var response = await httpClient.GetAsync(
            "wmts?SERVICE=WMTS&REQUEST=GetTile&version=1.0.0&layer=cog_fixture&tileMatrixSet=EPSG:4326&format=image/png&TILEMATRIX=17&TILEROW=65535&TILECOL=131072");
        response.EnsureSuccessStatusCode();
        AssertPng(await response.Content.ReadAsByteArrayAsync());
    }

    /// <summary>
    /// 请求本地 COG 图层在两个坐标系下的 WMTS 瓦片。
    /// </summary>
    [Fact(DisplayName = "Get local COG tiles in both coordinate systems")]
    public async Task GetWmtsQtzTile()
    {
        using var factory = await CreateCogHostAsync();
        using var httpClient = factory.CreateClient();
        foreach (var matrixSet in new[] { "EPSG:4326", "EPSG:3857" })
        {
            using var response = await httpClient.GetAsync(
                $"wmts?SERVICE=WMTS&REQUEST=GetTile&version=1.0.0&layer=cog_fixture&tileMatrixSet={matrixSet}&format=image/png&TILEMATRIX=13&TILEROW=4095&TILECOL={(matrixSet == "EPSG:4326" ? 8192 : 4096)}&CQL_FILTER=");
            response.EnsureSuccessStatusCode();
            AssertPng(await response.Content.ReadAsByteArrayAsync());
        }
    }

    private async Task<WebApplicationFactory<Program>> CreateCogHostAsync()
    {
        var provider = new CogConfigurationProvider(FixturePath);
        var factory = fixture.Instance.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services =>
            {
                services.AddSingleton<IJsonStoreProvider>(provider);
                services.AddScoped<ISldStore>(_ => new SldStore("sld-unconfigured-for-layer-tests"));
            }));
        var service = new RefreshConfigService(factory.Services);
        await service.RefreshAsync(provider, NullLogger.Instance);
        return factory;
    }

    private sealed class CogConfigurationProvider(string path) : IJsonStoreProvider
    {
        public Task<List<JObject>> GetConfigurationAsync()
        {
            var config = new JObject
            {
                ["sources"] = new JObject
                {
                    ["cog_fixture"] = new JObject
                    {
                        ["provider"] = "ZMap.Source.CloudOptimizedGeoTIFF.COGGeoTiffSource, ZMap.Source.CloudOptimizedGeoTIFF",
                        ["file"] = path
                    }
                },
                ["layers"] = new JObject
                {
                    ["cog_fixture"] = new JObject
                    {
                        ["source"] = "cog_fixture",
                        ["services"] = new JArray("wmts")
                    }
                }
            };
            return Task.FromResult(new List<JObject> { config });
        }

        public void Check()
        {
        }
    }

    private static void AssertPng(byte[] bytes)
    {
        Assert.True(bytes.Length >= 8);
        Assert.True(bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }),
            System.Text.Encoding.UTF8.GetString(bytes));
        using var bitmap = SKBitmap.Decode(bytes);
        Assert.NotNull(bitmap);
        Assert.Contains(bitmap.Pixels, pixel => pixel.Alpha > 0 && (pixel.Red > 0 || pixel.Green > 0 || pixel.Blue > 0));
    }
}
