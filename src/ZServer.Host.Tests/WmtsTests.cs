using System.IO;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using ZMap.Infrastructure;
using ZMap.Ogc.Wmts;
using ZServer.Tests.Shared;

namespace ZServer.Host.Tests;

[Collection("WebApplication collection")]
public class WmtsTests(WebApplicationFactoryFixture fixture)
{
    [Fact]
    public void LoadCapabilities()
    {
        var capabilities = Capabilities.LoadFromXml(CapabilitiesXml);
        Assert.Equal(2, capabilities.Contents.TileMatrixSet.TileMatrices.Length);
    }

    [Fact(DisplayName = "Get cd tile")]
    public async Task GetCdTile()
    {
        var service = fixture.Instance.Services.GetRequiredService<RefreshConfigService>();
        await service.StartAsync(default);
        var httpClient = fixture.Instance.CreateClient();
// TileMatrix=16&TileCol=54894&TileRow=10944
        var result =
            await httpClient.GetAsync(
                "WMTS?layer=cd&tileMatrixSet=EPSG:4326&tileMatrix=16&tileRow=10793&tileCol=51699");
        var image = await result.Content.ReadAsByteArrayAsync();
        await File.WriteAllBytesAsync("images/cd.png", image);
        var hash1 = CryptographyUtility.ComputeHash(image);
        var bytes = await File.ReadAllBytesAsync("images/cd.png");
        var hash2 = CryptographyUtility.ComputeHash(bytes);
        Assert.Equal(hash2, hash1);
    }

    [Fact(DisplayName = "Get tianditu c tile")]
    public async Task GetRemoteWmts1Tile()
    {
        var service = fixture.Instance.Services.GetRequiredService<RefreshConfigService>();
        await service.StartAsync(default);
        var httpClient = fixture.Instance.CreateClient();
// TileMatrix=16&TileCol=54894&TileRow=10944
        var result =
            await httpClient.GetAsync(
                "WMTS?layer=tianditu_c&tileMatrixSet=EPSG:4326&tileMatrix=16&tileRow=10944&tileCol=54894");
        var image = await result.Content.ReadAsByteArrayAsync();
        await File.WriteAllBytesAsync("images/tianditu_c.png", image);
        var hash1 = CryptographyUtility.ComputeHash(image);
        var bytes = await File.ReadAllBytesAsync("images/tianditu_c.png");
        var hash2 = CryptographyUtility.ComputeHash(bytes);
        Assert.Equal(hash2, hash1);
    }

    [Fact(DisplayName = "Get tianditu w tile")]
    public async Task GetRemoteWmts2Tile()
    {
        var service = fixture.Instance.Services.GetRequiredService<RefreshConfigService>();
        await service.StartAsync(default);
        var httpClient = fixture.Instance.CreateClient();

        // 后端要请求 TILEMATRIX=16&TILEROW=27063&TILECOL=54894
        var result =
            await httpClient.GetAsync(
                "WMTS?layer=tianditu_w&tileMatrixSet=EPSG:4326&tileMatrix=16&tileRow=10944&tileCol=54894");
        var image = await result.Content.ReadAsByteArrayAsync();
        await File.WriteAllBytesAsync("images/tianditu_w.png", image);
        var hash1 = CryptographyUtility.ComputeHash(image);
        var bytes = await File.ReadAllBytesAsync("images/tianditu_w.png");
        var hash2 = CryptographyUtility.ComputeHash(bytes);
        Assert.Equal(hash2, hash1);
    }

    internal const string CapabilitiesXml = TestWmtsCapabilities.Xml;
}
