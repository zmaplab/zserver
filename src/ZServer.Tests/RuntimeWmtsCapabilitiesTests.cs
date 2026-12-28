using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json.Linq;
using SkiaSharp;
using Xunit;
using ZMap;
using ZMap.Configuration;
using ZMap.Engine.Rendering;
using ZMap.Engine.Runtime;
using ZMap.Model;
using ZMap.Permission;
using ZMap.Rendering;
using ZMap.Renderer.SkiaSharp;
using ZMap.Source;
using ZMap.Style;
using ZMap.TileGrid;
using ZServer.Caching;
using ZServer.Protocol;
using ZServer.Runtime;

namespace ZServer.Tests;

/// <summary>验证 Runtime WMTS 能力文档只广告授权目标和可编码格式。</summary>
public class RuntimeWmtsCapabilitiesTests
{
    /// <summary>能力文档包含 Runtime 图层、样式、格式和矩阵。</summary>
    [Fact]
    public async Task EmitsRuntimeLayerAndTileMatrix()
    {
        var provider = new FakeProvider();
        var model = CreateModel(provider);
        using var snapshots = new TestRuntimeSnapshots((_, version, _) =>
            Task.FromResult(new RuntimeSnapshotBuilder().Build(model, version, new FakeGridSetStore())));
        await snapshots.PublishAsync([]);
        var backend = new FakeBackend();
        var permission = new AllowAllPermissionService();
        var service = new RuntimeWmtsRenderService(
            snapshots,
            new RenderService(backend),
            permission);

        using var result = await service.GetCapabilitiesAsync(new Dictionary<string, object>(),
            CancellationToken.None);
        using var reader = new StreamReader(result.Stream);
        var xml = await reader.ReadToEndAsync();

        Assert.Contains("roads", xml, StringComparison.Ordinal);
        Assert.Contains("roads-style", xml, StringComparison.Ordinal);
        Assert.Contains("image/png", xml, StringComparison.Ordinal);
        Assert.Contains("EPSG:4326", xml, StringComparison.Ordinal);
        Assert.Contains("<ows:Identifier>0</ows:Identifier>", xml, StringComparison.Ordinal);
        var document = XDocument.Parse(xml);
        var wmts = XNamespace.Get("http://www.opengis.net/wmts/1.0");
        var ows = XNamespace.Get("http://www.opengis.net/ows/1.1");
        var layer = Assert.Single(document.Root.Element(wmts + "Contents").Elements(wmts + "Layer"),
            item => (string)item.Element(ows + "Identifier") == "default:roads");
        var sourceBounds = Assert.Single(layer.Elements(ows + "BoundingBox"));
        Assert.Equal("urn:ogc:def:crs:EPSG::4326", (string)sourceBounds.Attribute("crs"));
        Assert.Equal("0 0", (string)sourceBounds.Element(ows + "LowerCorner"));
        Assert.Equal("1 1", (string)sourceBounds.Element(ows + "UpperCorner"));
        var wgs84Bounds = Assert.Single(layer.Elements(ows + "WGS84BoundingBox"));
        Assert.Equal("0 0", (string)wgs84Bounds.Element(ows + "LowerCorner"));
        Assert.Equal("1 1", (string)wgs84Bounds.Element(ows + "UpperCorner"));
    }

    /// <summary>WMS 和 WMTS 能力文档广告当前图片后端实际支持的格式。</summary>
    /// <param name="protocol">验证 WMS 或 WMTS 能力文档。</param>
    [Theory]
    [InlineData(ServiceType.WMS)]
    [InlineData(ServiceType.WMTS)]
    public async Task CapabilitiesAdvertiseBackendFormats(ServiceType protocol)
    {
        using var snapshots = new TestRuntimeSnapshots((_, version, _) =>
            Task.FromResult(new RuntimeSnapshotBuilder().Build(CreateModel(new FakeProvider(), protocol),
                version, new FakeGridSetStore())));
        await snapshots.PublishAsync([]);
        var backend = new SkiaImageRenderBackend();
        var render = new RenderService(backend);
        var permission = new AllowAllPermissionService();
        using var result = protocol == ServiceType.WMS
            ? await new RuntimeWmsRenderService(snapshots, render, permission)
                .GetCapabilitiesAsync("1.1.1", new Dictionary<string, object>())
            : await new RuntimeWmtsRenderService(snapshots, render, permission)
                .GetCapabilitiesAsync(new Dictionary<string, object>());
        using var reader = new StreamReader(result.Stream);
        var document = XDocument.Parse(await reader.ReadToEndAsync());
        var wmts = XNamespace.Get("http://www.opengis.net/wmts/1.0");
        var formats = protocol == ServiceType.WMS
            ? document.Root.Element("Capability").Element("Request").Element("GetMap")
                .Elements("Format").Select(element => element.Value).ToList()
            : Assert.Single(document.Root.Element(wmts + "Contents").Elements(wmts + "Layer"))
                .Elements(wmts + "Format").Select(element => element.Value).ToList();
        foreach (var format in backend.Capabilities.AdvertisedFormats)
            Assert.Contains(format, formats);
        Assert.Contains("image/png", formats);
        Assert.Contains("image/jpeg", formats);
        Assert.Contains("image/webp", formats);
        Assert.DoesNotContain("image/png8", formats);
        Assert.DoesNotContain("image/jpg", formats);
    }

    /// <summary>不支持的格式在授权、打开数据源和访问 WMTS 缓存之前被拒绝。</summary>
    /// <param name="protocol">验证 WMS 或 WMTS 请求。</param>
    [Theory]
    [InlineData(ServiceType.WMS)]
    [InlineData(ServiceType.WMTS)]
    public async Task InvalidFormatIsRejectedBeforeSelectionAndCache(ServiceType protocol)
    {
        var provider = new FakeProvider();
        using var snapshots = new TestRuntimeSnapshots((_, version, _) =>
            Task.FromResult(new RuntimeSnapshotBuilder().Build(CreateModel(provider, protocol),
                version, new FakeGridSetStore())));
        await snapshots.PublishAsync([]);
        using var lease = snapshots.Acquire();
        var render = new RenderService(new SkiaImageRenderBackend());
        var permission = new AllowAllPermissionService();
        var arguments = new Dictionary<string, object>();
        using var cache = new FileTileCache();
        using var result = protocol == ServiceType.WMS
            ? await new RuntimeWmsRenderService(snapshots, render, permission)
                .GetMapAsync("roads", "", "EPSG:4326", "0,0,1,1", 64, 64, "image/svg+xml",
                    false, null, null, null, arguments)
            : await new RuntimeWmtsRenderService(snapshots, render, permission, tileCache: cache)
                .GetTileAsync("roads", "", "image/svg+xml", "EPSG:4326", "0", 0, 0, null, arguments);
        Assert.Equal("InvalidFormat", result.Code);
        Assert.Empty(permission.Calls);
        Assert.Equal(0, provider.OpenCount);
        Assert.Null(lease.Snapshot.GetResource<TileCacheVersion>());
        if (protocol == ServiceType.WMS)
        {
            using var transparent = await new RuntimeWmsRenderService(snapshots, render, permission)
                .GetMapAsync("roads", "", "EPSG:4326", "0,0,1,1", 64, 64, "image/jpeg",
                    true, null, null, null, arguments);
            Assert.Equal("InvalidFormat", transparent.Code);
            Assert.Empty(permission.Calls);
        }
    }

    /// <summary>WMS 旧格式别名返回规范媒体类型及匹配的真实图像编码。</summary>
    /// <param name="format">请求的历史格式别名。</param>
    /// <param name="contentType">预期规范媒体类型。</param>
    /// <param name="signature">预期文件头字节。</param>
    [Theory]
    [InlineData("image/png8", "image/png", new byte[] { 0x89, 0x50, 0x4e, 0x47 })]
    [InlineData("image/png; mode=8bit", "image/png", new byte[] { 0x89, 0x50, 0x4e, 0x47 })]
    [InlineData("image/png; mode=24bit", "image/png", new byte[] { 0x89, 0x50, 0x4e, 0x47 })]
    [InlineData("IMAGE/PNG8", "image/png", new byte[] { 0x89, 0x50, 0x4e, 0x47 })]
    [InlineData("image/jpg", "image/jpeg", new byte[] { 0xff, 0xd8 })]
    public async Task WmsLegacyFormatAliasesEncodeCorrectly(string format, string contentType, byte[] signature)
    {
        using var snapshots = new TestRuntimeSnapshots((_, version, _) =>
            Task.FromResult(new RuntimeSnapshotBuilder().Build(CreateModel(new FakeProvider(), ServiceType.WMS), version)));
        await snapshots.PublishAsync([]);
        var service = new RuntimeWmsRenderService(snapshots, new RenderService(new SkiaImageRenderBackend()),
            new AllowAllPermissionService());
        using var result = await service.GetMapAsync("roads", "", "EPSG:4326", "0,0,1,1", 16, 16,
            format, false, null, null, null, new Dictionary<string, object>());
        Assert.Null(result.Code);
        Assert.Equal(contentType, result.ContentType);
        using var bytes = new MemoryStream();
        await result.Stream.CopyToAsync(bytes);
        Assert.True(bytes.Length > signature.Length);
        Assert.Equal(signature, bytes.ToArray().Take(signature.Length));
    }

    /// <summary>WMS 不透明请求使用背景色，透明请求保持透明像素。</summary>
    [Fact]
    public async Task WmsBackgroundAndTransparencyArePreserved()
    {
        using var snapshots = new TestRuntimeSnapshots((_, version, _) =>
            Task.FromResult(new RuntimeSnapshotBuilder().Build(CreateModel(new FakeProvider(), ServiceType.WMS), version)));
        await snapshots.PublishAsync([]);
        var service = new RuntimeWmsRenderService(snapshots, new RenderService(new SkiaImageRenderBackend()),
            new AllowAllPermissionService());
        var arguments = new Dictionary<string, object>();
        using var opaque = await service.GetMapAsync("roads", "", "EPSG:4326", "0,0,1,1", 16, 16,
            "image/png", false, "0x112233", null, null, arguments);
        Assert.Null(opaque.Code);
        using var opaqueBitmap = SKBitmap.Decode(opaque.Stream);
        var pixel = opaqueBitmap.GetPixel(0, 0);
        Assert.Equal((byte)17, pixel.Red);
        Assert.Equal((byte)34, pixel.Green);
        Assert.Equal((byte)51, pixel.Blue);
        Assert.Equal((byte)255, pixel.Alpha);
        using var transparent = await service.GetMapAsync("roads", "", "EPSG:4326", "0,0,1,1", 16, 16,
            "image/png", true, null, null, null, arguments);
        Assert.Null(transparent.Code);
        using var transparentBitmap = SKBitmap.Decode(transparent.Stream);
        Assert.Equal(0, transparentBitmap.GetPixel(0, 0).Alpha);
    }

    /// <summary>WMTS 的 PNG 和 WebP 瓦片保持透明背景。</summary>
    /// <param name="format">支持透明的输出格式。</param>
    [Theory]
    [InlineData("image/png")]
    [InlineData("image/webp")]
    public async Task RuntimeTransparentTileFormatsPreserveAlpha(string format)
    {
        using var snapshots = new TestRuntimeSnapshots((_, version, _) =>
            Task.FromResult(new RuntimeSnapshotBuilder().Build(CreateModel(new FakeProvider()), version,
                new FakeGridSetStore())));
        await snapshots.PublishAsync([]);
        var service = new RuntimeWmtsRenderService(snapshots,
            new RenderService(new SkiaImageRenderBackend()), new AllowAllPermissionService());
        using var result = await service.GetTileAsync("roads", "", format, "EPSG:4326", "0", 0, 0,
            null, new Dictionary<string, object>());
        Assert.Null(result.Code);
        Assert.Equal(format, result.ContentType);
        using var bitmap = SKBitmap.Decode(result.Stream);
        Assert.Equal(0, bitmap.GetPixel(4, 4).Alpha);
    }

    /// <summary>WMTS 和 XYZ 对 JPEG 别名输出白色不透明瓦片并使用规范缓存扩展名。</summary>
    /// <param name="format">请求的 JPEG 媒体类型。</param>
    /// <param name="matrixSet">WMTS 或 XYZ 使用的矩阵集。</param>
    [Theory]
    [InlineData("image/jpeg", "EPSG:4326")]
    [InlineData("image/jpg", "EPSG:4326")]
    [InlineData("image/jpeg", "EPSG:3857")]
    public async Task JpegTilesUseOpaqueWhiteBackground(string format, string matrixSet)
    {
        using var snapshots = new TestRuntimeSnapshots((_, version, _) =>
            Task.FromResult(new RuntimeSnapshotBuilder().Build(CreateModel(new FakeProvider()), version,
                new FakeGridSetStore(withWebMercator: true))));
        await snapshots.PublishAsync([]);
        using var cache = new FileTileCache();
        using var lease = snapshots.Acquire();
        var service = new RuntimeWmtsRenderService(snapshots,
            new RenderService(new SkiaImageRenderBackend()), new AllowAllPermissionService(), tileCache: cache);
        using var result = await service.GetTileAsync("roads", "", format, matrixSet, "0", 0, 0,
            null, new Dictionary<string, object>());
        Assert.Null(result.Code);
        Assert.Equal("image/jpeg", result.ContentType);
        using var bytes = new MemoryStream();
        await result.Stream.CopyToAsync(bytes);
        Assert.Equal(new byte[] { 0xff, 0xd8 }, bytes.ToArray().Take(2));
        using var bitmap = SKBitmap.Decode(bytes.ToArray());
        var pixel = bitmap.GetPixel(4, 4);
        Assert.Equal(new SKColor(255, 255, 255, 255), pixel);
        var key = new TileCacheKey("roads", null, "image/jpeg", matrixSet, "0", 0, 0, false, "");
        var path = cache.GetPath(key, lease.Snapshot.GetResource<TileCacheVersion>());
        Assert.Equal(".jpeg", Path.GetExtension(path));
        Assert.True(File.Exists(path));
    }

    /// <summary>WMS 在授权和数据源读取前拒绝无效范围、尺寸和未知格式参数。</summary>
    /// <param name="bbox">请求范围。</param>
    /// <param name="width">请求宽度。</param>
    /// <param name="format">请求格式。</param>
    /// <param name="code">预期协议错误码。</param>
    [Theory]
    [InlineData("NaN,0,10,10", 16, "image/png", "InvalidBBox")]
    [InlineData("0,0,Infinity,10", 16, "image/png", "InvalidBBox")]
    [InlineData("0,0,1,1", 4097, "image/png", "MissingOrInvalidParameter")]
    [InlineData("0,0,1,1", 0, "image/png", "MissingOrInvalidParameter")]
    [InlineData("0,0,1,1", 16, "image/png; foo=bar", "InvalidFormat")]
    [InlineData("0,0,1,1", 16, "image/png; mode=16bit", "InvalidFormat")]
    [InlineData("0,0,1,1", 16, "image/jpg; foo=bar", "InvalidFormat")]
    public async Task InvalidWmsInputsAreRejectedBeforeSelection(string bbox, int width, string format, string code)
    {
        var provider = new FakeProvider();
        using var snapshots = new TestRuntimeSnapshots((_, version, _) =>
            Task.FromResult(new RuntimeSnapshotBuilder().Build(CreateModel(provider, ServiceType.WMS), version)));
        await snapshots.PublishAsync([]);
        var permission = new AllowAllPermissionService();
        var service = new RuntimeWmsRenderService(snapshots, new RenderService(new SkiaImageRenderBackend()), permission);
        using var result = await service.GetMapAsync("roads", "", "EPSG:4326", bbox, width, 16,
            format, false, null, null, null, new Dictionary<string, object>());
        Assert.Equal(code, result.Code);
        Assert.Empty(permission.Calls);
        Assert.Equal(0, provider.OpenCount);
    }

    /// <summary>要素查询拒绝非有限范围，且不执行授权或数据读取。</summary>
    [Fact]
    public async Task FeatureInfoRejectsNonFiniteBounds()
    {
        var provider = new FakeProvider();
        using var snapshots = new TestRuntimeSnapshots((_, version, _) =>
            Task.FromResult(new RuntimeSnapshotBuilder().Build(CreateModel(provider, ServiceType.WMS), version)));
        await snapshots.PublishAsync([]);
        var permission = new AllowAllPermissionService();
        var service = new RuntimeWmsFeatureInfoService(snapshots, permission);
        var result = await service.GetFeatureInfoAsync("roads", "EPSG:4326", "0,0,Infinity,10",
            16, 16, "application/json", 1, 1, 1, null, null);
        Assert.Equal("InvalidBBox", result.Code);
        Assert.Empty(permission.Calls);
        Assert.Equal(0, provider.OpenCount);
    }

    /// <summary>刷新后能力文档使用新网格，先前租约仍保持原网格版本。</summary>
    [Fact]
    public async Task GridSetsFollowSnapshotVersion()
    {
        using var snapshots = new TestRuntimeSnapshots((_, version, _) =>
            Task.FromResult(new RuntimeSnapshotBuilder().Build(
                CreateModel(new FakeProvider()), version,
                new FakeGridSetStore(version == 1 ? "old-grid" : "new-grid"))));
        await snapshots.PublishAsync([]);
        using var old = snapshots.Acquire();
        await snapshots.PublishAsync([]);

        var service = new RuntimeWmtsRenderService(snapshots, new RenderService(new FakeBackend()),
            new AllowAllPermissionService());
        using var result = await service.GetCapabilitiesAsync(new Dictionary<string, object>());
        using var reader = new StreamReader(result.Stream);
        var xml = await reader.ReadToEndAsync();
        Assert.Contains("new-grid", xml, StringComparison.Ordinal);
        Assert.DoesNotContain("old-grid", xml, StringComparison.Ordinal);
        Assert.True(old.Snapshot.TryGetGridSet("old-grid", out _));
        Assert.False(old.Snapshot.TryGetGridSet("new-grid", out _));
    }

    /// <summary>WMS 能力文档只广告可请求且授权完整的图层组，并保留服务地址。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WmsCapabilitiesAdvertiseAuthorizedGroup(bool allowGroup)
    {
        using var snapshots = new TestRuntimeSnapshots((_, version, _) =>
            Task.FromResult(new RuntimeSnapshotBuilder().Build(
                CreateModel(new FakeProvider(), ServiceType.WMS, withGroup: true), version)));
        await snapshots.PublishAsync([]);
        var service = new RuntimeWmsRenderService(snapshots, new RenderService(new SkiaImageRenderBackend()),
            new GroupPermission(allowGroup));
        using var result = await service.GetCapabilitiesAsync("1.1.1",
            new Dictionary<string, object> { ["ServiceUrl"] = "https://example.test/wms" });
        using var reader = new StreamReader(result.Stream);
        var document = XDocument.Parse(await reader.ReadToEndAsync());
        var root = document.Root;
        Assert.Equal("https://example.test/wms",
            root.Element("Service").Element("OnlineResource").Attribute(XNamespace.Get("http://www.w3.org/1999/xlink") + "href").Value);
        var layers = root.Element("Capability").Element("Layer").Elements("Layer");
        Assert.Contains(layers, layer => (string)layer.Element("Name") == "default:roads");
        Assert.All(layers.SelectMany(layer => layer.Elements("Style")),
            style => Assert.NotNull(style.Element("Title")));
        if (allowGroup)
        {
            Assert.Contains(layers, layer => (string)layer.Element("Name") == "default:transport");
            var group = Assert.Single(layers, layer => (string)layer.Element("Name") == "default:transport");
            Assert.Equal(["roads"], group.Elements("Layer").Select(layer => (string)layer.Element("Name")));
            using var map = await service.GetMapAsync("default:transport", "", "EPSG:4326", "0,0,1,1",
                64, 64, "image/png", true, null, null, null, new Dictionary<string, object>());
            Assert.Null(map.Code);
            Assert.True(map.Stream.Length > 0);
        }
        else
            Assert.DoesNotContain(layers, layer => (string)layer.Element("Name") == "default:transport");
    }

    /// <summary>WMS 图层组能力文档按配置顺序列出成员图层。</summary>
    [Fact]
    public async Task WmsCapabilitiesListGroupMembersInOrder()
    {
        using var snapshots = new TestRuntimeSnapshots((_, version, _) =>
        {
            var original = CreateModel(new FakeProvider(), ServiceType.WMS, withGroup: true);
            var second = original.Layers["roads"] with { Id = "lakes", Name = "lakes" };
            var group = original.Groups["transport"] with { LayerIds = ["roads", "lakes"] };
            var model = new ConfigurationModel(original.ResourceGroups, original.Sources, original.StyleSheets,
                original.Layers.Add("lakes", second), original.Groups.SetItem("transport", group));
            return Task.FromResult(new RuntimeSnapshotBuilder().Build(model, version));
        });
        await snapshots.PublishAsync([]);
        var service = new RuntimeWmsRenderService(snapshots, new RenderService(new FakeBackend()),
            new AllowAllPermissionService());
        using var result = await service.GetCapabilitiesAsync("1.1.1", new Dictionary<string, object>());
        using var reader = new StreamReader(result.Stream);
        var document = XDocument.Parse(await reader.ReadToEndAsync());
        var groupElement = Assert.Single(document.Root.Element("Capability").Element("Layer").Elements("Layer"),
            layer => (string)layer.Element("Name") == "default:transport");
        Assert.Equal(["roads", "lakes"],
            groupElement.Elements("Layer").Select(layer => (string)layer.Element("Name")));
    }

    /// <summary>WMTS 能力文档按授权广告图层组、共同网格及服务操作地址。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WmtsCapabilitiesAdvertiseAuthorizedGroup(bool allowGroup)
    {
        using var snapshots = new TestRuntimeSnapshots((_, version, _) =>
            Task.FromResult(new RuntimeSnapshotBuilder().Build(
                CreateModel(new FakeProvider(), ServiceType.WMTS, withGroup: true), version,
                new FakeGridSetStore())));
        await snapshots.PublishAsync([]);
        var service = new RuntimeWmtsRenderService(snapshots, new RenderService(new SkiaImageRenderBackend()),
            new GroupPermission(allowGroup));
        using var result = await service.GetCapabilitiesAsync(
            new Dictionary<string, object> { ["ServiceUrl"] = "https://example.test/wmts" });
        using var reader = new StreamReader(result.Stream);
        var document = XDocument.Parse(await reader.ReadToEndAsync());
        var ns = XNamespace.Get("http://www.opengis.net/wmts/1.0");
        var ows = XNamespace.Get("http://www.opengis.net/ows/1.1");
        var xlink = XNamespace.Get("http://www.w3.org/1999/xlink");
        var operations = document.Root.Element(ows + "OperationsMetadata").Elements(ows + "Operation");
        Assert.Contains(operations, operation => (string)operation.Attribute("name") == "GetTile" &&
            (string)operation.Element(ows + "DCP").Element(ows + "HTTP").Element(ows + "Get")
                .Attribute(xlink + "href") == "https://example.test/wmts");
        var layers = document.Root.Element(ns + "Contents").Elements(ns + "Layer");
        Assert.Contains(layers, layer => (string)layer.Element(ows + "Identifier") == "default:roads");
        var provider = document.Root.Element(ows + "ServiceProvider");
        Assert.Equal("ZServer", (string)provider.Element(ows + "ProviderName"));
        Assert.Equal("https://example.test/wmts", (string)provider.Element(ows + "ProviderSite").Attribute(xlink + "href"));
        Assert.Contains(operations, operation => (string)operation.Attribute("name") == "GetCapabilities");
        var matrixSet = Assert.Single(document.Root.Element(ns + "Contents").Elements(ns + "TileMatrixSet"),
            element => (string)element.Element(ows + "Identifier") == "EPSG:4326");
        Assert.Equal("urn:ogc:def:crs:EPSG::4326", (string)matrixSet.Element(ows + "SupportedCRS"));
        if (allowGroup)
        {
            Assert.Contains(layers, layer => (string)layer.Element(ows + "Identifier") == "default:transport" &&
                (string)layer.Element(ns + "TileMatrixSetLink").Element(ns + "TileMatrixSet") == "EPSG:4326");
            var group = Assert.Single(layers,
                layer => (string)layer.Element(ows + "Identifier") == "default:transport");
            Assert.All(group.Elements(ns + "Style"), style => Assert.NotNull(style.Element(ows + "Title")));
            using var tile = await service.GetTileAsync("default:transport", "", "image/png", "EPSG:4326",
                "0", 0, 0, null, new Dictionary<string, object>());
            Assert.Null(tile.Code);
            Assert.True(tile.Stream.Length > 0);
        }
        else
            Assert.DoesNotContain(layers, layer => (string)layer.Element(ows + "Identifier") == "default:transport");
    }

    /// <summary>组目标被允许但成员被拒绝时，WMS 和 WMTS 均不得广告该组。</summary>
    [Theory]
    [InlineData(ServiceType.WMS)]
    [InlineData(ServiceType.WMTS)]
    public async Task CapabilitiesHideGroupWhenMemberIsDenied(ServiceType protocol)
    {
        using var snapshots = new TestRuntimeSnapshots((_, version, _) =>
            Task.FromResult(new RuntimeSnapshotBuilder().Build(
                CreateModel(new FakeProvider(), protocol, withGroup: true), version, new FakeGridSetStore())));
        await snapshots.PublishAsync([]);
        var permission = new MemberDenyPermission();
        using var result = protocol == ServiceType.WMS
            ? await new RuntimeWmsRenderService(snapshots, new RenderService(new FakeBackend()), permission)
                .GetCapabilitiesAsync("1.1.1", new Dictionary<string, object>())
            : await new RuntimeWmtsRenderService(snapshots, new RenderService(new FakeBackend()), permission)
                .GetCapabilitiesAsync(new Dictionary<string, object>());
        using var reader = new StreamReader(result.Stream);
        var xml = await reader.ReadToEndAsync();
        Assert.DoesNotContain("default:transport", xml, StringComparison.Ordinal);
        Assert.DoesNotContain("default:roads", xml, StringComparison.Ordinal);
    }

    /// <summary>能力文档隐藏禁用目标及包含未发布成员的组，仅广告当前协议支持的目标。</summary>
    /// <param name="protocol">验证 WMS 或 WMTS 的发布白名单。</param>
    [Theory]
    [InlineData(ServiceType.WMS)]
    [InlineData(ServiceType.WMTS)]
    public async Task CapabilitiesRespectServiceWhitelistAndDisabledTargets(ServiceType protocol)
    {
        using var snapshots = new TestRuntimeSnapshots((_, version, _) =>
        {
            var original = CreateModel(new FakeProvider(), protocol, withGroup: true);
            var roads = original.Layers["roads"];
            var other = roads with
            {
                Id = "other", Name = "other", Services = ImmutableHashSet<ServiceType>.Empty.Add(
                    protocol == ServiceType.WMS ? ServiceType.WMTS : ServiceType.WMS)
            };
            var disabled = roads with { Id = "disabled", Name = "disabled", Enabled = false };
            var complete = original.Groups["transport"];
            var partial = complete with { Id = "partial", Name = "partial", LayerIds = ["roads", "other"] };
            var disabledGroup = complete with { Id = "disabled-group", Name = "disabled-group", Enabled = false };
            var model = new ConfigurationModel(original.ResourceGroups, original.Sources, original.StyleSheets,
                original.Layers.Add("other", other).Add("disabled", disabled),
                original.Groups.Add("partial", partial).Add("disabled-group", disabledGroup));
            return Task.FromResult(new RuntimeSnapshotBuilder().Build(model, version, new FakeGridSetStore()));
        });
        await snapshots.PublishAsync([]);
        var render = new RenderService(new FakeBackend());
        var permission = new AllowAllPermissionService();
        using var result = protocol == ServiceType.WMS
            ? await new RuntimeWmsRenderService(snapshots, render, permission)
                .GetCapabilitiesAsync("1.1.1", new Dictionary<string, object>())
            : await new RuntimeWmtsRenderService(snapshots, render, permission)
                .GetCapabilitiesAsync(new Dictionary<string, object>());
        using var reader = new StreamReader(result.Stream);
        var document = XDocument.Parse(await reader.ReadToEndAsync());
        var wmts = XNamespace.Get("http://www.opengis.net/wmts/1.0");
        var ows = XNamespace.Get("http://www.opengis.net/ows/1.1");
        var names = protocol == ServiceType.WMS
            ? document.Root.Element("Capability").Element("Layer").Elements("Layer")
                .Select(layer => (string)layer.Element("Name")).ToList()
            : document.Root.Element(wmts + "Contents").Elements(wmts + "Layer")
                .Select(layer => (string)layer.Element(ows + "Identifier")).ToList();
        Assert.Contains("default:roads", names);
        Assert.Contains("default:transport", names);
        Assert.DoesNotContain("default:other", names);
        Assert.DoesNotContain("default:disabled", names);
        Assert.DoesNotContain("default:partial", names);
        Assert.DoesNotContain("default:disabled-group", names);
    }

    /// <summary>成员坐标系不同的图层组不能广告为可请求的 WMTS 图层。</summary>
    [Fact]
    public async Task WmtsCapabilitiesHideGroupWithDisjointSourceSrids()
    {
        var provider = new FakeProvider();
        using var snapshots = new TestRuntimeSnapshots((_, version, _) =>
        {
            var original = CreateModel(provider, withGroup: true);
            var source = new DatabaseSourceDefinition
            {
                Id = "buildings", Name = "buildings", ConnectionProfileId = "legacy",
                TableOrView = "buildings"
            };
            var catalog = new SourceCatalog(original.Sources.Profiles,
                original.Sources.Sources.Add("buildings", source),
                original.Sources.SourceInfos.Add("buildings", new SourceInfo
                {
                    Srid = 3857, Format = "postgis", Extent = new ModelExtent(0, 0, 1, 1)
                }),
                ImmutableDictionary<string, ResolvedConnectionProfile>.Empty,
                ImmutableDictionary<string, RemoteEndpointProfileDefinition>.Empty,
                ImmutableDictionary<string, ISourceProvider>.Empty.Add("roads", provider).Add("buildings", provider),
                [provider], null, [], null);
            var second = original.Layers["roads"] with
            {
                Id = "buildings", Name = "buildings", DataBinding = new LayerDataBinding { SourceId = "buildings" }
            };
            var group = original.Groups["transport"] with { LayerIds = ["roads", "buildings"] };
            var model = new ConfigurationModel(original.ResourceGroups, catalog, original.StyleSheets,
                original.Layers.Add("buildings", second), original.Groups.SetItem("transport", group));
            return Task.FromResult(new RuntimeSnapshotBuilder().Build(model, version,
                new FakeGridSetStore(withWebMercator: true)));
        });
        await snapshots.PublishAsync([]);
        var service = new RuntimeWmtsRenderService(snapshots, new RenderService(new FakeBackend()),
            new AllowAllPermissionService());
        using var result = await service.GetCapabilitiesAsync(new Dictionary<string, object>());
        using var reader = new StreamReader(result.Stream);
        var document = XDocument.Parse(await reader.ReadToEndAsync());
        var wmts = XNamespace.Get("http://www.opengis.net/wmts/1.0");
        var ows = XNamespace.Get("http://www.opengis.net/ows/1.1");
        var layers = document.Root.Element(wmts + "Contents").Elements(wmts + "Layer");
        Assert.Contains(layers, layer => (string)layer.Element(ows + "Identifier") == "default:roads");
        Assert.Contains(layers, layer => (string)layer.Element(ows + "Identifier") == "default:buildings");
        Assert.DoesNotContain(layers, layer => (string)layer.Element(ows + "Identifier") == "default:transport");
        var roads = Assert.Single(layers, layer => (string)layer.Element(ows + "Identifier") == "default:roads");
        var buildings = Assert.Single(layers, layer => (string)layer.Element(ows + "Identifier") == "default:buildings");
        Assert.Equal(["EPSG:4326"], roads.Elements(wmts + "TileMatrixSetLink")
            .Select(link => (string)link.Element(wmts + "TileMatrixSet")));
        Assert.Equal(["EPSG:3857"], buildings.Elements(wmts + "TileMatrixSetLink")
            .Select(link => (string)link.Element(wmts + "TileMatrixSet")));
    }

    /// <summary>同名图层与限定组都可在能力文档中区分并实际请求。</summary>
    /// <param name="protocol">验证 WMS 或 WMTS 的目标名称。</param>
    [Theory]
    [InlineData(ServiceType.WMS)]
    [InlineData(ServiceType.WMTS)]
    public async Task CapabilitiesDisambiguateSameNameLayerAndGroup(ServiceType protocol)
    {
        using var snapshots = new TestRuntimeSnapshots((_, version, _) =>
        {
            var original = CreateModel(new FakeProvider(), protocol, withGroup: true);
            var group = original.Groups["transport"] with { Id = "roads", Name = "roads" };
            var model = new ConfigurationModel(original.ResourceGroups, original.Sources, original.StyleSheets,
                original.Layers, original.Groups.Remove("transport").Add("roads", group));
            return Task.FromResult(new RuntimeSnapshotBuilder().Build(model, version, new FakeGridSetStore()));
        });
        await snapshots.PublishAsync([]);
        var render = new RenderService(new SkiaImageRenderBackend());
        var permission = new AllowAllPermissionService();
        var arguments = new Dictionary<string, object>();
        if (protocol == ServiceType.WMS)
        {
            var service = new RuntimeWmsRenderService(snapshots, render, permission);
            using var capabilities = await service.GetCapabilitiesAsync("1.1.1", arguments);
            using var reader = new StreamReader(capabilities.Stream);
            var document = XDocument.Parse(await reader.ReadToEndAsync());
            var names = document.Root.Element("Capability").Element("Layer").Elements("Layer")
                .Select(layer => (string)layer.Element("Name")).ToList();
            Assert.Contains("roads", names);
            Assert.Contains("default:roads", names);
            foreach (var name in new[] { "roads", "default:roads" })
            {
                using var map = await service.GetMapAsync(name, "", "EPSG:4326", "0,0,1,1",
                    64, 64, "image/png", true, null, null, null, arguments);
                Assert.Null(map.Code);
                Assert.True(map.Stream.Length > 0);
            }
        }
        else
        {
            var service = new RuntimeWmtsRenderService(snapshots, render, permission);
            using var capabilities = await service.GetCapabilitiesAsync(arguments);
            using var reader = new StreamReader(capabilities.Stream);
            var document = XDocument.Parse(await reader.ReadToEndAsync());
            var wmts = XNamespace.Get("http://www.opengis.net/wmts/1.0");
            var ows = XNamespace.Get("http://www.opengis.net/ows/1.1");
            var names = document.Root.Element(wmts + "Contents").Elements(wmts + "Layer")
                .Select(layer => (string)layer.Element(ows + "Identifier")).ToList();
            Assert.Contains("roads", names);
            Assert.Contains("default:roads", names);
            foreach (var name in new[] { "roads", "default:roads" })
            {
                using var tile = await service.GetTileAsync(name, "", "image/png", "EPSG:4326", "0", 0, 0,
                    null, arguments);
                Assert.Null(tile.Code);
                Assert.True(tile.Stream.Length > 0);
            }
        }
    }

    /// <summary>默认样式不适用于数据源时，能力文档不能广告该图层或依赖它的组。</summary>
    [Theory]
    [InlineData(ServiceType.WMS)]
    [InlineData(ServiceType.WMTS)]
    public async Task CapabilitiesHideIncompatibleDefaultStyle(ServiceType protocol)
    {
        using var snapshots = new TestRuntimeSnapshots((_, version, _) =>
            Task.FromResult(new RuntimeSnapshotBuilder().Build(
                CreateModel(new FakeProvider(), protocol, withGroup: true, incompatibleStyle: true), version,
                new FakeGridSetStore())));
        await snapshots.PublishAsync([]);
        var permission = new AllowAllPermissionService();
        using var result = protocol == ServiceType.WMS
            ? await new RuntimeWmsRenderService(snapshots, new RenderService(new FakeBackend()), permission)
                .GetCapabilitiesAsync("1.1.1", new Dictionary<string, object>())
            : await new RuntimeWmtsRenderService(snapshots, new RenderService(new FakeBackend()), permission)
                .GetCapabilitiesAsync(new Dictionary<string, object>());
        using var reader = new StreamReader(result.Stream);
        var xml = await reader.ReadToEndAsync();
        Assert.DoesNotContain("default:transport", xml, StringComparison.Ordinal);
        Assert.DoesNotContain("default:roads", xml, StringComparison.Ordinal);
    }

    /// <summary>WMS 和 WMTS 能力文档通过一次批量授权检查所有候选资源。</summary>
    /// <param name="protocol">验证 WMS 或 WMTS 能力文档。</param>
    [Theory]
    [InlineData(ServiceType.WMS)]
    [InlineData(ServiceType.WMTS)]
    public async Task CapabilitiesUseBatchAuthorization(ServiceType protocol)
    {
        using var snapshots = new TestRuntimeSnapshots((_, version, _) =>
            Task.FromResult(new RuntimeSnapshotBuilder().Build(
                CreateModel(new FakeProvider(), protocol, withGroup: true), version, new FakeGridSetStore())));
        await snapshots.PublishAsync([]);
        var permission = new BatchRecordingPermission();
        var render = new RenderService(new FakeBackend());
        using var result = protocol == ServiceType.WMS
            ? await new RuntimeWmsRenderService(snapshots, render, permission)
                .GetCapabilitiesAsync("1.1.1", new Dictionary<string, object>())
            : await new RuntimeWmtsRenderService(snapshots, render, permission)
                .GetCapabilitiesAsync(new Dictionary<string, object>());

        Assert.Null(result.Code);
        Assert.Equal(1, permission.BatchCalls);
        Assert.Equal(0, permission.SingleCalls);
        Assert.Equal(["default", "default:transport", "roads"],
            permission.Resources.OrderBy(resource => resource).ToArray());
    }

    /// <summary>WMS 和 WMTS 地图渲染通过一次批量授权检查目标和组成员资源。</summary>
    /// <param name="protocol">验证 WMS 或 WMTS 渲染入口。</param>
    [Theory]
    [InlineData(ServiceType.WMS)]
    [InlineData(ServiceType.WMTS)]
    public async Task RenderUsesBatchAuthorization(ServiceType protocol)
    {
        using var snapshots = new TestRuntimeSnapshots((_, version, _) =>
            Task.FromResult(new RuntimeSnapshotBuilder().Build(
                CreateModel(new FakeProvider(), protocol, withGroup: true), version, new FakeGridSetStore())));
        await snapshots.PublishAsync([]);
        var permission = new BatchRecordingPermission();
        var render = new RenderService(new SkiaImageRenderBackend());
        using var result = protocol == ServiceType.WMS
            ? await new RuntimeWmsRenderService(snapshots, render, permission)
                .GetMapAsync("default:transport", "", "EPSG:4326", "0,0,1,1", 64, 64, "image/png",
                    true, null, null, null, new Dictionary<string, object>())
            : await new RuntimeWmtsRenderService(snapshots, render, permission)
                .GetTileAsync("default:transport", "", "image/png", "EPSG:4326", "0", 0, 0,
                    null, new Dictionary<string, object>());

        Assert.Null(result.Code);
        Assert.Equal(1, permission.BatchCalls);
        Assert.Equal(0, permission.SingleCalls);
        Assert.Equal(["default", "default:transport", "roads"],
            permission.Resources.OrderBy(resource => resource).ToArray());
    }

    /// <summary>JPEG 瓦片使用白色不透明背景并返回真实 JPEG 编码。</summary>
    [Theory]
    [InlineData("image/jpeg")]
    [InlineData("image/jpg")]
    public async Task RuntimeTileEncodesOpaqueWhiteJpeg(string format)
    {
        using var snapshots = new TestRuntimeSnapshots((_, version, _) =>
            Task.FromResult(new RuntimeSnapshotBuilder().Build(CreateModel(new FakeProvider()), version,
                new FakeGridSetStore())));
        await snapshots.PublishAsync([]);
        var service = new RuntimeWmtsRenderService(snapshots,
            new RenderService(new SkiaImageRenderBackend()), new AllowAllPermissionService());
        using var result = await service.GetTileAsync("roads", "", format, "EPSG:4326", "0", 0, 0,
            null, new Dictionary<string, object>());
        Assert.Null(result.Code);
        Assert.Equal("image/jpeg", result.ContentType);
        using var bytes = new MemoryStream();
        await result.Stream.CopyToAsync(bytes);
        var encoded = bytes.ToArray();
        Assert.True(encoded.Length > 2 && encoded[0] == 0xff && encoded[1] == 0xd8);
        using var bitmap = SKBitmap.Decode(encoded);
        Assert.NotNull(bitmap);
        var pixel = bitmap.GetPixel(4, 4);
        Assert.Equal(255, pixel.Alpha);
        Assert.InRange(pixel.Red, 254, 255);
        Assert.InRange(pixel.Green, 254, 255);
        Assert.InRange(pixel.Blue, 254, 255);
    }

    /// <summary>底部起算的内部网格对 WMTS 仍使用顶部起算行号。</summary>
    [Fact]
    public async Task BottomOriginOutputGridUsesTopOriginProtocolRows()
    {
        var provider = new FakeProvider();
        using var snapshots = new TestRuntimeSnapshots((_, version, _) =>
            Task.FromResult(new RuntimeSnapshotBuilder().Build(CreateModel(provider,
                extent: new ModelExtent(0, 0, 2, 2)), version, new FakeGridSetStore(bottomOrigin: true))));
        await snapshots.PublishAsync([]);
        var service = new RuntimeWmtsRenderService(snapshots,
            new RenderService(new SkiaImageRenderBackend()), new AllowAllPermissionService());
        using var result = await service.GetTileAsync("roads", "", "image/png", "EPSG:4326", "0", 0, 0,
            null, new Dictionary<string, object>());
        Assert.Null(result.Code);
        Assert.NotNull(provider.LastRequest);
        Assert.Equal(1, provider.LastRequest.Extent.MinY);
        Assert.Equal(2, provider.LastRequest.Extent.MaxY);
    }

    /// <summary>不完整的瓦片参数和越界行列在打开 Reader 或访问缓存前被拒绝。</summary>
    [Theory]
    [InlineData(null, "", null, "EPSG:4326", "0", 0, 0, "LayerNotDefined")]
    [InlineData("roads", "", null, null, "0", 0, 0, "InvalidTileMatrixSet")]
    [InlineData("roads", "", null, "missing", "0", 0, 0, "TileMatrixSetNotDefined")]
    [InlineData("roads", "", null, "EPSG:4326", "missing", 0, 0, "TileMatrixNotDefined")]
    [InlineData("roads", "", null, "EPSG:4326", "0", -1, 0, "TileOutOfRange")]
    [InlineData("roads", "", null, "EPSG:4326", "0", 0, 1, "TileOutOfRange")]
    [InlineData("roads,roads", "roads-style", null, "EPSG:4326", "0", 0, 0, "StyleDefinedError")]
    [InlineData("roads,roads", "", "filter", "EPSG:4326", "0", 0, 0, "FilterDefinedError")]
    public async Task RejectsInvalidTileRequests(string layers, string styles, string filter, string matrixSet,
        string matrix, int row, int col, string expectedCode)
    {
        var provider = new FakeProvider();
        using var snapshots = new TestRuntimeSnapshots((_, version, _) =>
            Task.FromResult(new RuntimeSnapshotBuilder().Build(CreateModel(provider), version,
                new FakeGridSetStore())));
        await snapshots.PublishAsync([]);
        var service = new RuntimeWmtsRenderService(snapshots, new RenderService(new FakeBackend()),
            new AllowAllPermissionService());
        using var result = await service.GetTileAsync(layers, styles, "image/png", matrixSet, matrix,
            row, col, filter, new Dictionary<string, object>());
        Assert.Equal(expectedCode, result.Code);
        Assert.Equal(0, provider.OpenCount);
    }

    /// <summary>未授权图层与不存在图层返回相同协议错误，并且不会打开数据源。</summary>
    [Fact]
    public async Task DeniedAndMissingTilesReturnSameProtocolError()
    {
        var provider = new FakeProvider();
        using var snapshots = new TestRuntimeSnapshots((_, version, _) =>
            Task.FromResult(new RuntimeSnapshotBuilder().Build(CreateModel(provider), version,
                new FakeGridSetStore())));
        await snapshots.PublishAsync([]);
        var service = new RuntimeWmtsRenderService(snapshots, new RenderService(new FakeBackend()),
            new DenyPermission());
        using var denied = await service.GetTileAsync("roads", "", "image/png", "EPSG:4326", "0", 0, 0,
            null, new Dictionary<string, object>());
        using var missing = await service.GetTileAsync("missing", "", "image/png", "EPSG:4326", "0", 0, 0,
            null, new Dictionary<string, object>());
        Assert.Equal("LayerNotDefined", denied.Code);
        Assert.Equal((denied.Code, denied.Message), (missing.Code, missing.Message));
        Assert.Equal(0, provider.OpenCount);
    }

    /// <summary>多目标请求中，后续目标不存在时不能先暴露前一图层的样式是否存在。</summary>
    [Fact]
    public async Task MissingLaterTargetIsRejectedBeforeEarlierStyle()
    {
        var provider = new FakeProvider();
        using var snapshots = new TestRuntimeSnapshots((_, version, _) =>
            Task.FromResult(new RuntimeSnapshotBuilder().Build(CreateModel(provider), version,
                new FakeGridSetStore())));
        await snapshots.PublishAsync([]);
        var service = new RuntimeWmtsRenderService(snapshots, new RenderService(new FakeBackend()),
            new AllowAllPermissionService());
        using var result = await service.GetTileAsync("roads,missing", "not-published;", "image/png",
            "EPSG:4326", "0", 0, 0, null, new Dictionary<string, object>());
        Assert.Equal("LayerNotDefined", result.Code);
        Assert.Equal(0, provider.OpenCount);
    }

    /// <summary>数据源不支持请求过滤时返回过滤错误，不能输出未过滤瓦片。</summary>
    [Fact]
    public async Task UnsupportedFilterDoesNotRenderOrReadCache()
    {
        var provider = new FakeProvider();
        using var snapshots = new TestRuntimeSnapshots((_, version, _) =>
            Task.FromResult(new RuntimeSnapshotBuilder().Build(CreateModel(provider), version,
                new FakeGridSetStore())));
        await snapshots.PublishAsync([]);
        var service = new RuntimeWmtsRenderService(snapshots, new RenderService(new FakeBackend()),
            new AllowAllPermissionService());
        using var result = await service.GetTileAsync("roads", "", "image/png", "EPSG:4326", "0", 0, 0,
            """{"Field":"kind","Operator":"Equal","Value":1}""", new Dictionary<string, object>());
        Assert.Equal("FilterDefinedError", result.Code);
        Assert.Equal(0, provider.OpenCount);
    }

    /// <summary>权限撤销后，相同请求不能命中已有缓存并返回成功。</summary>
    [Fact]
    public async Task CachedTileIsNotReturnedAfterPermissionRevocation()
    {
        var provider = new FakeProvider();
        using var snapshots = new TestRuntimeSnapshots((_, version, _) =>
            Task.FromResult(new RuntimeSnapshotBuilder().Build(CreateModel(provider), version,
                new FakeGridSetStore())));
        await snapshots.PublishAsync([]);
        var permission = new MutablePermission();
        using var cache = new FileTileCache();
        var service = new RuntimeWmtsRenderService(snapshots,
            new RenderService(new SkiaImageRenderBackend()), permission, tileCache: cache);
        using (var first = await service.GetTileAsync("roads", "", "image/png", "EPSG:4326", "0", 0, 0,
                   null, new Dictionary<string, object>()))
        {
            Assert.Null(first.Code);
            Assert.True(first.Stream.Length > 0);
        }
        var readsAfterFirst = provider.OpenCount;
        permission.Allowed = false;
        using var denied = await service.GetTileAsync("roads", "", "image/png", "EPSG:4326", "0", 0, 0,
            null, new Dictionary<string, object>());
        Assert.Equal("LayerNotDefined", denied.Code);
        Assert.Equal(readsAfterFirst, provider.OpenCount);
        Assert.True(permission.Calls >= 2);
    }

    /// <summary>空缓存文件不能作为成功结果，运行时会重新渲染并替换该文件。</summary>
    [Fact]
    public async Task EmptyCachedTileIsRenderedAgain()
    {
        var provider = new FakeProvider();
        using var snapshots = new TestRuntimeSnapshots((_, version, _) =>
            Task.FromResult(new RuntimeSnapshotBuilder().Build(CreateModel(provider), version,
                new FakeGridSetStore())));
        await snapshots.PublishAsync([]);
        using var cache = new FileTileCache();
        using var lease = snapshots.Acquire();
        var key = new TileCacheKey("roads", null, "image/png", "EPSG:4326", "0", 0, 0, false, "");
        var path = cache.GetPath(key, cache.GetOrCreateVersion(lease.Snapshot));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, []);
        var service = new RuntimeWmtsRenderService(snapshots,
            new RenderService(new SkiaImageRenderBackend()), new AllowAllPermissionService(), tileCache: cache);
        using var result = await service.GetTileAsync("roads", "", "image/png", "EPSG:4326", "0", 0, 0,
            null, new Dictionary<string, object>());
        Assert.Null(result.Code);
        Assert.True(result.Stream.Length > 0);
        Assert.True(provider.OpenCount > 0);
        Assert.True(new FileInfo(path).Length > 0);
    }

    /// <summary>空编码或空绘制目标转换为协议内部错误，且 WMTS 不创建瓦片缓存。</summary>
    /// <param name="protocol">验证 WMS 或 WMTS 渲染入口。</param>
    /// <param name="nullTarget">是否模拟后端未创建绘制目标。</param>
    [Theory]
    [InlineData(ServiceType.WMS, false)]
    [InlineData(ServiceType.WMS, true)]
    [InlineData(ServiceType.WMTS, false)]
    [InlineData(ServiceType.WMTS, true)]
    public async Task EmptyEncodingReturnsInternalErrorWithoutCaching(ServiceType protocol, bool nullTarget)
    {
        using var snapshots = new TestRuntimeSnapshots((_, version, _) =>
            Task.FromResult(new RuntimeSnapshotBuilder().Build(CreateModel(new FakeProvider(), protocol),
                version, new FakeGridSetStore())));
        await snapshots.PublishAsync([]);
        using var cache = new FileTileCache();
        using var lease = snapshots.Acquire();
        var render = new RenderService(new EmptyBackend(null, nullTarget));
        var permission = new AllowAllPermissionService();
        var arguments = new Dictionary<string, object>();
        using var result = protocol == ServiceType.WMS
            ? await new RuntimeWmsRenderService(snapshots, render, permission)
                .GetMapAsync("roads", "", "EPSG:4326", "0,0,1,1", 64, 64, "image/png",
                    false, null, null, null, arguments)
            : await new RuntimeWmtsRenderService(snapshots, render, permission, tileCache: cache)
                .GetTileAsync("roads", "", "image/png", "EPSG:4326", "0", 0, 0, null, arguments);
        Assert.Equal("InternalError", result.Code);
        Assert.Equal("The request could not be completed.", result.Message);
        if (protocol == ServiceType.WMTS)
        {
            var key = new TileCacheKey("roads", null, "image/png", "EPSG:4326", "0", 0, 0, false, "");
            Assert.False(File.Exists(cache.GetPath(key, cache.GetOrCreateVersion(lease.Snapshot))));
        }
        else
        {
            Assert.Null(lease.Snapshot.GetResource<TileCacheVersion>());
        }
    }

    /// <summary>渲染异常转换为兼容的协议错误，日志和响应不暴露异常中的敏感内容。</summary>
    /// <param name="protocol">验证 WMS 或 WMTS 渲染入口。</param>
    /// <param name="kind">异常种类：格式、效果或内部错误。</param>
    /// <param name="expectedCode">对应的协议错误码。</param>
    [Theory]
    [InlineData(ServiceType.WMS, 0, "InvalidFormat")]
    [InlineData(ServiceType.WMS, 1, "OperationNotSupported")]
    [InlineData(ServiceType.WMS, 2, "InternalError")]
    [InlineData(ServiceType.WMS, 3, "InternalError")]
    [InlineData(ServiceType.WMTS, 0, "InvalidFormat")]
    [InlineData(ServiceType.WMTS, 1, "OperationNotSupported")]
    [InlineData(ServiceType.WMTS, 2, "InternalError")]
    [InlineData(ServiceType.WMTS, 3, "InternalError")]
    public async Task RenderFailuresMapToSanitizedProtocolErrors(ServiceType protocol, int kind, string expectedCode)
    {
        const string secret = "password-private-value";
        Exception Failure() => kind switch
        {
            0 => new ImageFormatNotSupportedException(secret, new ImageBackendCapabilities { Id = secret }),
            1 => new UnsupportedRenderingEffectException(secret),
            3 => new NotSupportedException(secret),
            _ => new InvalidOperationException(secret)
        };
        using var snapshots = new TestRuntimeSnapshots((_, version, _) =>
            Task.FromResult(new RuntimeSnapshotBuilder().Build(CreateModel(new FakeProvider(), protocol),
                version, new FakeGridSetStore())));
        await snapshots.PublishAsync([]);
        var render = new RenderService(new EmptyBackend(Failure));
        var permission = new AllowAllPermissionService();
        var arguments = new Dictionary<string, object>();
        var messages = new List<string>();
        using var result = protocol == ServiceType.WMS
            ? await new RuntimeWmsRenderService(snapshots, render, permission,
                    new RecordingLogger<RuntimeWmsRenderService>(messages))
                .GetMapAsync("roads", "", "EPSG:4326", "0,0,1,1", 64, 64, "image/png",
                    false, null, null, null, arguments)
            : await new RuntimeWmtsRenderService(snapshots, render, permission,
                    new RecordingLogger<RuntimeWmtsRenderService>(messages))
                .GetTileAsync("roads", "", "image/png", "EPSG:4326", "0", 0, 0, null, arguments);
        Assert.Equal(expectedCode, result.Code);
        Assert.DoesNotContain(secret, result.Message, StringComparison.Ordinal);
        Assert.NotEmpty(messages);
        Assert.All(messages, message => Assert.DoesNotContain(secret, message, StringComparison.Ordinal));
    }

    /// <summary>请求令牌取消时，两个运行时协议都向调用方传播取消。</summary>
    /// <param name="protocol">验证 WMS 或 WMTS 渲染入口。</param>
    [Theory]
    [InlineData(ServiceType.WMS)]
    [InlineData(ServiceType.WMTS)]
    public async Task RenderCancellationIsNotConvertedToProtocolError(ServiceType protocol)
    {
        using var cancellation = new CancellationTokenSource();
        Exception Cancel()
        {
            cancellation.Cancel();
            return new OperationCanceledException(cancellation.Token);
        }
        using var snapshots = new TestRuntimeSnapshots((_, version, _) =>
            Task.FromResult(new RuntimeSnapshotBuilder().Build(CreateModel(new FakeProvider(), protocol),
                version, new FakeGridSetStore())));
        await snapshots.PublishAsync([]);
        var render = new RenderService(new EmptyBackend(Cancel));
        var permission = new AllowAllPermissionService();
        var arguments = new Dictionary<string, object>();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => protocol == ServiceType.WMS
            ? new RuntimeWmsRenderService(snapshots, render, permission)
                .GetMapAsync("roads", "", "EPSG:4326", "0,0,1,1", 64, 64, "image/png",
                    false, null, null, null, arguments, cancellation.Token)
            : new RuntimeWmtsRenderService(snapshots, render, permission)
                .GetTileAsync("roads", "", "image/png", "EPSG:4326", "0", 0, 0, null, arguments,
                    cancellation.Token));
    }

    /// <summary>瓦片读取中取消会释放 Reader 和绘制目标，且不写入缓存。</summary>
    [Fact]
    public async Task CancelledTileReadDisposesResourcesWithoutWritingCache()
    {
        var provider = new BlockingProvider();
        using var snapshots = new TestRuntimeSnapshots((_, version, _) =>
            Task.FromResult(new RuntimeSnapshotBuilder().Build(CreateModel(provider), version, new FakeGridSetStore())));
        await snapshots.PublishAsync([]);
        using var cache = new FileTileCache();
        using var lease = snapshots.Acquire();
        var key = new TileCacheKey("roads", null, "image/png", "EPSG:4326", "0", 0, 0, false, "");
        var backend = new EmptyBackend();
        var service = new RuntimeWmtsRenderService(snapshots, new RenderService(backend),
            new AllowAllPermissionService(), tileCache: cache);
        using var cancellation = new CancellationTokenSource();
        var pending = service.GetTileAsync("roads", "", "image/png", "EPSG:4326", "0", 0, 0,
            null, new Dictionary<string, object>(), cancellation.Token);
        await provider.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.True(provider.ReaderDisposed);
        Assert.Equal(1, backend.TargetsDisposed);
        Assert.False(File.Exists(cache.GetPath(key, cache.GetOrCreateVersion(lease.Snapshot))));
    }

    /// <summary>限定名称和包含下划线的图层名称必须拥有独立的 WMTS 缓存条目。</summary>
    [Fact]
    public async Task QualifiedAndUnderscoreNamesUseDistinctTileCaches()
    {
        var provider = new FakeProvider();
        using var snapshots = new TestRuntimeSnapshots((_, version, _) =>
        {
            var original = CreateModel(provider);
            var layer = original.Layers["roads"];
            var model = new ConfigurationModel(
                original.ResourceGroups.Add("a", new ResourceGroupDefinition { Id = "a", Name = "a" }),
                original.Sources, original.StyleSheets,
                original.Layers.SetItem("roads", layer with { ResourceGroupId = "a" })
                    .Add("a_roads", layer with { Id = "a_roads", Name = "a_roads", UsesSyntheticResourceGroup = true }),
                original.Groups);
            return Task.FromResult(new RuntimeSnapshotBuilder().Build(model, version, new FakeGridSetStore()));
        });
        await snapshots.PublishAsync([]);
        using var cache = new FileTileCache();
        var service = new RuntimeWmtsRenderService(snapshots,
            new RenderService(new SkiaImageRenderBackend()), new AllowAllPermissionService(), tileCache: cache);
        using (var qualified = await service.GetTileAsync("a:roads", "", "image/png", "EPSG:4326",
                   "0", 0, 0, null, new Dictionary<string, object>()))
            Assert.Null(qualified.Code);
        using (var underscore = await service.GetTileAsync("a_roads", "", "image/png", "EPSG:4326",
                   "0", 0, 0, null, new Dictionary<string, object>()))
            Assert.Null(underscore.Code);
        Assert.Equal(2, provider.OpenCount);
        using (var cached = await service.GetTileAsync("a:roads", "", "image/png", "EPSG:4326",
                   "0", 0, 0, null, new Dictionary<string, object>()))
            Assert.Null(cached.Code);
        Assert.Equal(2, provider.OpenCount);
    }

    /// <summary>WMTS 的空样式和过滤项保留目标下标，后续项不会错配到首个图层。</summary>
    [Fact]
    public async Task EmptyStyleAndFilterItemsStayAlignedWithRuntimeTargets()
    {
        const string filter = """{"field":"height","operator":"GreaterThan","value":10}""";
        var provider = new FakeProvider { SupportsRequestFilter = true };
        using var snapshots = new TestRuntimeSnapshots((_, version, _) =>
        {
            var original = CreateModel(provider);
            var second = original.Layers["roads"] with
            {
                Id = "buildings", Name = "buildings",
                AvailableStyles = ["night"], DefaultStyleSheetId = "night"
            };
            var model = new ConfigurationModel(original.ResourceGroups, original.Sources,
                original.StyleSheets.Add("night", new StyleSheet([], "night")),
                original.Layers.Add("buildings", second), original.Groups);
            return Task.FromResult(new RuntimeSnapshotBuilder().Build(model, version, new FakeGridSetStore()));
        });
        await snapshots.PublishAsync([]);
        var service = new RuntimeWmtsRenderService(snapshots,
            new RenderService(new SkiaImageRenderBackend()), new AllowAllPermissionService());
        using var result = await service.GetTileAsync("roads,buildings", ";night", "image/png",
            "EPSG:4326", "0", 0, 0, ";" + filter, new Dictionary<string, object>());
        Assert.Null(result.Code);
        Assert.Equal(2, provider.Requests.Count);
        Assert.Equal(filter, provider.Requests[0].Filter);
        Assert.True(string.IsNullOrEmpty(provider.Requests[1].Filter));
    }

    /// <summary>已取消的请求不能通过缓存命中绕过取消处理。</summary>
    [Fact]
    public async Task CancelledRequestCannotReturnCachedTile()
    {
        var provider = new FakeProvider();
        using var snapshots = new TestRuntimeSnapshots((_, version, _) =>
            Task.FromResult(new RuntimeSnapshotBuilder().Build(CreateModel(provider), version,
                new FakeGridSetStore())));
        await snapshots.PublishAsync([]);
        using var cache = new FileTileCache();
        var service = new RuntimeWmtsRenderService(snapshots,
            new RenderService(new SkiaImageRenderBackend()), new AllowAllPermissionService(), tileCache: cache);
        using (var initial = await service.GetTileAsync("roads", "", "image/png", "EPSG:4326", "0", 0, 0,
                   null, new Dictionary<string, object>()))
            Assert.Null(initial.Code);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.GetTileAsync("roads", "", "image/png", "EPSG:4326", "0", 0, 0, null,
                new Dictionary<string, object>(), cancellation.Token));
    }

    /// <summary>API 本地缓存查找未命中不渲染，命中前执行快照/格式/授权检查且不访问数据源。</summary>
    [Fact]
    public async Task LocalCacheLookupRequiresAuthorizationAndReturnsCachedTile()
    {
        var provider = new FakeProvider();
        using var snapshots = new TestRuntimeSnapshots((_, version, _) =>
            Task.FromResult(new RuntimeSnapshotBuilder().Build(CreateModel(provider), version,
                new FakeGridSetStore())));
        await snapshots.PublishAsync([]);
        var permission = new MutablePermission();
        using var cache = new FileTileCache();
        var service = new RuntimeWmtsRenderService(snapshots,
            new RenderService(new SkiaImageRenderBackend()), permission, tileCache: cache);
        var request = new WmtsGetTileRequest
        {
            Layers = "roads",
            Styles = "",
            Format = "image/png",
            TileMatrixSet = "EPSG:4326",
            TileMatrix = "0",
            TileRow = 0,
            TileCol = 0
        };

        using var miss = await service.TryGetCachedTileAsync(request);
        Assert.Null(miss);
        Assert.Equal(0, provider.OpenCount);

        using (var rendered = await service.GetTileAsync("roads", "", "image/png", "EPSG:4326", "0", 0, 0,
                   null, new Dictionary<string, object>()))
        {
            Assert.Null(rendered.Code);
            Assert.True(rendered.Stream.Length > 0);
        }

        var openCount = provider.OpenCount;
        var permissionCalls = permission.Calls;
        using var hit = await service.TryGetCachedTileAsync(request);
        Assert.NotNull(hit);
        Assert.Null(hit.Code);
        Assert.Equal("image/png", hit.ContentType);
        Assert.True(hit.Stream.Length > 0);
        Assert.Equal(openCount, provider.OpenCount);
        Assert.True(permission.Calls > permissionCalls);

        permission.Allowed = false;
        var callsBeforeDenied = permission.Calls;
        var denied = await service.TryGetCachedTileAsync(request);
        Assert.Null(denied);
        Assert.Equal(provider.OpenCount, openCount);
        Assert.True(permission.Calls > callsBeforeDenied);
    }

    /// <summary>快照未就绪或请求参数无效时本地缓存快捷路径返回未命中，不读取或写入缓存。</summary>
    [Fact]
    public async Task LocalCacheLookupSkipsUnreadyOrInvalidRequests()
    {
        using var emptySnapshots = new TestRuntimeSnapshots((_, _, _) => throw new InvalidOperationException());
        using var cache = new FileTileCache();
        var service = new RuntimeWmtsRenderService(emptySnapshots,
            new RenderService(new SkiaImageRenderBackend()), new AllowAllPermissionService(), tileCache: cache);
        var request = new WmtsGetTileRequest
        {
            Layers = "roads", Format = "image/png", TileMatrixSet = "EPSG:4326", TileMatrix = "0"
        };
        Assert.Null(await service.TryGetCachedTileAsync(request));

        using var snapshots = new TestRuntimeSnapshots((_, version, _) =>
            Task.FromResult(new RuntimeSnapshotBuilder().Build(CreateModel(new FakeProvider()), version,
                new FakeGridSetStore())));
        await snapshots.PublishAsync([]);
        var ready = new RuntimeWmtsRenderService(snapshots,
            new RenderService(new SkiaImageRenderBackend()), new AllowAllPermissionService(), tileCache: cache);
        Assert.Null(await ready.TryGetCachedTileAsync(request with { TileMatrix = "missing" }));
        Assert.Null(await ready.TryGetCachedTileAsync(request with { TileRow = 1 }));
        Assert.Null(await ready.TryGetCachedTileAsync(request with { Format = "image/svg+xml" }));
    }

    private sealed class BatchRecordingPermission : IPermissionService
    {
        public int BatchCalls { get; private set; }
        public int SingleCalls { get; private set; }
        public List<string> Resources { get; } = [];

        public ValueTask<bool> EnforceAsync(string resource)
        {
            SingleCalls++;
            return ValueTask.FromResult(false);
        }

        public Task<IReadOnlyDictionary<string, bool>> EnforceBatchAsync(
            IReadOnlyCollection<string> resources, CancellationToken cancellationToken = default)
        {
            BatchCalls++;
            Resources.AddRange(resources);
            return Task.FromResult<IReadOnlyDictionary<string, bool>>(
                resources.ToDictionary(resource => resource, _ => true));
        }
    }

    private sealed class DenyPermission : IPermissionService
    {
        public ValueTask<bool> EnforceAsync(string resource) =>
            ValueTask.FromResult(false);
    }

    private sealed class MutablePermission : IPermissionService
    {
        public bool Allowed { get; set; } = true;
        public int Calls { get; private set; }
        public ValueTask<bool> EnforceAsync(string resource)
        {
            Calls++;
            return ValueTask.FromResult(Allowed);
        }
    }

    private static ConfigurationModel CreateModel(ISourceProvider provider, ServiceType service = ServiceType.WMTS,
        bool withGroup = false, bool incompatibleStyle = false, ModelExtent? extent = null)
    {
        var source = new DatabaseSourceDefinition
        {
            Id = "roads",
            Name = "roads",
            ConnectionProfileId = "legacy",
            TableOrView = "roads"
        };
        var catalog = new SourceCatalog(
            ImmutableDictionary<string, ConnectionProfileDefinition>.Empty,
            ImmutableDictionary<string, SourceDefinition>.Empty.Add("roads", source),
            ImmutableDictionary<string, SourceInfo>.Empty.Add("roads", new SourceInfo
            {
                Srid = 4326,
                Format = "postgis",
                Extent = extent ?? new ModelExtent(0, 0, 1, 1)
            }),
            ImmutableDictionary<string, ResolvedConnectionProfile>.Empty,
            ImmutableDictionary<string, RemoteEndpointProfileDefinition>.Empty,
            ImmutableDictionary<string, ISourceProvider>.Empty.Add("roads", provider),
            [provider], null, [], null);
        return new ConfigurationModel(
            ImmutableDictionary<string, ResourceGroupDefinition>.Empty.Add("default",
                new ResourceGroupDefinition { Id = "default", Name = "default" }),
            catalog,
            ImmutableDictionary<string, StyleSheet>.Empty.Add("roads-style",
                new StyleSheet([new StyleRule { Id = "rule", Name = "rule",
                    Symbolizers = incompatibleStyle ? [new RasterSymbolizer()] : [] }], "roads-style")),
            ImmutableDictionary<string, LayerDefinition>.Empty.Add("roads", new LayerDefinition
            {
                Id = "roads",
                Name = "roads",
                ResourceGroupId = "default",
                DataBinding = new LayerDataBinding { SourceId = "roads" },
                AvailableStyles = ["roads-style"],
                DefaultStyleSheetId = "roads-style",
                Services = ImmutableHashSet<ServiceType>.Empty.Add(service),
                Enabled = true
            }),
            withGroup
                ? ImmutableDictionary<string, LayerGroupDefinition>.Empty.Add("transport", new LayerGroupDefinition
                {
                    Id = "transport", Name = "transport", ResourceGroupId = "default", LayerIds = ["roads"],
                    Services = ImmutableHashSet<ServiceType>.Empty.Add(service), Enabled = true
                })
                : ImmutableDictionary<string, LayerGroupDefinition>.Empty);
    }

    private sealed class GroupPermission(bool allowGroup) : IPermissionService
    {
        public ValueTask<bool> EnforceAsync(string resource) =>
            ValueTask.FromResult(resource != "default:transport" || allowGroup);
    }

    private sealed class MemberDenyPermission : IPermissionService
    {
        public ValueTask<bool> EnforceAsync(string resource) =>
            ValueTask.FromResult(resource != "default");
    }

    private sealed class FakeProvider : ISourceProvider
    {
        public int OpenCount { get; private set; }
        public VectorReadRequest LastRequest { get; private set; }
        public List<VectorReadRequest> Requests { get; } = [];
        public bool SupportsRequestFilter { get; init; }
        public string ProviderId => "postgis";
        public SourceDataKind DataKind => SourceDataKind.Vector;
        public void ValidateRequestFilter(string filter)
        {
            try { JObject.Parse(filter); }
            catch (Newtonsoft.Json.JsonException exception)
            {
                throw new ArgumentException("Invalid filter.", exception);
            }
        }
        public Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
            CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ISourceReader> OpenAsync(SourceDefinition definition, SourceInfo info,
            SourceOpenContext context, CancellationToken cancellationToken)
        {
            OpenCount++;
            return Task.FromResult<ISourceReader>(new EmptyReader(this, info));
        }

        private sealed class EmptyReader(FakeProvider owner, SourceInfo info) : IVectorReader
        {
            public SourceInfo Info => info;
            public async IAsyncEnumerable<Feature> QueryAsync(VectorReadRequest request,
                [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                owner.LastRequest = request;
                owner.Requests.Add(request);
                await Task.CompletedTask;
                yield break;
            }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class BlockingProvider : ISourceProvider
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool ReaderDisposed { get; private set; }
        public string ProviderId => "postgis";
        public SourceDataKind DataKind => SourceDataKind.Vector;
        public Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
            CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ISourceReader> OpenAsync(SourceDefinition definition, SourceInfo info,
            SourceOpenContext context, CancellationToken cancellationToken) =>
            Task.FromResult<ISourceReader>(new Reader(this, info));

        private sealed class Reader(BlockingProvider owner, SourceInfo info) : IVectorReader
        {
            public SourceInfo Info => info;
            public async IAsyncEnumerable<Feature> QueryAsync(VectorReadRequest request,
                [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
            {
                owner.Started.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                yield break;
            }
            public ValueTask DisposeAsync()
            {
                owner.ReaderDisposed = true;
                return ValueTask.CompletedTask;
            }
        }
    }

    private sealed class FakeGridSetStore : IReadOnlyList<GridSet>
    {
        private readonly GridSet[] _gridSets;

        public FakeGridSetStore(string name = "EPSG:4326", bool bottomOrigin = false, bool withWebMercator = false)
        {
            var first = CreateGridSet(name, bottomOrigin, 4326);
            _gridSets = withWebMercator ? [first, CreateGridSet("EPSG:3857", false, 3857)] : [first];
        }

        public int Count => _gridSets.Length;
        public GridSet this[int index] => _gridSets[index];
        public IEnumerator<GridSet> GetEnumerator() => ((IEnumerable<GridSet>)_gridSets).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => _gridSets.GetEnumerator();

        private static GridSet CreateGridSet(string name, bool bottomOrigin, int srid)
        {
            var gridSet = new GridSet
            {
                Name = name,
                SRID = srid,
                TileWidth = bottomOrigin ? 1 : 256,
                TileHeight = bottomOrigin ? 1 : 256,
                YBaseToggle = bottomOrigin,
                Extent = bottomOrigin
                    ? new NetTopologySuite.Geometries.Envelope(0, 2, 0, 2)
                    : new NetTopologySuite.Geometries.Envelope(-180, 180, -90, 90)
            };
            gridSet.AppendGrid(new Grid(0)
            {
                Name = "0",
                NumTilesWidth = bottomOrigin ? 2 : 1,
                NumTilesHeight = bottomOrigin ? 2 : 1,
                ScaleDenominator = 1000,
                Resolution = 1
            });
            return gridSet;
        }
    }

    private sealed class FakeBackend : IImageRenderBackend
    {
        public string Id => "fake";
        public ImageBackendCapabilities Capabilities => new()
        {
            Id = "fake",
            Formats = [ImageFormats.Png],
            TransparentFormats = [ImageFormats.Png]
        };
        public bool CanEncode(string format, bool transparent) => true;
        public IRenderTarget CreateTarget(RenderTargetDescriptor descriptor) => throw new NotSupportedException();
    }

    private sealed class EmptyBackend(Func<Exception> failure = null, bool nullTarget = false) : IImageRenderBackend
    {
        public int TargetsDisposed { get; private set; }
        public string Id => "empty";
        public ImageBackendCapabilities Capabilities => new()
        {
            Id = "empty", Formats = [ImageFormats.Png], TransparentFormats = [ImageFormats.Png]
        };
        public bool CanEncode(string format, bool transparent) => true;
        public IRenderTarget CreateTarget(RenderTargetDescriptor descriptor) => nullTarget ? null : new EmptyTarget(this, failure);

        private sealed class EmptyTarget(EmptyBackend owner, Func<Exception> failure) : IRenderTarget
        {
            public void Draw(NetTopologySuite.Geometries.Geometry geometry, EvaluatedSymbolizer symbolizer,
                CancellationToken cancellationToken) { }
            public void DrawRaster(NetTopologySuite.Geometries.Envelope extent, NetTopologySuite.Geometries.Envelope geometry,
                ImageData image, EvaluatedRasterSymbolizer symbolizer, CancellationToken cancellationToken) { }
            public void DrawProjectedRaster(NetTopologySuite.Geometries.Envelope sourceExtent,
                ProjNet.CoordinateSystems.CoordinateSystem sourceCrs,
                ProjNet.CoordinateSystems.CoordinateSystem targetCrs, ImageData image,
                EvaluatedRasterSymbolizer symbolizer, CancellationToken cancellationToken) { }
            public Stream Encode(string format, bool bordered, CancellationToken cancellationToken) =>
                failure == null ? new MemoryStream() : throw failure();
            public void Dispose() => owner.TargetsDisposed++;
        }
    }

    private sealed class RecordingLogger<T>(List<string> messages) : ILogger<T>
    {
        public IDisposable BeginScope<TState>(TState state) => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception,
            Func<TState, Exception, string> formatter) => messages.Add(formatter(state, exception));
    }
}
