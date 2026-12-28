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
using ZMap.Configuration;
using ZMap.Engine.Rendering;
using ZMap.Engine.Runtime;
using ZMap.Model;
using ZMap.Infrastructure;
using ZMap.Rendering;
using ZMap.Renderer.SkiaSharp;
using ZMap.Runtime;
using ZMap.Source;
using ZMap.Source.Postgre;
using ZMap.Style;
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
        var tileProvider = new TileProvider();
        var source = new DatabaseSourceDefinition
        {
            Id = "roads",
            Name = "roads",
            ConnectionProfileId = "legacy",
            TableOrView = "roads"
        };
        var catalog = new SourceCatalog(
            ImmutableDictionary<string, ConnectionProfileDefinition>.Empty,
            ImmutableDictionary<string, SourceDefinition>.Empty.Add("roads", source).Add("imagery",
                new FileSourceDefinition { Id = "imagery", Name = "imagery", Uri = "image.tif", Format = "cog" }),
            ImmutableDictionary<string, SourceInfo>.Empty.Add("roads", new SourceInfo
            {
                Srid = 4326,
                Format = "postgis",
                Extent = new ModelExtent(0, 0, 10, 10),
                Fields = [new SourceField { Name = "name", Type = "text" }]
            }).Add("imagery", new SourceInfo { Srid = 4326, Format = "cog", Extent = new ModelExtent(0, 0, 10, 10) }),
            ImmutableDictionary<string, ResolvedConnectionProfile>.Empty,
            ImmutableDictionary<string, RemoteEndpointProfileDefinition>.Empty,
            ImmutableDictionary<string, ISourceProvider>.Empty.Add("roads", provider).Add("imagery", tileProvider),
            [provider, tileProvider], null, [], null);
        var model = new ConfigurationModel(
            ImmutableDictionary<string, ResourceGroupDefinition>.Empty.Add("default",
                new ResourceGroupDefinition { Id = "default", Name = "default" }),
            catalog,
            ImmutableDictionary<string, StyleSheet>.Empty.Add("roads-style",
                new StyleSheet([new StyleRule { Id = "rule", Name = "rule" }], "roads-style"))
                .Add("imagery-style", new StyleSheet(
                    [new StyleRule { Symbolizers = [new RasterSymbolizer()] }], "imagery-style")),
            ImmutableDictionary<string, LayerDefinition>.Empty.Add("roads", new LayerDefinition
            {
                Id = "roads",
                Name = "roads",
                ResourceGroupId = "default",
                DataBinding = new LayerDataBinding
                {
                    SourceId = "roads",
                    FixedFilter = "status = 7",
                    Fields = ["name"]
                },
                AvailableStyles = ["roads-style"],
                DefaultStyleSheetId = "roads-style",
                Enabled = true
            }).Add("imagery", new LayerDefinition
            {
                Id = "imagery", Name = "imagery", ResourceGroupId = "default",
                DataBinding = new LayerDataBinding { SourceId = "imagery" },
                AvailableStyles = ["imagery-style"], DefaultStyleSheetId = "imagery-style", Enabled = true
            }),
            ImmutableDictionary<string, LayerGroupDefinition>.Empty.Add("transport", new LayerGroupDefinition
            {
                Id = "transport", Name = "transport", ResourceGroupId = "default",
                LayerIds = ["roads"], Enabled = true
            }).Add("mixed", new LayerGroupDefinition
            {
                Id = "mixed", Name = "mixed", ResourceGroupId = "default",
                LayerIds = ["roads", "imagery"], Enabled = true
            }));
        using var snapshots = new TestRuntimeSnapshots((_, version, _) =>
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
        Assert.Equal("roads", feature.Attributes["___layer"]);
        var filter = JObject.Parse(provider.LastRequest.Filter);
        Assert.Equal("kind", filter.Value<string>("Field"));
        Assert.Equal(2, filter["Value"].Value<int>());
        Assert.Equal(1, provider.LastRequest.MaxFeatures);
        Assert.Equal("status = 7", provider.LastRequest.FixedFilter);
        var featureFilter = provider.LastRequest.Filter;

        var mapService = new RuntimeWmsRenderService(snapshots,
            new RenderService(new SkiaImageRenderBackend()), new AllowAllPermissionService());
        using var map = await mapService.GetMapAsync("roads", "", "EPSG:4326", "0,0,10,10", 100, 100,
            "image/png", true, null, null, """{"Field":"kind","Operator":"Equal","Value":2}""",
            new Dictionary<string, object>());
        Assert.Null(map.Code);
        Assert.True(JToken.DeepEquals(JToken.Parse(featureFilter), JToken.Parse(provider.LastRequest.Filter)));
        Assert.Equal("status = 7", provider.LastRequest.FixedFilter);

        var groupQuery = await service.GetFeatureInfoAsync("default:transport", "EPSG:4326",
            "0,0,10,10", 100, 100, "application/json", 1, 50, 50, null, null);
        Assert.Equal("LayerNotQueryable", groupQuery.Code);
        var mixedQuery = await service.GetFeatureInfoAsync("default:mixed", "EPSG:4326",
            "0,0,10,10", 100, 100, "application/json", 1, 50, 50, null, null);
        Assert.Equal("LayerNotQueryable", mixedQuery.Code);
        using var groupMap = await mapService.GetMapAsync("default:transport", "", "EPSG:4326",
            "0,0,10,10", 100, 100, "image/png", true, null, null, null,
            new Dictionary<string, object>());
        Assert.Null(groupMap.Code);
    }

    /// <summary>GetFeatureInfo 将请求坐标系下的点击范围转换到数据源坐标系。</summary>
    [Fact]
    public async Task FeatureInfoTransformsQueryEnvelopeToSourceSrid()
    {
        var provider = new FeatureProvider { Coordinate = new Coordinate(556597.454, 557305.257) };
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
                Srid = 3857,
                Format = "postgis",
                Extent = new ModelExtent(0, 0, 1113194.91, 1118889.98)
            }),
            ImmutableDictionary<string, ResolvedConnectionProfile>.Empty,
            ImmutableDictionary<string, RemoteEndpointProfileDefinition>.Empty,
            ImmutableDictionary<string, ISourceProvider>.Empty.Add("roads", provider),
            [provider], null, [], null);
        var sheet = new StyleSheet([new StyleRule { Id = "rule", Name = "rule" }], "roads-style");
        var model = new ConfigurationModel(
            ImmutableDictionary<string, ResourceGroupDefinition>.Empty,
            catalog,
            ImmutableDictionary<string, StyleSheet>.Empty.Add("roads-style", sheet),
            ImmutableDictionary<string, LayerDefinition>.Empty.Add("roads", new LayerDefinition
            {
                Id = "roads",
                Name = "roads",
                DataBinding = new LayerDataBinding { SourceId = "roads" },
                AvailableStyles = ["roads-style"],
                DefaultStyleSheetId = "roads-style",
                Enabled = true
            }),
            ImmutableDictionary<string, LayerGroupDefinition>.Empty);
        using var snapshots = new TestRuntimeSnapshots((_, version, _) =>
            Task.FromResult(new RuntimeSnapshotBuilder().Build(model, version)));
        await snapshots.PublishAsync([]);
        var service = new RuntimeWmsFeatureInfoService(snapshots, new AllowAllPermissionService());

        var result = await service.GetFeatureInfoAsync("roads", "EPSG:4326", "4,4,6,6",
            100, 100, "application/json", 1, 50, 50, null, null);

        Assert.Null(result.Code);
        var feature = Assert.Single(result.Features);
        Assert.Equal("roads", feature.Attributes["___layer"]);
        var expected = new Envelope(4.8, 5.2, 4.8, 5.2).Transform(4326, 3857);
        Assert.Equal(expected.MinX, provider.LastRequest.Extent.MinX, 6);
        Assert.Equal(expected.MaxX, provider.LastRequest.Extent.MaxX, 6);
        Assert.Equal(expected.MinY, provider.LastRequest.Extent.MinY, 6);
        Assert.Equal(expected.MaxY, provider.LastRequest.Extent.MaxY, 6);
    }

    /// <summary>PostGIS 分别参数化请求过滤和固定过滤。</summary>
    [Fact]
    public void CombinedFiltersCompileWithSeparateParameters()
    {
        const string requestFilter = """{"Field":"kind","Operator":"Equal","Value":42}""";
        using var provider = new PostgreSourceProvider();
        provider.ValidateRequestFilter(requestFilter);
        provider.ValidateFixedFilter("status = 7", new SourceInfo
        {
            Fields = [new SourceField { Name = "status", Type = "integer", Readable = true }]
        });
        using var source = new PostgreSource("Host=localhost;Database=fixture")
        {
            Table = "roads", Geometry = "geom", Where = "status = 7"
        };
        var parameters = new Dictionary<string, object>();
        var query = source.GetRequestSql(requestFilter, parameters);
        Assert.Equal(2, parameters.Count);
        Assert.DoesNotContain("41", query, StringComparison.Ordinal);
        Assert.DoesNotContain("42", query, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => provider.ValidateRequestFilter("{}"));
        Assert.Throws<DatasetValidationException>(() => provider.ValidateFixedFilter("status = 7",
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
            Id = "rule", Name = "rule",
            Symbolizers =
            [
                new MarkerSymbolizer
                {
                    Size = new CompiledStyleValue<int?>(context =>
                        context.Scale is { } scale ? (int)Math.Round(scale) : null)
                }
            ]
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
        using var snapshots = new TestRuntimeSnapshots((_, version, _) =>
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
        Assert.Equal(Math.Round(expected), Assert.Single(backend.Scales));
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
            public void Draw(Geometry geometry, EvaluatedSymbolizer symbolizer,
                CancellationToken cancellationToken)
            {
                if (symbolizer is EvaluatedMarkerSymbolizer marker)
                {
                    scales.Add(marker.Size);
                }

                coordinates.Add(geometry.Coordinate.Copy());
            }

            public void DrawRaster(Envelope extent, Envelope geometry, ImageData image,
                EvaluatedRasterSymbolizer symbolizer, CancellationToken cancellationToken) =>
                throw new NotSupportedException();

            public void DrawProjectedRaster(Envelope sourceExtent,
                ProjNet.CoordinateSystems.CoordinateSystem sourceCrs,
                ProjNet.CoordinateSystems.CoordinateSystem targetCrs, ImageData image,
                EvaluatedRasterSymbolizer symbolizer, CancellationToken cancellationToken) =>
                throw new NotSupportedException();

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
            Width = 100, Height = 100
        };
        var request = new RenderRequest([new RuntimeLayerSelection(layer, sheet, null, 0)], 1, viewport, outputSrid,
            new Zoom(1, ZoomUnits.Scale), "image/png", true, null, CancellationToken.None);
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

    private sealed class TileProvider : ISourceProvider
    {
        public string ProviderId => "cog";
        public SourceDataKind DataKind => SourceDataKind.Tile;
        public Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
            CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ISourceReader> OpenAsync(SourceDefinition definition, SourceInfo info,
            SourceOpenContext context, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class FeatureProvider : ISourceProvider
    {
        public string ProviderId => "postgis";
        public SourceDataKind DataKind => SourceDataKind.Vector;
        public bool SupportsRequestFilter => true;
        public void ValidateRequestFilter(string filter)
        {
            try { JObject.Parse(filter); }
            catch (Newtonsoft.Json.JsonException exception)
            {
                throw new ArgumentException("Invalid filter.", exception);
            }
        }
        public VectorReadRequest LastRequest { get; private set; }
        public Coordinate Coordinate { get; init; } = new(5, 5);
        public bool NullAttributes { get; init; }
        public bool ThrowOnDispose { get; init; }

        public Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
            CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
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
