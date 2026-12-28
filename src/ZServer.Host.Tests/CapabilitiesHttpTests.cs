using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Newtonsoft.Json.Linq;
using Xunit;
using ZMap.Permission;
using ZServer.API;
using ZServer.Store;
using ZServer.Tests;

namespace ZServer.Host.Tests;

/// <summary>
/// 通过真实 HTTP 控制器验证 WMS/WMTS GetCapabilities 的状态、Content-Type 和关键元素。
/// </summary>
public class CapabilitiesHttpTests
{
    private const string LayerName = "capabilities-layer";
    private const string PublishedLayerName = LayerName;
    private const string WmsMediaType = "application/vnd.ogc.wms_xml";
    private const string WmtsNamespace = "http://www.opengis.net/wmts/1.0";
    private const string OwsNamespace = "http://www.opengis.net/ows/1.1";

    /// <summary>
    /// WMS GetCapabilities 只带 REQUEST 即可，在集群和本地两条分发路径都返回 1.1.1 文档。
    /// </summary>
    /// <param name="cluster">是否使用 Orleans 集群路径。</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WmsGetCapabilitiesReturnsDocumentWithoutGetMapParameters(bool cluster)
    {
        using var factory = new CapabilitiesFactory(cluster);
        using var client = factory.CreateClient();
        await PublishLayerAsync(factory);

        // REQUEST 大小写混用，且没有 SRS/BBOX/WIDTH/HEIGHT/TRANSPARENT 等 GetMap 参数。
        using var response = await client.GetAsync(
            "/wms?SERVICE=WMS&VERSION=1.1.1&REQUEST=getcapabilities");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(WmsMediaType, response.Content.Headers.ContentType?.MediaType);
        var xml = XDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("WMT_MS_Capabilities", xml.Root?.Name.LocalName);
        Assert.Equal("1.1.1", (string)xml.Root?.Attribute("version"));
        Assert.Equal("OGC:WMS", xml.Root?.Element("Service")?.Element("Name")?.Value);
        var getMap = xml.Root?.Element("Capability")?.Element("Request")?.Element("GetMap");
        Assert.NotNull(getMap);
        Assert.Contains("image/png", getMap.Elements("Format").Select(element => element.Value));
        var rootLayer = xml.Root?.Element("Capability")?.Element("Layer");
        Assert.NotNull(rootLayer);
        var layer = Assert.Single(rootLayer.Elements("Layer"),
            element => element.Element("Name")?.Value == PublishedLayerName);
        Assert.Contains(LayerName + "-default",
            layer.Elements("Style").Select(style => style.Element("Name")?.Value));
        var group = Assert.Single(rootLayer.Elements("Layer"),
            element => element.Element("Name")?.Value == "default:imagery");
        Assert.Equal("0", (string)group.Attribute("queryable"));
    }

    /// <summary>图层组及不可查询影像图层均返回明确协议错误。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FeatureInfoRejectsGroupsAndRasterLayers(bool cluster)
    {
        using var factory = new CapabilitiesFactory(cluster);
        using var client = factory.CreateClient();
        await PublishLayerAsync(factory);

        foreach (var target in new[] { "default:imagery", LayerName })
        {
            using var response = await client.GetAsync(
                $"/wms?request=GetFeatureInfo&layers={Uri.EscapeDataString(target)}" +
                "&srs=EPSG:4326&bbox=0,0,10,10&width=100&height=100" +
                "&info_format=application/json&x=50&y=50");
            var body = await response.Content.ReadAsStringAsync();
            Assert.Contains("LayerNotQueryable", body);
        }
    }

    /// <summary>
    /// WMTS GetCapabilities 只带 REQUEST 即可，返回 XML 文档并接受缺失/空版本参数。
    /// </summary>
    [Theory]
    [InlineData("1.0.0")]
    [InlineData("")]
    [InlineData(null)]
    public async Task WmtsGetCapabilitiesReturnsDocumentAndNormalizesVersion(string version)
    {
        using var factory = new CapabilitiesFactory(true);
        using var client = factory.CreateClient();
        await PublishLayerAsync(factory);

        var url = "/wmts?SERVICE=WMTS&REQUEST=getcapabilities";
        if (version != null)
        {
            url += "&VERSION=" + Uri.EscapeDataString(version);
        }

        using var response = await client.GetAsync(url);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/xml", response.Content.Headers.ContentType?.MediaType);
        var xml = XDocument.Parse(await response.Content.ReadAsStringAsync());
        var wmts = XNamespace.Get(WmtsNamespace);
        var ows = XNamespace.Get(OwsNamespace);
        Assert.Equal(wmts + "Capabilities", xml.Root?.Name);
        Assert.Equal("1.0.0", (string)xml.Root?.Attribute("version"));
        var contents = xml.Root?.Element(wmts + "Contents");
        Assert.NotNull(contents);
        var layer = Assert.Single(contents.Elements(wmts + "Layer"),
            element => element.Element(ows + "Identifier")?.Value == PublishedLayerName);
        Assert.NotEmpty(layer.Elements(wmts + "TileMatrixSetLink"));
        Assert.Contains("image/png", layer.Elements(wmts + "Format").Select(element => element.Value));
        var operationNames = xml.Root?.Element(ows + "OperationsMetadata")?.Elements(ows + "Operation")
            .Select(operation => (string)operation.Attribute("name")).ToList();
        Assert.Contains("GetCapabilities", operationNames);
        Assert.Contains("GetTile", operationNames);
    }

    private static async Task PublishLayerAsync(WebApplicationFactory<Program> factory)
    {
        var fixturePath = Path.Combine(AppContext.BaseDirectory, "fixtures", "tiny-cog.tif");
        var directory = AppContext.BaseDirectory.Replace("\\", "\\\\");
        var sourceFile = fixturePath.Replace("\\", "\\\\");
        var configuration = JObject.Parse($$"""
        {
          "sourceSecurity": { "allowedFileRoots": ["{{directory}}"] },
          "sources": {
            "cog": {
              "provider": "ZMap.Source.CloudOptimizedGeoTIFF.COGGeoTiffSource, ZMap.Source.CloudOptimizedGeoTIFF",
              "file": "{{sourceFile}}"
            }
          },
          "layers": {
            "{{LayerName}}": {
              "source": "cog",
              "services": ["WMS", "WMTS"]
            }
          },
          "layerGroups": { "imagery": { "resourceGroup": "default", "layers": ["{{LayerName}}"] } }
        }
        """);
        await RuntimeSnapshotTestHelpers.PublishAsync(factory.Services, configuration);
    }

    private sealed class CapabilitiesFactory(bool cluster) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            // 能力文档发布路径不依赖部署配置中的 WmsCluster 值，测试显式覆盖两条路径。
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string>
                {
                    ["WmsCluster"] = cluster ? "true" : "false"
                }));
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IJsonStoreProvider>();
                services.AddSingleton<IJsonStoreProvider>(new EmptyConfiguration());
                services.Replace(ServiceDescriptor.Singleton(provider =>
                    new RefreshConfigService(provider, "sld-unconfigured-for-capabilities-tests")));
                services.RemoveAll<IPermissionService>();
                services.AddSingleton<IPermissionService>(new AllowAllPermissionService());
            });
        }
    }

    private sealed class EmptyConfiguration : IJsonStoreProvider
    {
        public Task<List<JObject>> GetConfigurationAsync()
            => Task.FromResult(new List<JObject> { JObject.Parse("{}") });

        public void Check()
        {
        }
    }
}
