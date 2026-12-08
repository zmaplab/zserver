using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using NetTopologySuite.Geometries;
using Xunit;
using ZMap;
using ZMap.Infrastructure;
using ZMap.Ogc;
using ZMap.Ogc.Wms;
using ZMap.Ogc.Wmts;
using ZMap.Permission;
using ZMap.Source;
using ZMap.Style;
using ZServer.Store;

namespace ZServer.Tests;

/// <summary>验证空图、无效范围和图形服务失败不会被伪装成成功响应或写入缓存。</summary>
public class RenderingFailureTests
{
    /// <summary>无效范围与缺失图形服务必须抛出明确异常，而不是返回 Stream.Null。</summary>
    [Fact]
    public async Task MapRejectsInvalidExtentAndMissingGraphicsService()
    {
        var map = new Map().SetId("trace").SetSrid(4326).SetZoom(new Zoom(1, ZoomUnits.Matrix));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            map.GetImageAsync(new Viewport { Extent = null, Width = 16, Height = 16 }, "image/png"));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            map.GetImageAsync(new Viewport { Extent = new Envelope(0, 1, 0, 1), Width = 16, Height = 16 },
                "image/png"));
    }

    /// <summary>图形服务创建失败或返回零字节时，Map 不得返回 Stream.Null。</summary>
    [Fact]
    public async Task MapRejectsFailedOrEmptyGraphicsService()
    {
        var nullProvider = new Map().SetId("trace").SetSrid(4326).SetZoom(new Zoom(1, ZoomUnits.Matrix))
            .SetGraphicsContextFactory(new NullGraphicsProvider());
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            nullProvider.GetImageAsync(new Viewport { Extent = new Envelope(0, 1, 0, 1), Width = 16, Height = 16 },
                "image/png"));

        var emptyProvider = new Map().SetId("trace").SetSrid(4326).SetZoom(new Zoom(1, ZoomUnits.Matrix))
            .SetGraphicsContextFactory(new EmptyGraphicsProvider());
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            emptyProvider.GetImageAsync(new Viewport { Extent = new Envelope(0, 1, 0, 1), Width = 16, Height = 16 },
                "image/png"));
    }

    /// <summary>WMS 收到 0 字节渲染结果时返回明确的 InternalError，而不是成功的空响应。</summary>
    [Fact]
    public async Task WmsDoesNotReturnEmptyImageAsSuccess()
    {
        var query = new StubQuery();
        var wms = new WmsService(new AllowPermission(), new EmptyGraphicsProvider(), new StubHttpClientFactory(),
            query);
        using var result = await wms.GetMapAsync("roads", "", "EPSG:4326", "-10,-10,10,10", 64, 64,
            "image/png", false, null, 0, null, null, new Dictionary<string, object>());

        Assert.Equal("InternalError", result.Code);
        Assert.Equal("The request could not be completed.", result.Message);
    }

    /// <summary>WMTS 收到 0 字节渲染结果时返回错误且不得创建 0 字节缓存文件。</summary>
    [Fact]
    public async Task WmtsDoesNotCacheOrReturnEmptyTileAsSuccess()
    {
        var gridSets = new GridSetStore();
        await gridSets.RefreshAsync([]);
        var version = Guid.NewGuid().ToString("N");
        var path = Utility.GetWmtsPath("roads", null, "image/png", "EPSG:4326", "0", 0, 0, false, "", version);
        try
        {
            var wmts = new WmtsService(new EmptyGraphicsProvider(), new StubQuery(), new AllowPermission(),
                new StubHttpClientFactory(), gridSets);
            using var result = await wmts.GetTileAsync("roads", "", "image/png", "EPSG:4326", "0", 0, 0, null,
                new Dictionary<string, object> { ["ConfigurationVersion"] = version });

            Assert.Equal("InternalError", result.Code);
            Assert.Equal("The request could not be completed.", result.Message);
            Assert.False(File.Exists(path.FullPath));
        }
        finally
        {
            if (File.Exists(path.FullPath)) File.Delete(path.FullPath);
        }
    }

    /// <summary>写缓存前必须拒绝空流，且不留下最终文件或临时文件。</summary>
    [Fact]
    public async Task WriteCacheRejectsEmptyImage()
    {
        var directory = Path.Combine(Path.GetTempPath(), "zserver-cache-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "tile.png");
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                WmtsService.WriteCacheAsync(path, new MemoryStream()));
            Assert.False(File.Exists(path));

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                WmtsService.WriteCacheAsync(path, Stream.Null));
            Assert.False(File.Exists(path));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    private sealed class StubQuery : ILayerQueryService
    {
        public Task<LayerQueryResult> GetLayersAsync(List<LayerQuery> queryList, IPermissionService permissionService,
            string traceIdentifier)
            => Task.FromResult(new LayerQueryResult([], 0, []));

        public Task<IReadOnlyList<LayerCapability>> GetPublishedTargetsAsync(ServiceType service,
            string traceIdentifier)
            => Task.FromResult<IReadOnlyList<LayerCapability>>([]);

        public Task<LayerSelectionResult> SelectAsync(IReadOnlyList<LayerQuery> queryList, ServiceType service,
            IPermissionService permissionService, string traceIdentifier)
        {
            var layer = new Layer(null, new HashSet<ServiceType> { ServiceType.WMS, ServiceType.WMTS }, "roads",
                new StubVectorSource { Name = "roads", Srid = 4326 }, [], new Envelope(-180, 180, -90, 90))
            {
                Buffers = []
            };
            layer.ConfigureStyles([new StyleSheet([], "roads-default")], "roads-default");
            return Task.FromResult(LayerSelectionResult.Success(
                [new LayerSelection(layer, 0, queryList[0].Layer, "roads-default", null, false, false)]));
        }
    }

    private sealed class StubVectorSource : VectorSourceBase
    {
        public override Envelope Envelope => new(-180, 180, -90, 90);

        public override async IAsyncEnumerable<Feature> GetFeaturesAsync(Envelope extent, string filter,
            [System.Runtime.CompilerServices.EnumeratorCancellation]
            System.Threading.CancellationToken cancellationToken = default)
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

    private sealed class EmptyGraphicsProvider : IGraphicsServiceProvider
    {
        public IGraphicsService Create(int width, int height) => new EmptyGraphics();
    }

    private sealed class NullGraphicsProvider : IGraphicsServiceProvider
    {
        public IGraphicsService Create(int width, int height) => null;
    }

    private sealed class EmptyGraphics : IGraphicsService
    {
        public string TraceIdentifier { get; set; }
        public int Width => 64;
        public int Height => 64;

        public Stream GetImage(string format, bool bordered = false) => new MemoryStream();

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

    private sealed class AllowPermission : IPermissionService
    {
        public ValueTask<bool> EnforceAsync(string action, string resource, PolicyEffect policyEffect)
            => ValueTask.FromResult(true);
    }

    private sealed class StubHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }
}
