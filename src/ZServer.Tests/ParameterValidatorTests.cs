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
}
