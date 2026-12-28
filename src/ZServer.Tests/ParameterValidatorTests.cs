using Xunit;
using ZMap.Ogc.Wms;

namespace ZServer.Tests;

/// <summary>
/// 验证 WMS 请求参数的边界约束。
/// </summary>
public class ParameterValidatorTests
{
    /// <summary>验证两种 WMS 请求的尺寸上下边界。</summary>
    /// <param name="width">请求宽度。</param>
    /// <param name="height">请求高度。</param>
    /// <param name="valid">预期是否有效。</param>
    [Theory]
    [InlineData(1, 1, true)]
    [InlineData(4096, 4096, true)]
    [InlineData(4097, 1, false)]
    [InlineData(1, 4097, false)]
    [InlineData(0, 1, false)]
    [InlineData(1, 0, false)]
    public void ValidatesDimensions(int width, int height, bool valid)
    {
        var map = ParameterValidator.VerifyAndBuildWmsGetMapArguments(
            "layer", "EPSG:4326", "0,0,1,1", width, height, "image/png", null, null);
        var info = ParameterValidator.VerifyAndBuildWmsGetFeatureInfoArguments(
            "layer", "EPSG:4326", "0,0,1,1", width, height, 0, 0, 1);

        Assert.Equal(valid, string.IsNullOrEmpty(map.Code));
        Assert.Equal(valid, string.IsNullOrEmpty(info.Code));
    }

    /// <summary>多目标使用逗号分隔，空样式项按目标回退默认，不因移除空项导致数量错位。</summary>
    [Fact]
    public void ParsesMultipleTargetsStylesAndFilters()
    {
        var result = ParameterValidator.VerifyAndBuildWmsGetMapArguments(
            "group:roads,group:lakes", "EPSG:4326", "0,0,1,1", 256, 256, "image/png",
            "roads-night,",
            """{"field":"height","operator":"GreaterThan","value":10};{"field":"depth","operator":"LessThan","value":5}""");
        Assert.Null(result.Code);
        Assert.Equal(2, result.Parameters.Layers.Count);
        Assert.Equal(2, result.Parameters.Styles.Length);
        Assert.Equal("roads-night", result.Parameters.Styles[0]);
        Assert.Equal("", result.Parameters.Styles[1]);
        Assert.Equal(2, result.Parameters.Filters.Length);

        var info = ParameterValidator.VerifyAndBuildWmsGetFeatureInfoArguments(
            "group:roads,group:lakes", "EPSG:4326", "0,0,1,1", 256, 256, 0, 0, 1, ",night",
            """{"field":"height","operator":"GreaterThan","value":10};""");
        Assert.Null(info.Code);
        Assert.Equal(2, info.Parameters.Styles.Length);
    }

    /// <summary>
    /// 验证超过最大输出尺寸的请求会被拒绝。
    /// </summary>
    [Fact]
    public void RejectsMapThatExceedsPixelLimit()
    {
        var result = ParameterValidator.VerifyAndBuildWmsGetMapArguments(
            "layer",
            "EPSG:4326",
            "0,0,1,1",
            4097,
            256,
            "image/png",
            null,
            null);

        Assert.Equal("MissingOrInvalidParameter", result.Code);
    }

    /// <summary>GetFeatureInfo 的像元坐标必须位于请求地图内，要素数必须有上限。</summary>
    [Theory]
    [InlineData(-1, 0, 1, "InvalidPoint")]
    [InlineData(0, -1, 1, "InvalidPoint")]
    [InlineData(256, 0, 1, "InvalidPoint")]
    [InlineData(0, 256, 1, "InvalidPoint")]
    [InlineData(0, 0, 0, "InvalidFeatureCount")]
    [InlineData(0, 0, 1001, "InvalidFeatureCount")]
    public void RejectsOutOfRangeFeatureInfoParameters(double x, double y, int featureCount, string code)
    {
        var result = ParameterValidator.VerifyAndBuildWmsGetFeatureInfoArguments(
            "layer", "EPSG:4326", "0,0,1,1", 256, 256, x, y, featureCount);

        Assert.Equal(code, result.Code);
    }

    /// <summary>当前实现只返回 GeoJSON，INFO_FORMAT 必须与 capabilities 广告一致。</summary>
    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("application/json", true)]
    [InlineData("application/geo+json", false)]
    [InlineData("text/html", false)]
    public void ValidatesInfoFormatConsistency(string infoFormat, bool valid)
    {
        var result = ParameterValidator.VerifyAndBuildWmsGetFeatureInfoArguments(
            "layer", "EPSG:4326", "0,0,1,1", 256, 256, 0, 0, 1, null, null, infoFormat);

        Assert.Equal(valid, string.IsNullOrEmpty(result.Code));
        if (!valid)
        {
            Assert.Equal("InvalidFormat", result.Code);
        }
    }

    /// <summary>上限内的要素数与边界像元坐标仍应通过校验。</summary>
    [Fact]
    public void AcceptsFeatureInfoBoundaryValues()
    {
        var result = ParameterValidator.VerifyAndBuildWmsGetFeatureInfoArguments(
            "layer", "EPSG:4326", "0,0,1,1", 256, 256, 255, 255, 1000, null, null, "application/json");

        Assert.Null(result.Code);
    }

    /// <summary>WMS 1.3.0 的 EPSG:4326 BBOX 按纬度、经度输入并转换为内部经度、纬度范围。</summary>
    [Fact]
    public void Wms130UsesEpsg4326AxisOrder()
    {
        var legacy = ParameterValidator.VerifyAndBuildWmsGetMapArguments(
            "layer", "EPSG:4326", "10,20,30,40", 256, 256, "image/png", null, null, "1.1.1");
        var modern = ParameterValidator.VerifyAndBuildWmsGetMapArguments(
            "layer", "EPSG:4326", "10,20,30,40", 256, 256, "image/png", null, null, "1.3.0");

        Assert.Null(legacy.Code);
        Assert.Null(modern.Code);
        Assert.Equal((10d, 20d, 30d, 40d), (
            legacy.Parameters.Envelope.MinX,
            legacy.Parameters.Envelope.MinY,
            legacy.Parameters.Envelope.MaxX,
            legacy.Parameters.Envelope.MaxY));
        Assert.Equal((20d, 10d, 40d, 30d), (
            modern.Parameters.Envelope.MinX,
            modern.Parameters.Envelope.MinY,
            modern.Parameters.Envelope.MaxX,
            modern.Parameters.Envelope.MaxY));
    }

    /// <summary>不支持的 WMS 版本必须在协议参数边界被拒绝。</summary>
    [Fact]
    public void RejectsUnsupportedWmsVersion()
    {
        var result = ParameterValidator.VerifyAndBuildWmsGetMapArguments(
            "layer", "EPSG:3857", "0,0,1,1", 256, 256, "image/png", null, null, "1.0.0");

        Assert.Equal("InvalidVersion", result.Code);
    }
}
