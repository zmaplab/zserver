using System.Collections.Generic;
using Xunit;
using ZMap.Ogc.Wms;
using ZServer.Protocol;

namespace ZServer.Tests;

/// <summary>验证内部强类型协议请求与公开 Orleans 兼容参数之间的转换。</summary>
public class ProtocolRequestCompatibilityTests
{
    /// <summary>WMS GetMap 兼容参数往返后保持字段和默认值语义。</summary>
    [Fact]
    public void WmsGetMapCompatibilityRoundTrips()
    {
        var arguments = new Dictionary<string, object>
        {
            [ProtocolDefaults.TraceIdentifier] = "trace-map",
            ["Bordered"] = true,
            ["Buffer"] = 12,
            ["SD"] = "1234.5",
            ["WmsVersion"] = WmsVersion.V130
        };
        var request = WmsGrainCompatibility.ToGetMapRequest("roads", "day", "EPSG:4326", "0,0,1,1",
            256, 128, "image/png", true, "#000000", 7, "dpi:120", "filter", arguments);

        Assert.Equal("roads", request.Layers);
        Assert.Equal("day", request.Styles);
        Assert.Equal("EPSG:4326", request.Srs);
        Assert.Equal("0,0,1,1", request.BoundingBox);
        Assert.Equal(256, request.Width);
        Assert.Equal(128, request.Height);
        Assert.Equal("image/png", request.Format);
        Assert.True(request.Transparent);
        Assert.Equal("#000000", request.BackgroundColor);
        Assert.Equal(7, request.Time);
        Assert.Equal("dpi:120", request.FormatOptions);
        Assert.Equal("filter", request.Filter);
        Assert.True(request.Bordered);
        Assert.Equal(12, request.Buffer);
        Assert.Equal("1234.5", request.ScaleDenominator);
        Assert.Equal(WmsVersion.V130, request.Version);
        Assert.Equal("trace-map", request.TraceIdentifier);

        var roundTrip = WmsGrainCompatibility.ToArguments(request);
        Assert.Equal("trace-map", roundTrip[ProtocolDefaults.TraceIdentifier]);
        Assert.Equal(true, roundTrip["Bordered"]);
        Assert.Equal(12, roundTrip["Buffer"]);
        Assert.Equal("1234.5", roundTrip["SD"]);
        Assert.Equal(WmsVersion.V130, roundTrip["WmsVersion"]);
    }

    /// <summary>WMS GetFeatureInfo 兼容参数读取版本并在缺失时回退默认版本。</summary>
    [Fact]
    public void WmsFeatureInfoCompatibilityRoundTrips()
    {
        var arguments = new Dictionary<string, object>
        {
            [ProtocolDefaults.TraceIdentifier] = "trace-info",
            ["WmsVersion"] = null
        };
        var request = WmsGrainCompatibility.ToFeatureInfoRequest("roads", "EPSG:4326", "0,0,10,10",
            100, 100, "application/json", 5, 12.5, 22.5, "day", "filter", arguments);

        Assert.Equal("roads", request.Layers);
        Assert.Equal(WmsVersion.V111, request.Version);
        Assert.Equal(5, request.FeatureCount);
        Assert.Equal(12.5, request.X);
        Assert.Equal(22.5, request.Y);
        Assert.Equal("application/json", request.InfoFormat);
        Assert.Equal("day", request.Styles);
        Assert.Equal("filter", request.Filter);
        Assert.Equal("trace-info", request.TraceIdentifier);

        var roundTrip = WmsGrainCompatibility.ToArguments(request);
        Assert.Equal("trace-info", roundTrip[ProtocolDefaults.TraceIdentifier]);
        Assert.Equal(WmsVersion.V111, roundTrip["WmsVersion"]);
    }

    /// <summary>WMTS GetTile 兼容参数保留边框、跟踪标识和全部瓦片定位字段。</summary>
    [Fact]
    public void WmtsGetTileCompatibilityRoundTrips()
    {
        var arguments = new Dictionary<string, object>
        {
            [ProtocolDefaults.TraceIdentifier] = "trace-tile",
            ["Bordered"] = true
        };
        var request = WmtsGrainCompatibility.ToRequest("roads,buildings", "day;night", "image/png",
            "EPSG:4326", "0", 1, 2, "filter", arguments);

        Assert.Equal("roads,buildings", request.Layers);
        Assert.Equal("day;night", request.Styles);
        Assert.Equal("image/png", request.Format);
        Assert.Equal("EPSG:4326", request.TileMatrixSet);
        Assert.Equal("0", request.TileMatrix);
        Assert.Equal(1, request.TileRow);
        Assert.Equal(2, request.TileCol);
        Assert.Equal("filter", request.Filter);
        Assert.True(request.Bordered);
        Assert.Equal("trace-tile", request.TraceIdentifier);

        var roundTrip = WmtsGrainCompatibility.ToArguments(request);
        Assert.Equal("trace-tile", roundTrip[ProtocolDefaults.TraceIdentifier]);
        Assert.Equal(true, roundTrip["Bordered"]);
    }

    /// <summary>能力文档兼容参数保留版本、格式、服务地址和跟踪标识。</summary>
    [Fact]
    public void CapabilitiesCompatibilityPreservesServiceUrlForBothProtocols()
    {
        var arguments = new Dictionary<string, object>
        {
            [ProtocolDefaults.TraceIdentifier] = "trace-capabilities",
            ["ServiceUrl"] = "https://example.test/wms"
        };
        var wms = WmsGrainCompatibility.ToCapabilitiesRequest(WmsVersion.V130,
            "application/vnd.ogc.wms_xml", arguments);
        Assert.Equal(WmsVersion.V130, wms.Version);
        Assert.Equal("application/vnd.ogc.wms_xml", wms.Format);
        Assert.Equal("https://example.test/wms", wms.ServiceUrl);
        Assert.Equal("trace-capabilities", wms.TraceIdentifier);

        var wmts = WmtsGrainCompatibility.ToCapabilitiesRequest("1.0.0", "application/xml", arguments);
        Assert.Equal("1.0.0", wmts.Version);
        Assert.Equal("application/xml", wmts.Format);
        Assert.Equal("https://example.test/wms", wmts.ServiceUrl);
        Assert.Equal("trace-capabilities", wmts.TraceIdentifier);

        var wmtsArguments = WmtsGrainCompatibility.ToArguments(wmts);
        Assert.Equal("https://example.test/wms", wmtsArguments["ServiceUrl"]);
        Assert.Equal("trace-capabilities", wmtsArguments[ProtocolDefaults.TraceIdentifier]);
    }
}
