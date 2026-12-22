using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NetTopologySuite.Geometries;
using Newtonsoft.Json.Linq;
using Xunit;
using ZMap;
using ZMap.Model;
using ZMap.Infrastructure;
using ZMap.Rendering;
using ZMap.Renderer.SkiaSharp;
using ZMap.Runtime;
using ZMap.Source;
using ZMap.Source.Postgre;
using ZMap.Style;
using ZServer.Model;
using ZServer.Rendering;
using ZServer.Runtime;

namespace ZServer.Tests;

/// <summary>验证 Runtime GetFeatureInfo 的 VectorReader 查询和 Fields 裁剪。</summary>
public class RuntimeFeatureInfoTests
{
    /// <summary>Runtime 查询返回命中要素并移除未请求字段。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task QueriesRuntimeVectorAndProjectsFields(bool nullAttributes, bool throwOnDispose)
    {
        var provider = new FeatureProvider { NullAttributes = nullAttributes, ThrowOnDispose = throwOnDispose };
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
                Extent = new ModelExtent(0, 0, 10, 10),
                Fields = [new SourceField { Name = "name", Type = "text" }]
            }),
            ImmutableDictionary<string, ResolvedConnectionProfile>.Empty,
            ImmutableDictionary<string, RemoteEndpointProfileDefinition>.Empty,
            ImmutableDictionary<string, ISourceProvider>.Empty.Add("roads", provider),
            [provider], null, [], null);
        var model = new ConfigurationModel(
            ImmutableDictionary<string, ResourceGroupDefinition>.Empty.Add("default",
                new ResourceGroupDefinition { Id = "default", Name = "default" }),
            catalog,
            ImmutableDictionary<string, StyleSheet>.Empty.Add("roads-style",
                new StyleSheet([new StyleRule { Id = "rule", Name = "rule" }], "roads-style")),
            ImmutableDictionary<string, LayerDefinition>.Empty.Add("roads", new LayerDefinition
            {
                Id = "roads",
                Name = "roads",
                ResourceGroupId = "default",
                DataBinding = new LayerDataBinding
                {
                    SourceId = "roads",
                    DefinitionFilter = """{"Field":"kind","Operator":"Equal","Value":1}""",
                    LegacyFixedFilter = "status = 7",
                    Fields = ["name"]
                },
                AvailableStyles = ["roads-style"],
                DefaultStyleSheetId = "roads-style",
                Enabled = true
            }),
            ImmutableDictionary<string, LayerGroupDefinition>.Empty);
        using var snapshots = new RuntimeSnapshots((_, version, _) =>
            Task.FromResult(new RuntimeSnapshotBuilder().Build(model, version)));
        await snapshots.PublishAsync([]);
        var service = new RuntimeWmsFeatureInfoService(snapshots, new AllowAllPermissionService());

        var result = await service.GetFeatureInfoAsync(
            "roads",
            "EPSG:4326",
            "0,0,10,10",
            100,
            100,
            "application/json",
            1,
            50,
            50,
            null,
            """{"Field":"kind","Operator":"Equal","Value":2}""",
            CancellationToken.None);

        Assert.Null(result.Code);
        var feature = Assert.Single(result.Features);
        if (nullAttributes) Assert.False(feature.Attributes.Exists("name"));
        else Assert.Equal("Main road", feature.Attributes["name"]);
        Assert.False(feature.Attributes.Exists("secret"));
        var filter = JObject.Parse(provider.LastRequest.Filter);
        Assert.Equal("And", filter.Value<string>("Logic"));
        Assert.Equal(1, filter["Filters"][0]["Value"].Value<int>());
        Assert.Equal(2, filter["Filters"][1]["Value"].Value<int>());
        Assert.Equal(1, provider.LastRequest.MaxFeatures);
        Assert.Equal("status = 7", provider.LastRequest.LegacyFixedFilter);
        var featureFilter = provider.LastRequest.Filter;

        var mapService = new RuntimeWmsRenderService(snapshots,
            new RenderService(new SkiaImageRenderBackend()), new AllowAllPermissionService());
        using var map = await mapService.GetMapAsync("roads", "", "EPSG:4326", "0,0,10,10", 100, 100,
            "image/png", true, null, null, """{"Field":"kind","Operator":"Equal","Value":2}""",
            new Dictionary<string, object>());
        Assert.Null(map.Code);
        Assert.True(JToken.DeepEquals(JToken.Parse(featureFilter), JToken.Parse(provider.LastRequest.Filter)));
        Assert.Equal("status = 7", provider.LastRequest.LegacyFixedFilter);
    }

    /// <summary>PostGIS 将固定和请求过滤作为两个参数化条件处理。</summary>
    [Fact]
    public void CombinedFiltersCompileWithSeparateParameters()
    {
        const string fixedFilter = """{"Field":"kind","Operator":"Equal","Value":41}""";
        const string requestFilter = """{"Field":"kind","Operator":"Equal","Value":42}""";
        var combined = RuntimeFilters.Merge(fixedFilter, requestFilter);
        using var provider = new PostgreSourceProvider();
        provider.ValidateRequestFilter(combined);
        provider.ValidateLegacyFixedFilter("status = 7", new SourceInfo
        {
            Fields = [new SourceField { Name = "status", Type = "integer", Readable = true }]
        });
        using var source = new PostgreSource("Host=localhost;Database=fixture")
        {
            Table = "roads", Geometry = "geom", Where = "status = 7"
        };
        var parameters = new Dictionary<string, object>();
        var query = source.GetRequestSql(combined, parameters);
        Assert.Equal(3, parameters.Count);
        Assert.DoesNotContain("41", query, StringComparison.Ordinal);
        Assert.DoesNotContain("42", query, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => provider.ValidateRequestFilter("{}"));
        Assert.Throws<DatasetValidationException>(() => provider.ValidateLegacyFixedFilter("status = 7",
            new SourceInfo { Fields = [new SourceField { Name = "status", Type = "integer", Readable = false }] }));
    }

    /// <summary>运行时 GetMap 将客户端比例尺或 DPI 回退计算结果传递给符号表达式。</summary>
    [Theory]
    [InlineData("12345", "dpi:120", "EPSG:4326", false)]
    [InlineData("invalid", "dpi:120", "EPSG:4326", false)]
    [InlineData(null, null, "EPSG:4326", false)]
    [InlineData(null, null, "EPSG:999999", true)]
    public async Task GetMapUsesRequestedOrCalculatedScale(string requestedScale, string formatOptions,
        string srs, bool invalidSrs)
    {
        var provider = new FeatureProvider();
        var source = new DatabaseSourceDefinition
        {
            Id = "roads", Name = "roads", ConnectionProfileId = "legacy", TableOrView = "roads"
        };
        var info = new SourceInfo { Srid = 4326, Format = "postgis", Extent = new ModelExtent(0, 0, 10, 10) };
        var catalog = new SourceCatalog(
            ImmutableDictionary<string, ConnectionProfileDefinition>.Empty,
            ImmutableDictionary<string, SourceDefinition>.Empty.Add("roads", source),
            ImmutableDictionary<string, SourceInfo>.Empty.Add("roads", info),
            ImmutableDictionary<string, ResolvedConnectionProfile>.Empty,
            ImmutableDictionary<string, RemoteEndpointProfileDefinition>.Empty,
            ImmutableDictionary<string, ISourceProvider>.Empty.Add("roads", provider),
            [provider], null, [], null);
        var sheet = new StyleSheet([new StyleRule
        {
            Id = "rule", Name = "rule", Symbolizers = [new MarkerSymbolizer()]
        }], "roads-style");
        var model = new ConfigurationModel(
            ImmutableDictionary<string, ResourceGroupDefinition>.Empty.Add("default",
                new ResourceGroupDefinition { Id = "default", Name = "default" }),
            catalog,
            ImmutableDictionary<string, StyleSheet>.Empty.Add("roads-style", sheet),
            ImmutableDictionary<string, LayerDefinition>.Empty.Add("roads", new LayerDefinition
            {
                Id = "roads", Name = "roads", ResourceGroupId = "default",
                DataBinding = new LayerDataBinding { SourceId = "roads" },
                AvailableStyles = ["roads-style"], DefaultStyleSheetId = "roads-style", Enabled = true
            }),
            ImmutableDictionary<string, LayerGroupDefinition>.Empty);
        using var snapshots = new RuntimeSnapshots((_, version, _) =>
            Task.FromResult(new RuntimeSnapshotBuilder().Build(model, version)));
        await snapshots.PublishAsync([]);
        var backend = new ScaleCaptureBackend();
        var service = new RuntimeWmsRenderService(snapshots, new RenderService(backend), new AllowAllPermissionService());
        var arguments = new Dictionary<string, object> { ["SD"] = requestedScale };

        using var result = await service.GetMapAsync("roads", "", srs, "0,0,10,10", 100, 100,
            "image/png", false, null, formatOptions, null, arguments);
        if (invalidSrs)
        {
            Assert.Equal("InternalError", result.Code);
            Assert.Empty(backend.Scales);
            return;
        }
        Assert.Null(result.Code);
        var expected = requestedScale == "12345" ? 12345 :
            GeographicUtility.CalculateLocalScale(new Envelope(0, 10, 0, 10), 4326, 100, 100,
                Utility.GetDpi(formatOptions));
        Assert.Equal(expected, Assert.Single(backend.Scales), 8);
        using var alias = await service.GetMapAsync("roads", "", srs, "0,0,10,10", 100, 100,
            "image/png8", false, null, formatOptions, null, arguments);
        Assert.Null(alias.Code);
        Assert.Equal("image/png", alias.ContentType);
        using var jpeg = await service.GetMapAsync("roads", "", srs, "0,0,10,10", 100, 100,
            "image/jpeg", true, null, formatOptions, null, arguments);
        Assert.Equal("InvalidFormat", jpeg.Code);
    }

    private sealed class ScaleCaptureBackend : IImageRenderBackend
    {
        public List<double> Scales { get; } = [];
        public List<Coordinate> Coordinates { get; } = [];
        public string Id => "scale-capture";
        public ImageBackendCapabilities Capabilities => new SkiaImageRenderBackend().Capabilities;
        public bool CanEncode(string format, bool transparent) => true;
        public IRenderTarget CreateTarget(RenderTargetDescriptor descriptor) => new Target(Scales, Coordinates);

        private sealed class Target(List<double> scales, List<Coordinate> coordinates) : IRenderTarget
        {
            public void Draw(Geometry geometry, Symbolizer symbolizer, ExpressionContext context,
                CancellationToken cancellationToken)
            {
                scales.Add(context.Scale!.Value);
                coordinates.Add(geometry.Coordinate.Copy());
            }
            public void DrawRaster(Envelope extent, Envelope geometry, ImageData image, RasterSymbolizer symbolizer,
                ExpressionContext context, CancellationToken cancellationToken) => throw new NotSupportedException();
            public Stream Encode(string format, bool bordered, CancellationToken cancellationToken) => new MemoryStream([1]);
            public void Dispose() { }
        }
    }

    /// <summary>源查询范围使用源坐标系，绘制坐标使用请求坐标系。</summary>
    [Theory]
    [InlineData(4326, 3857, false)]
    [InlineData(3857, 4326, false)]
    [InlineData(4326, 3857, true)]
    public async Task VectorRenderingTransformsViewportAndGeometry(int sourceSrid, int outputSrid, bool buffered)
    {
        var provider = new FeatureProvider
        {
            Coordinate = sourceSrid == 4326 ? new Coordinate(5, 5) : new Coordinate(556597.454, 557305.257)
        };
        var info = new SourceInfo
        {
            Srid = sourceSrid, Format = "postgis",
            Extent = sourceSrid == 4326 ? new ModelExtent(0, 0, 10, 10) :
                new ModelExtent(0, 0, 1113194.91, 1118889.98)
        };
        var binding = new LayerDataBinding
        {
            SourceId = "roads",
            Buffers = buffered ? [new BufferRule { Size = 10,
                VisibleLimit = new VisibleLimit(VisibleLimitUnits.Scale, null, null) }] : [],
            QueryOptions = new QueryOptions { OrderBy = "name asc" }
        };
        var sheet = new StyleSheet([new StyleRule
        {
            Id = "rule", Name = "rule", Symbolizers = [new MarkerSymbolizer()]
        }], "roads-style");
        var definition = new LayerDefinition
        {
            Id = "roads", Name = "roads", ResourceGroupId = "default", DataBinding = binding,
            AvailableStyles = ["roads-style"], DefaultStyleSheetId = "roads-style", Enabled = true
        };
        var layer = new RuntimeLayer(definition, null, binding, [sheet], sheet,
            new DatabaseSourceDefinition { Id = "roads", Name = "roads", ConnectionProfileId = "db", TableOrView = "roads" },
            SourceOpenContext.ForFiles(), info, provider);
        var viewport = new Viewport
        {
            Extent = outputSrid == 3857
                ? new Envelope(445277.963, 667916.945, 445640.11, 669141.057)
                : new Envelope(4, 6, 4, 6),
            Width = 100, Height = 100, Transparent = true
        };
        var request = new RenderRequest([new RuntimeLayerSelection(layer, sheet, null, 0)], 1, viewport, outputSrid,
            new Zoom(1, ZoomUnits.Scale), "image/png", true, null, 1,
            ImmutableDictionary<string, object>.Empty, CancellationToken.None);
        var backend = new ScaleCaptureBackend();
        await using var result = await new RenderService(backend).RenderAsync(request);

        var coordinate = Assert.Single(backend.Coordinates);
        if (sourceSrid == 4326)
        {
            Assert.InRange(provider.LastRequest.Extent.MinX, buffered ? 3.79 : 3.99, buffered ? 3.81 : 4.01);
            Assert.InRange(provider.LastRequest.Extent.MaxX, buffered ? 6.19 : 5.99, buffered ? 6.21 : 6.01);
            Assert.InRange(coordinate.X, 556597, 556598);
            Assert.InRange(coordinate.Y, 557305, 557306);
        }
        else
        {
            Assert.InRange(provider.LastRequest.Extent.MinX, 445277, 445279);
            Assert.InRange(provider.LastRequest.Extent.MaxX, 667916, 667918);
            Assert.InRange(coordinate.X, 4.99999, 5.00001);
            Assert.InRange(coordinate.Y, 4.99999, 5.00001);
        }
        Assert.Equal("name asc", provider.LastRequest.OrderBy);
    }

    private sealed class FeatureProvider : ISourceProvider
    {
        public string ProviderId => "postgis";
        public SourceDataKind DataKind => SourceDataKind.Vector;
        public bool SupportsRequestFilter => true;
        public void ValidateRequestFilter(string filter) => JObject.Parse(filter);
        public VectorReadRequest LastRequest { get; private set; }
        public Coordinate Coordinate { get; init; } = new(5, 5);
        public bool NullAttributes { get; init; }
        public bool ThrowOnDispose { get; init; }

        public Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
            CancellationToken cancellationToken)
        {
            throw new System.NotSupportedException();
        }

        public Task<ISourceReader> OpenAsync(SourceDefinition definition, SourceInfo info,
            SourceOpenContext context, CancellationToken cancellationToken)
        {
            return Task.FromResult<ISourceReader>(new Reader(this, info));
        }

        private sealed class Reader(FeatureProvider owner, SourceInfo info) : IVectorReader
        {
            public SourceInfo Info { get; } = info;

            public async IAsyncEnumerable<Feature> QueryAsync(VectorReadRequest request,
                [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
            {
                owner.LastRequest = request;
                await Task.Yield();
                cancellationToken.ThrowIfCancellationRequested();
                var attributes = new Dictionary<string, dynamic>
                {
                    ["name"] = "Main road",
                    ["secret"] = "hidden"
                };
                yield return new Feature(new GeometryFactory().CreatePoint(owner.Coordinate.Copy()),
                    owner.NullAttributes ? null : attributes);
            }

            public ValueTask DisposeAsync()
            {
                if (owner.ThrowOnDispose) throw new InvalidOperationException("simulated disposal failure");
                return ValueTask.CompletedTask;
            }
        }
    }
}
