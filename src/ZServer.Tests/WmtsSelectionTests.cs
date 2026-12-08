using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using NetTopologySuite.Geometries;
using Newtonsoft.Json.Linq;
using Xunit;
using ZMap;
using ZMap.Infrastructure;
using ZMap.Ogc;
using ZMap.Ogc.Wmts;
using ZMap.Permission;
using ZMap.Source;
using ZMap.Style;
using ZServer.Store;

namespace ZServer.Tests;

/// <summary>验证 WMTS 样式/过滤空项与目标下标对齐，不因移除空项导致错位。</summary>
public class WmtsSelectionTests
{
    private const string ValidFilter = """{"field":"height","operator":"GreaterThan","value":10}""";

    /// <summary>layer=a,b&amp;style=;night 与 Z_FILTER=;... 时，首项必须保持空值并回退默认样式。</summary>
    [Fact]
    public async Task EmptyStyleAndFilterItemsStayAlignedWithTargets()
    {
        var first = CreateLayer("a", ["a-default", "night"]);
        var second = CreateLayer("b", ["b-default", "night"]);
        var inner = CreateService(("a", first), ("b", second));
        var recording = new RecordingQuery(inner);
        var gridSets = new GridSetStore();
        await gridSets.RefreshAsync([]);
        var version = Guid.NewGuid().ToString("N");
        var path = Utility.GetWmtsPath("a,b", ";" + ValidFilter, "image/png", "EPSG:4326", "0", 0, 0,
            false, ";night", version);
        try
        {
            var wmts = new WmtsService(new StubGraphicsProvider(), recording, new AllowPermission(),
                new StubHttpClientFactory(), gridSets);
            using var result = await wmts.GetTileAsync("a,b", ";night", "image/png", "EPSG:4326", "0", 0, 0,
                ";" + ValidFilter, new Dictionary<string, object>
                {
                    ["ConfigurationVersion"] = version
                });

            Assert.Null(result.Code);
            Assert.Equal(2, recording.Queries.Count);
            Assert.Equal("", recording.Queries[0].Style);
            Assert.Equal("night", recording.Queries[1].Style);
            Assert.Equal("", recording.Queries[0].Filter);
            Assert.Equal(ValidFilter, recording.Queries[1].Filter);
        }
        finally
        {
            if (File.Exists(path.FullPath)) File.Delete(path.FullPath);
        }
    }

    private static LayerQueryService CreateService(params (string Name, Layer Layer)[] layers)
        => new(new EmptyGroupStore(),
            new LayerStore(layers.ToDictionary(x => x.Name, x => x.Layer, StringComparer.Ordinal)));

    private static Layer CreateLayer(string name, string[] styles)
    {
        var source = new FilterAwareVectorSource(name) { Srid = 4326 };
        var layer = new Layer(null, new HashSet<ServiceType> { ServiceType.WMTS }, name, source, [],
            new Envelope(-180, 180, -90, 90))
        {
            Buffers = []
        };
        layer.ConfigureStyles(styles.Select(id => new StyleSheet([], id)), styles[0]);
        return layer;
    }

    private sealed class RecordingQuery(LayerQueryService inner) : ILayerQueryService
    {
        public List<LayerQuery> Queries { get; } = [];

        public Task<LayerQueryResult> GetLayersAsync(List<LayerQuery> queryList, IPermissionService permissionService,
            string traceIdentifier)
            => inner.GetLayersAsync(queryList, permissionService, traceIdentifier);

        public Task<IReadOnlyList<LayerCapability>> GetPublishedTargetsAsync(ServiceType service,
            string traceIdentifier)
            => inner.GetPublishedTargetsAsync(service, traceIdentifier);

        public Task<LayerSelectionResult> SelectAsync(IReadOnlyList<LayerQuery> queryList, ServiceType service,
            IPermissionService permissionService, string traceIdentifier)
        {
            Queries.AddRange(queryList);
            return inner.SelectAsync(queryList, service, permissionService, traceIdentifier);
        }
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

    private sealed class EmptyGroupStore : ILayerGroupStore
    {
        public Task RefreshAsync(List<JObject> configurations) => Task.CompletedTask;

        public ValueTask<LayerGroup> FindAsync(string resourceGroup, string layerGroupName)
            => ValueTask.FromResult<LayerGroup>(null);

        public ValueTask<LayerGroup> FindAsync(string layerGroupName)
            => ValueTask.FromResult<LayerGroup>(null);

        public ValueTask<List<LayerGroup>> GetAllAsync()
            => ValueTask.FromResult(new List<LayerGroup>());

        public ValueTask<List<LayerGroup>> GetListAsync(string resourceGroup)
            => ValueTask.FromResult(new List<LayerGroup>());
    }

    private sealed class FilterAwareVectorSource(string name) : VectorSourceBase, IRequestFilterValidator
    {
        public override Envelope Envelope => new(-180, 180, -90, 90);

        public void ValidateRequestFilter(string filter)
        {
            JObject.Parse(filter);
        }

        public override async IAsyncEnumerable<Feature> GetFeaturesAsync(Envelope extent, string filter,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            yield break;
        }

        public override ISource Clone() => new FilterAwareVectorSource(name)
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
