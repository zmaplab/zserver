using System;
using System.Globalization;
using System.Collections.Generic;
using NetTopologySuite.Geometries;
using Xunit;
using ZMap.Infrastructure;
using ZMap.TileGrid;
using ZMap.Ogc.Wms;

namespace ZServer.Tests;

/// <summary>验证 WMS 局部尺度、DPI 和 WMTS 网格像素尺寸的计算契约。</summary>
public class LocalScaleTests
{
    /// <summary>验证 DPI 使用与区域设置无关的浮点格式及无效值回退。</summary>
    [Theory]
    [InlineData("dpi:96.5", 96.5)]
    [InlineData("other:1;DPI:1.8e2", 180)]
    [InlineData("dpi:0", 25.4 / 0.28)]
    [InlineData("dpi:-1", 25.4 / 0.28)]
    [InlineData("dpi:NaN", 25.4 / 0.28)]
    [InlineData("dpi:96oops", 25.4 / 0.28)]
    [InlineData(null, 25.4 / 0.28)]
    public void DpiParsingUsesInvariantValues(string options, double expected)
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            Assert.Equal(expected, Utility.GetDpi(options), 9);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    /// <summary>验证 4326 与 3857 局部尺度会随纬度变化。</summary>
    [Fact]
    public void LocalScaleReflectsLatitudeForBothCoordinateSystems()
    {
        var geographicEquator = GeographicUtility.CalculateLocalScale(new Envelope(-0.5, 0.5, -0.5, 0.5), 4326, 256, 256, 90);
        var geographicNorth = GeographicUtility.CalculateLocalScale(new Envelope(-0.5, 0.5, 59.5, 60.5), 4326, 256, 256, 90);
        Assert.InRange(geographicNorth / geographicEquator, 0.749, 0.751);

        const double y60 = 8399737.889818357;
        var projectedEquator = GeographicUtility.CalculateLocalScale(new Envelope(-500, 500, -500, 500), 3857, 256, 256, 90);
        var projectedNorth = GeographicUtility.CalculateLocalScale(new Envelope(-500, 500, y60 - 500, y60 + 500), 3857, 256, 256, 90);
        Assert.InRange(projectedNorth / projectedEquator, 0.499, 0.501);
    }

    /// <summary>验证使用配置像素尺寸进行 WMTS 分辨率与比例尺的双向换算。</summary>
    [Fact]
    public void GridScaleUsesConfiguredPixelSize()
    {
        var grid = GridSetFactory.CreateGridSet("test", 3857, GridSetFactory.ProjectedWorld,
            true, new[] { 10d }, null, 1, 0.0005, null, 256, 256, false);
        Assert.Equal(20000, grid.GridLevels["0"].ScaleDenominator, 6);
        var inverse = GridSetFactory.CreateGridSet("test", 3857, GridSetFactory.ProjectedWorld,
            true, null, new[] { 20000d }, 1, 0.0005, null, 256, 256, false);
        Assert.Equal(10, inverse.GridLevels["0"].Resolution, 6);
        Assert.Equal(0.00028, GridSetFactory.DefaultPixelSizeMeter, 9);
    }

    /// <summary>验证有效 SD 优先，缺失或无效 SD 按瓦片中心回退。</summary>
    [Theory]
    [InlineData("1234.5", true)]
    [InlineData("NaN", false)]
    [InlineData("-5", false)]
    [InlineData("invalid", false)]
    [InlineData(null, false)]
    public void ClientScaleTakesPrecedence(string value, bool valid)
    {
        var envelope = new Envelope(-0.5, 0.5, 59.5, 60.5);
        var arguments = new Dictionary<string, object> { ["SD"] = value };
        var actual = WmsService.ResolveScale(arguments, envelope, 4326, 256, 256, 90);
        var expected = valid ? 1234.5 : GeographicUtility.CalculateLocalScale(envelope, 4326, 256, 256, 90);
        Assert.Equal(expected, actual, 8);
    }
}
