using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using NetTopologySuite.Geometries;
using Newtonsoft.Json.Linq;
using Xunit;
using ZMap;
using ZMap.Infrastructure;
using ZMap.Ogc;
using ZMap.Ogc.Wms;
using ZMap.Ogc.Wmts;
using ZMap.Permission;
using ZMap.Source;
using ZMap.Style;
using ZMap.TileGrid;
using ZServer.Store;

namespace ZServer.Tests;

/// <summary>验证能力文档只广告实际可请求的目标、同名校验、SRID 交集和最小 schema 结构。</summary>
public class CapabilityDocumentTests
{
    private const string WmtsNamespace = "http://www.opengis.net/wmts/1.0";
    private const string OwsNamespace = "http://www.opengis.net/ows/1.1";
    private const string XlinkNamespace = "http://www.w3.org/1999/xlink";

    /// <summary>WMS 能力文档的组目标必须带资源组前缀，且文档广告的裸图层和限定组都能真实 GetMap。</summary>
    [Fact]
    public async Task WmsCapabilitiesAdvertiseRequestableNamesAndGetMapSucceeds()
    {
        var roads = CreateLayer("roads");
        var lakes = CreateLayer("lakes");
        var group = CreateGroup("transport", "owner", [roads]);
        var legacyGroup = CreateGroup("legacy", null, [lakes]);
        var service = CreateService([("roads", roads), ("lakes", lakes)], [group, legacyGroup]);
        var wms = CreateWms(service);

        using var capabilities = await wms.GetCapabilitiesAsync("1.1.1", "application/vnd.ogc.wms_xml",
            Arguments());
        Assert.Null(capabilities.Code);
        var xml = XDocument.Parse(await ReadAsync(capabilities.Stream));

        var serviceElement = xml.Root.Element("Service");
        var onlineResource = serviceElement.Element("OnlineResource");
        Assert.NotNull(onlineResource);
        Assert.Equal("https://example.test/wms",
            (string)onlineResource.Attribute(XName.Get("href", XlinkNamespace)));

        var rootLayers = xml.Root.Element("Capability").Element("Layer").Elements("Layer").ToList();
        var names = rootLayers.Select(layer => layer.Element("Name").Value).ToList();
        Assert.Contains("roads", names);
        Assert.Contains("lakes", names);
        Assert.Contains("owner:transport", names);
        Assert.Contains("legacy", names);
        Assert.DoesNotContain("transport", names);
        Assert.All(rootLayers.SelectMany(layer => layer.Elements("Style")),
            style => Assert.NotNull(style.Element("Title")));

        await AssertMapSucceeds(wms, "roads");
        await AssertMapSucceeds(wms, "owner:transport");
        await AssertMapSucceeds(wms, "legacy");
    }

    /// <summary>WMTS 能力文档的组 Identifier 必须是限定名，并链接实际支持的网格集；GetTile 可成功。</summary>
    [Fact]
    public async Task WmtsCapabilitiesAdvertiseRequestableNamesAndGetTileSucceeds()
    {
        var roads = CreateLayer("roads");
        var group = CreateGroup("transport", "owner", [roads]);
        var service = CreateService([("roads", roads)], [group]);
        var gridSets = new GridSetStore();
        await gridSets.RefreshAsync([]);
        var wmts = new WmtsService(new StubGraphicsProvider(), service, new AllowPermission(),
            new StubHttpClientFactory(), gridSets);

        using var capabilities = await wmts.GetCapabilitiesAsync("1.0.0", "application/xml", Arguments());
        Assert.Null(capabilities.Code);
        var xml = XDocument.Parse(await ReadAsync(capabilities.Stream));

        var wmtsNs = XNamespace.Get(WmtsNamespace);
        var ows = XNamespace.Get(OwsNamespace);
        var contents = xml.Root.Element(wmtsNs + "Contents");
        var layers = contents.Elements(wmtsNs + "Layer").ToList();
        var identifiers = layers.Select(layer => layer.Element(ows + "Identifier").Value).ToList();
        Assert.Contains("roads", identifiers);
        Assert.Contains("owner:transport", identifiers);
        Assert.DoesNotContain("transport", identifiers);

        var groupLayer = Assert.Single(layers,
            layer => layer.Element(ows + "Identifier").Value == "owner:transport");
        var matrixSetLinks = groupLayer.Elements(wmtsNs + "TileMatrixSetLink")
            .Select(link => link.Element(wmtsNs + "TileMatrixSet").Value).ToList();
        await AssertLinksUseSrid(gridSets, matrixSetLinks, 4326);
        Assert.All(groupLayer.Elements(wmtsNs + "Style"), style => Assert.NotNull(style.Element(ows + "Title")));

        Assert.NotNull(xml.Root.Element(ows + "ServiceProvider"));
        var operations = xml.Root.Element(ows + "OperationsMetadata");
        Assert.NotNull(operations);
        var operationNames = operations.Elements(ows + "Operation")
            .Select(operation => (string)operation.Attribute("name")).ToList();
        Assert.Contains("GetCapabilities", operationNames);
        Assert.Contains("GetTile", operationNames);
        var matrixSet = contents.Elements(wmtsNs + "TileMatrixSet")
            .Single(element => element.Element(ows + "Identifier").Value == "EPSG:4326");
        Assert.Equal("urn:ogc:def:crs:EPSG::4326",
            matrixSet.Element(ows + "SupportedCRS").Value);

        var gridSet = await gridSets.FindAsync("EPSG:4326");
        var tileMatrix = gridSet.GridLevels.Values.OrderBy(grid => grid.Index).First().Name;
        var version = Guid.NewGuid().ToString("N");
        var path = Utility.GetWmtsPath("owner:transport", null, "image/png", "EPSG:4326", tileMatrix, 0, 0,
            false, "", version);
        try
        {
            using var tile = await wmts.GetTileAsync("owner:transport", "", "image/png", "EPSG:4326",
                tileMatrix, 0, 0, null, new Dictionary<string, object>
                {
                    ["ConfigurationVersion"] = version,
                    ["ServiceUrl"] = "https://example.test/wmts"
                });
            Assert.Null(tile.Code);
            Assert.NotNull(tile.Stream);
            Assert.True(tile.Stream.Length > 0);
        }
        finally
        {
            if (File.Exists(path.FullPath)) File.Delete(path.FullPath);
        }
    }

    /// <summary>图层与组同名时使用资源组限定名区分，两个请求都能真实成功；无资源组的同名组拒绝广告。</summary>
    [Fact]
    public async Task SameNameLayerAndGroupAreDisambiguatedByQualifiedName()
    {
        var roads = CreateLayer("roads", "owner");
        var lakes = CreateLayer("lakes");
        var conflict = CreateLayer("conflict");
        var qualifiedGroup = CreateGroup("roads", "owner", [lakes]);
        var unqualifiedGroup = CreateGroup("conflict", null, [lakes]);
        var service = CreateService([("roads", roads), ("lakes", lakes), ("conflict", conflict)],
            [qualifiedGroup, unqualifiedGroup]);

        var targets = await service.GetPublishedTargetsAsync(ServiceType.WMS, "trace");
        Assert.Contains(targets, target => target.Name == "roads" && target.RequestName == "roads");
        Assert.Contains(targets, target => target.Name == "roads" && target.RequestName == "owner:roads");
        var conflictTargets = targets.Where(target => target.Name == "conflict").ToList();
        Assert.Single(conflictTargets);
        Assert.Equal("conflict", conflictTargets[0].RequestName);
        Assert.Empty(conflictTargets[0].Members);

        var wms = CreateWms(service);
        await AssertMapSucceeds(wms, "roads");
        await AssertMapSucceeds(wms, "owner:roads");
    }

    /// <summary>组成员 SRID 无交集时不得回退为全部网格集，能力文档不得广告该组。</summary>
    [Fact]
    public async Task GroupWithoutCommonSridIsNotAdvertisedAndDoesNotFallBackToAllGridSets()
    {
        var geographic = CreateLayer("geographic", srid: 4326);
        var webMercator = CreateLayer("mercator", srid: 3857);
        var group = CreateGroup("mixed", "owner", [geographic, webMercator]);
        var service = CreateService([("geographic", geographic), ("mercator", webMercator)], [group]);

        var targets = await service.GetPublishedTargetsAsync(ServiceType.WMTS, "trace");
        Assert.DoesNotContain(targets, target => target.Name == "mixed");
        Assert.Contains(targets, target => target.Name == "geographic" && target.Srids.SequenceEqual([4326]));
        Assert.Contains(targets, target => target.Name == "mercator" && target.Srids.SequenceEqual([3857]));

        var gridSets = new GridSetStore();
        await gridSets.RefreshAsync([]);
        var wmtsService = new WmtsService(new StubGraphicsProvider(), service, new AllowPermission(),
            new StubHttpClientFactory(), gridSets);
        using var capabilities = await wmtsService.GetCapabilitiesAsync("1.0.0", "application/xml", Arguments());
        var xml = XDocument.Parse(await ReadAsync(capabilities.Stream));
        var wmtsNs = XNamespace.Get(WmtsNamespace);
        var ows = XNamespace.Get(OwsNamespace);
        var layers = xml.Root.Element(wmtsNs + "Contents").Elements(wmtsNs + "Layer").ToList();
        Assert.DoesNotContain(layers,
            layer => layer.Element(ows + "Identifier").Value == "owner:mixed");

        var geographicLayer = Assert.Single(layers,
            layer => layer.Element(ows + "Identifier").Value == "geographic");
        var links = geographicLayer.Elements(wmtsNs + "TileMatrixSetLink")
            .Select(link => link.Element(wmtsNs + "TileMatrixSet").Value).ToList();
        await AssertLinksUseSrid(gridSets, links, 4326);
    }

    private static async Task AssertLinksUseSrid(GridSetStore gridSets, List<string> links, int srid)
    {
        Assert.NotEmpty(links);
        var all = await gridSets.GetAllAsync();
        Assert.All(links, link => Assert.Equal(srid, all.Single(grid => grid.Name == link).SRID));
    }

    private static Dictionary<string, object> Arguments() => new()
    {
        ["ServiceUrl"] = "https://example.test/wms"
    };

    private static WmsService CreateWms(LayerQueryService service)
        => new(new AllowPermission(), new StubGraphicsProvider(), new StubHttpClientFactory(), service);

    private static async Task AssertMapSucceeds(WmsService wms, string layers)
    {
        using var result = await wms.GetMapAsync(layers, "", "EPSG:4326", "-10,-10,10,10", 64, 64,
            "image/png", false, null, 0, null, null, new Dictionary<string, object>());
        Assert.True(result.IsSuccess(), result.Message);
        Assert.NotNull(result.Stream);
        Assert.True(result.Stream.Length > 0);
    }

    private static async Task<string> ReadAsync(Stream stream)
    {
        using var reader = new StreamReader(stream, leaveOpen: true);
        return await reader.ReadToEndAsync();
    }

    private static LayerQueryService CreateService((string Name, Layer Layer)[] layers, LayerGroup[] groups)
        => new(new GroupStore(groups.ToDictionary(x => x.Name, StringComparer.Ordinal)),
            new LayerStore(layers.ToDictionary(x => x.Name, x => x.Layer, StringComparer.Ordinal)));

    private static Layer CreateLayer(string name, string resourceGroup = null, int srid = 4326)
    {
        var group = string.IsNullOrEmpty(resourceGroup)
            ? null
            : new ResourceGroup { Id = resourceGroup, Name = resourceGroup };
        var layer = new Layer(group, new HashSet<ServiceType> { ServiceType.WMS, ServiceType.WMTS }, name,
            new StubVectorSource { Name = name, Srid = srid }, [], new Envelope(-180, 180, -90, 90))
        {
            Buffers = []
        };
        layer.ConfigureStyles([new StyleSheet([], $"{name}-default")], $"{name}-default");
        return layer;
    }

    private static LayerGroup CreateGroup(string name, string resourceGroup, Layer[] layers)
    {
        var group = string.IsNullOrEmpty(resourceGroup)
            ? null
            : new ResourceGroup { Id = resourceGroup, Name = resourceGroup };
        return new LayerGroup
        {
            Name = name,
            ResourceGroup = group,
            Services = new HashSet<ServiceType> { ServiceType.WMS, ServiceType.WMTS },
            Layers = layers.ToList()
        };
    }

    private sealed class AllowPermission : IPermissionService
    {
        public ValueTask<bool> EnforceAsync(string action, string resource, PolicyEffect policyEffect)
            => ValueTask.FromResult(true);
    }

    private sealed class LayerStore(Dictionary<string, Layer> layers) : ILayerStore
    {
        public Task RefreshAsync(List<JObject> configurations) => Task.CompletedTask;

        public ValueTask<Layer> FindAsync(string layerName)
            => ValueTask.FromResult(layers.TryGetValue(layerName, out var item) ? item.Clone() : null);

        public ValueTask<Layer> FindAsync(string resourceGroupName, string layerName)
        {
            if (string.IsNullOrEmpty(resourceGroupName) ||
                !layers.TryGetValue(layerName, out var item) ||
                item.ResourceGroup?.Name != resourceGroupName)
            {
                return ValueTask.FromResult<Layer>(null);
            }

            return ValueTask.FromResult(item.Clone());
        }

        public ValueTask<List<Layer>> GetAllAsync()
            => ValueTask.FromResult(layers.Values.Select(x => x.Clone()).ToList());

        public ValueTask<List<Layer>> GetListAsync(string resourceGroupName)
            => ValueTask.FromResult(layers.Values
                .Where(x => x.ResourceGroup?.Name == resourceGroupName)
                .Select(x => x.Clone()).ToList());
    }

    private sealed class GroupStore(Dictionary<string, LayerGroup> groups) : ILayerGroupStore
    {
        public Task RefreshAsync(List<JObject> configurations) => Task.CompletedTask;

        public ValueTask<LayerGroup> FindAsync(string resourceGroup, string layerGroupName)
        {
            if (string.IsNullOrEmpty(resourceGroup) ||
                !groups.TryGetValue(layerGroupName, out var group) ||
                group.ResourceGroup?.Name != resourceGroup)
            {
                return ValueTask.FromResult<LayerGroup>(null);
            }

            return ValueTask.FromResult(group.Clone());
        }

        public ValueTask<LayerGroup> FindAsync(string layerGroupName)
            => ValueTask.FromResult(groups.TryGetValue(layerGroupName, out var group) ? group.Clone() : null);

        public ValueTask<List<LayerGroup>> GetAllAsync()
            => ValueTask.FromResult(groups.Values.Select(x => x.Clone()).ToList());

        public ValueTask<List<LayerGroup>> GetListAsync(string resourceGroup)
            => ValueTask.FromResult(groups.Values
                .Where(x => x.ResourceGroup?.Name == resourceGroup)
                .Select(x => x.Clone()).ToList());
    }

    private sealed class StubVectorSource : VectorSourceBase
    {
        public override Envelope Envelope => new(-180, 180, -90, 90);

        public override async IAsyncEnumerable<Feature> GetFeaturesAsync(Envelope extent, string filter,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            yield break;
        }

        public override ISource Clone() => new StubVectorSource
        {
            Name = Name,
            Srid = Srid,
            CoordinateSystem = CoordinateSystem
        };

        public override void Dispose()
        {
        }

        public override Task LoadAsync() => Task.CompletedTask;
    }

    private sealed class StubGraphicsProvider : IGraphicsServiceProvider
    {
        public IGraphicsService Create(int width, int height) => new StubGraphics();
    }

    private sealed class StubGraphics : IGraphicsService
    {
        public string TraceIdentifier { get; set; }
        public int Width => 64;
        public int Height => 64;

        public Stream GetImage(string format, bool bordered = false) => new MemoryStream([1, 2, 3]);

        public void Render(Envelope extent, Envelope geometry, ImageData image, RasterStyle style)
        {
        }

        public void Render(Envelope extent, Envelope geometry, ImageData image, RasterStyle style,
            ExpressionContext context)
        {
        }

        public void Render(Envelope extent, Geometry geometry, VectorStyle style, ExpressionContext context)
        {
        }

        public void Dispose()
        {
        }
    }

    private sealed class StubHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }
}
