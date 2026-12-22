using System;
using System.Collections.Immutable;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using NetTopologySuite.Geometries;
using Xunit;
using ZMap.Model;
using ZMap.Source;

namespace ZServer.Tests;

/// <summary>使用真实 GeoTIFF 验证 GDAL 的边缘窗口和像素布局。</summary>
public class GdalRasterReadTests
{
    /// <summary>部分相交请求返回裁剪后的真实范围和可用于渲染的 RGBA 像素。</summary>
    [LinuxX64Fact]
    public async Task PartialIntersectionReturnsActualPixelExtent()
    {
        var gdal = Assembly.Load("MaxRev.Gdal.Core");
        gdal.GetType("MaxRev.Gdal.Core.GdalBase", true)
            .GetMethod("ConfigureAll", BindingFlags.Public | BindingFlags.Static).Invoke(null, null);
        var providerType = Assembly.Load("ZMap.Source.GDAL").GetType("ZMap.Source.GDAL.GdalSourceProvider", true);
        var path = Path.Combine(AppContext.BaseDirectory, "fixtures", "tiny-cog.tif");
        var provider = (ISourceProvider)Activator.CreateInstance(providerType);
        using var lifetime = (IDisposable)provider;
        var definition = new FileSourceDefinition { Id = "test", Name = "test", Uri = path, Format = "gdal" };
        var context = SourceOpenContext.ForFiles(new SourceFilePolicy([Path.GetDirectoryName(path)]));
        var info = await provider.DiscoverAsync(definition, context, CancellationToken.None);
        await using var source = Assert.IsAssignableFrom<IRasterReader>(
            await provider.OpenAsync(definition, info, context, CancellationToken.None));
        var image = await source.ReadAsync(new RasterReadRequest(new ModelExtent(-64, 448, 64, 576),
            128, 128, ImmutableArray<int>.Empty, null), CancellationToken.None);
        Assert.NotNull(image);
        Assert.Equal(new Envelope(0, 64, 448, 512), image.Extent);
        Assert.Equal(64, image.Width);
        Assert.Equal(64, image.Height);
        var pixels = Assert.IsType<byte[]>(image.Data);
        Assert.Equal(64 * 64 * 4, pixels.Length);
        Assert.Contains(pixels, value => value != 0);
        Assert.Null(await source.ReadAsync(new RasterReadRequest(new ModelExtent(-128, 0, -64, 64),
            64, 64, ImmutableArray<int>.Empty, null), CancellationToken.None));
    }

    private sealed class LinuxX64FactAttribute : FactAttribute
    {
        public LinuxX64FactAttribute()
        {
            if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
                Skip = "The GDAL runtime packaged by this project requires Linux x64.";
        }
    }
}
