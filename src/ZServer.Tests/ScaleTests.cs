using System;
using NetTopologySuite.Geometries;
using Xunit;
using ZMap.Infrastructure;

namespace ZServer.Tests;

public class ScaleTests : BaseTests
{
    [Fact]
    public void CalculateScale()
    {
        // zoom: 14
        // bbox: 117.3402099609375,31.906367187500003,117.345703125,31.911860351562503
        // width: 1024
        // height: 1024
        // dpi: 180
        // scale: 4231
        // resultScale:   

        Get(117.3402099609375, 31.906367187500003, 117.345703125, 31.911860351562503);

        var scale = GeographicUtility.CalculateOGCScale(
            Get(117.3402099609375, 31.906367187500003, 117.345703125, 31.911860351562503), 1024, 180);
        Assert.Equal(3907, (int)scale);
    }

    [Fact]
    public void CalculateScale2()
    {
        // 256 DPI 不同于标准像素尺寸，验证 DPI 确实参与比例尺计算。
        var envelope = Get(12.45849609375, 41.846923828125, 12.4639892578125, 41.8524169921875);
        var scale = GeographicUtility.CalculateOGCScale(envelope, 256, 256);
        Assert.Equal(20980.433, scale, 3);
    }


    Envelope Get(string bbox)
    {
        // 12.45849609375,41.846923828125,12.4639892578125,41.8524169921875
        var parts = bbox.Split(',');
        return new Envelope(double.Parse(parts[0]), double.Parse(parts[2]), double.Parse(parts[1]),
            double.Parse(parts[3]));
    }

    Envelope Get(double x1, double y1, double x2, double y2)
    {
        return new Envelope(x1, x2, y1, y2);
    }
}
