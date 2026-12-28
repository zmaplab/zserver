using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using NetTopologySuite.Geometries;
using Xunit;
using ZMap;
using ZMap.Engine.Query;
using ZMap.Engine.Runtime;
using ZMap.Infrastructure;
using ZMap.Model;
using ZMap.Runtime;
using ZMap.Source;
using ZMap.Style;

namespace ZServer.Tests;

/// <summary>验证通用空间查询请求构造、坐标转换、字段裁剪、数量限制和 Reader 释放。</summary>
public class FeatureQueryTests
{
    /// <summary>点击范围按左上角像素坐标和默认容差构建。</summary>
    [Fact]
    public void PixelEnvelopeUsesPixelCoordinatesAndTolerance()
    {
        var extent = new Envelope(0, 100, 0, 100);

        var center = SpatialQuery.CreatePixelEnvelope(extent, 100, 100, 50, 50);
        Assert.Equal(40, center.MinX);
        Assert.Equal(60, center.MaxX);
        Assert.Equal(40, center.MinY);
        Assert.Equal(60, center.MaxY);

        var topLeft = SpatialQuery.CreatePixelEnvelope(extent, 100, 100, 0, 0, 2);
        Assert.Equal(-2, topLeft.MinX);
        Assert.Equal(2, topLeft.MaxX);
        Assert.Equal(98, topLeft.MinY);
        Assert.Equal(102, topLeft.MaxY);

        Assert.Throws<ArgumentNullException>(() => SpatialQuery.CreatePixelEnvelope(null, 100, 100, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SpatialQuery.CreatePixelEnvelope(extent, 0, 100, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SpatialQuery.CreatePixelEnvelope(extent, 100, 100, 0, 0, -1));
    }

    /// <summary>同坐标系直接复用范围，不同坐标系按目标 SRID 转换。</summary>
    [Fact]
    public void TransformEnvelopeKeepsSameSridAndTransformsDifferentSrids()
    {
        var envelope = new Envelope(4.8, 5.2, 4.8, 5.2);
        Assert.Same(envelope, SpatialQuery.TransformEnvelope(envelope, 4326, 4326));

        var transformed = SpatialQuery.TransformEnvelope(envelope, 4326, 3857);
        var expected = envelope.Transform(4326, 3857);
        Assert.Equal(expected.MinX, transformed.MinX, 6);
        Assert.Equal(expected.MaxX, transformed.MaxX, 6);
        Assert.Equal(expected.MinY, transformed.MinY, 6);
        Assert.Equal(expected.MaxY, transformed.MaxY, 6);
    }

    /// <summary>读取请求工厂应用图层配置并与剩余要素数取较小值。</summary>
    [Fact]
    public void VectorReadRequestFactoryCombinesLayerOptionsAndRemainingLimit()
    {
        var binding = new LayerDataBinding
        {
            SourceId = "roads",
            FixedFilter = "status = 7",
            Fields = ["name"],
            QueryOptions = new QueryOptions
            {
                MaxFeatures = 5,
                OrderBy = "name asc",
                Timeout = TimeSpan.FromSeconds(3)
            }
        };
        var selection = CreateSelection("roads", new FakeProvider(), 4326, binding, "kind = 2");
        var extent = new ModelExtent(1, 2, 3, 4);

        var render = VectorReadRequestFactory.ForRender(extent, selection);
        Assert.Equal(extent, render.Extent);
        Assert.Equal("kind = 2", render.Filter);
        Assert.Equal("status = 7", render.FixedFilter);
        Assert.Equal("name asc", render.OrderBy);
        Assert.Equal(TimeSpan.FromSeconds(3), render.Timeout);
        Assert.Equal(5, render.MaxFeatures);
        Assert.Empty(render.Fields);
        Assert.Equal(new[] { "name" }, render.AllowedFilterFields);

        Assert.Equal(3, VectorReadRequestFactory.ForFeatureQuery(extent, selection, 3).MaxFeatures);
        Assert.Equal(5, VectorReadRequestFactory.ForFeatureQuery(extent, selection, 10).MaxFeatures);

        var unlimited = CreateSelection("unlimited", new FakeProvider(), 4326,
            new LayerDataBinding { SourceId = "unlimited" });
        Assert.Equal(7, VectorReadRequestFactory.ForFeatureQuery(extent, unlimited, 7).MaxFeatures);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            VectorReadRequestFactory.ForFeatureQuery(extent, selection, 0));
        Assert.Throws<ArgumentNullException>(() => VectorReadRequestFactory.ForRender(extent, null));
    }

    /// <summary>跨图层查询时转换源范围、累计限制数量、裁剪字段并标记来源图层。</summary>
    [Fact]
    public async Task FeatureQueryTransformsEnvelopeProjectsFieldsAndLimitsAcrossSelections()
    {
        var geographic = new FakeProvider
        {
            QueryFactory = (_, _) => EmitAsync(
                PointFeature(5, 5, new Dictionary<string, dynamic>
                {
                    ["name"] = "A1",
                    ["secret"] = "hidden"
                }),
                PointFeature(5.1, 5.1, new Dictionary<string, dynamic>
                {
                    ["name"] = "A2",
                    ["secret"] = "hidden"
                }))
        };
        var projected = new FakeProvider
        {
            QueryFactory = (_, _) => EmitAsync(
                PointFeature(100, 200, new Dictionary<string, dynamic> { ["name"] = "B1" }),
                PointFeature(100, 201, new Dictionary<string, dynamic> { ["name"] = "B2" }))
        };
        var first = CreateSelection("first", geographic, 4326, new LayerDataBinding
        {
            SourceId = "first",
            Fields = ["name"],
            FixedFilter = "status = 7",
            QueryOptions = new QueryOptions { MaxFeatures = 5 }
        }, "kind = 2");
        var second = CreateSelection("second", projected, 3857);
        var queryEnvelope = new Envelope(445277.963, 667916.945, 445640.11, 669141.057);
        var service = new FeatureQueryService();

        var result = (await service.QueryAsync(new FeatureQueryRequest(
            [first, second], queryEnvelope, 3857, 3, "source"))).ToList();

        Assert.Equal(3, result.Count);
        Assert.Equal("A1", result[0].Attributes["name"]);
        Assert.False(result[0].Attributes.Exists("secret"));
        Assert.Equal("first", result[0].Attributes["source"]);
        Assert.Equal("A2", result[1].Attributes["name"]);
        Assert.Equal("first", result[1].Attributes["source"]);
        Assert.Equal("B1", result[2].Attributes["name"]);
        Assert.Equal("second", result[2].Attributes["source"]);

        var firstRequest = Assert.Single(geographic.Requests);
        Assert.InRange(firstRequest.Extent.MinX, 3.99, 4.01);
        Assert.InRange(firstRequest.Extent.MaxX, 5.99, 6.01);
        Assert.InRange(firstRequest.Extent.MinY, 3.99, 4.01);
        Assert.InRange(firstRequest.Extent.MaxY, 5.99, 6.01);
        Assert.Equal("kind = 2", firstRequest.Filter);
        Assert.Equal("status = 7", firstRequest.FixedFilter);
        Assert.Equal(3, firstRequest.MaxFeatures);
        Assert.Equal(new[] { "name" }, firstRequest.AllowedFilterFields);

        var secondRequest = Assert.Single(projected.Requests);
        Assert.Equal(queryEnvelope.MinX, secondRequest.Extent.MinX);
        Assert.Equal(queryEnvelope.MinY, secondRequest.Extent.MinY);
        Assert.Equal(queryEnvelope.MaxX, secondRequest.Extent.MaxX);
        Assert.Equal(queryEnvelope.MaxY, secondRequest.Extent.MaxY);
        Assert.Equal(1, secondRequest.MaxFeatures);

        Assert.Equal(1, geographic.DisposeCount);
        Assert.Equal(1, projected.DisposeCount);
    }

    /// <summary>跳过空图形、非矢量图层和缺失 SRID 的源，无属性时不附加来源图层名。</summary>
    [Fact]
    public async Task FeatureQuerySkipsEmptyFeaturesAndMissingAttributes()
    {
        var provider = new FakeProvider
        {
            QueryFactory = (_, _) => EmitAsync(
                new Feature(new GeometryFactory().CreatePoint(), new Dictionary<string, dynamic> { ["name"] = "empty" }),
                PointFeature(1, 1),
                PointFeature(2, 2, new Dictionary<string, dynamic> { ["name"] = "ok" }))
        };
        var tile = new FakeProvider { DataKind = SourceDataKind.Tile };
        var noSrid = new FakeProvider();
        var selections = new[]
        {
            CreateSelection("tile", tile),
            CreateSelection("no-srid", noSrid, null),
            CreateSelection("vector", provider)
        };
        var result = (await new FeatureQueryService().QueryAsync(new FeatureQueryRequest(
            [.. selections], new Envelope(0, 10, 0, 10), 4326, 10))).ToList();

        Assert.Equal(2, result.Count);
        Assert.Equal(0, result[0].Attributes.Count);
        Assert.Equal("ok", result[1].Attributes["name"]);
        Assert.Equal(0, tile.OpenCount);
        Assert.Equal(0, noSrid.OpenCount);
        Assert.Equal(1, provider.OpenCount);
        Assert.Equal(1, provider.DisposeCount);
    }

    /// <summary>取消查询时向上传播取消并释放已打开的 Reader。</summary>
    [Fact]
    public async Task FeatureQueryCancellationDisposesReader()
    {
        var provider = new FakeProvider();
        provider.QueryFactory = (_, cancellationToken) =>
            WaitUntilCanceledAsync(provider, cancellationToken);
        var selection = CreateSelection("roads", provider);
        using var cancellation = new CancellationTokenSource();

        var query = new FeatureQueryService().QueryAsync(new FeatureQueryRequest(
            [selection], new Envelope(0, 10, 0, 10), 4326, 10), cancellation.Token);
        await provider.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => query);
        Assert.Equal(1, provider.DisposeCount);
    }

    /// <summary>空选择与非正数量限制直接返回空集合。</summary>
    [Fact]
    public async Task FeatureQueryReturnsEmptyForNoSelectionsOrNonPositiveLimit()
    {
        var service = new FeatureQueryService();
        Assert.Empty((await service.QueryAsync(new FeatureQueryRequest(
            default, new Envelope(0, 10, 0, 10), 4326, 10))).ToList());
        Assert.Empty((await service.QueryAsync(new FeatureQueryRequest(
            [CreateSelection("roads", new FakeProvider())], new Envelope(0, 10, 0, 10), 4326, 0))).ToList());
        await Assert.ThrowsAsync<ArgumentNullException>(() => service.QueryAsync(null));
    }

    private static RuntimeLayerSelection CreateSelection(string name, FakeProvider provider, int? srid = 4326,
        LayerDataBinding binding = null, string requestFilter = null)
    {
        binding ??= new LayerDataBinding { SourceId = name };
        var sheet = new StyleSheet([new StyleRule { Id = "rule", Name = "rule" }], name + "-style");
        var definition = new LayerDefinition
        {
            Id = name,
            Name = name,
            DataBinding = binding,
            AvailableStyles = [sheet.Id],
            DefaultStyleSheetId = sheet.Id,
            Enabled = true
        };
        var layer = new RuntimeLayer(definition, null, binding, [sheet], sheet,
            new DatabaseSourceDefinition
            {
                Id = name,
                Name = name,
                ConnectionProfileId = "db",
                TableOrView = name
            },
            SourceOpenContext.ForFiles(),
            new SourceInfo
            {
                Srid = srid,
                Format = "postgis",
                Extent = new ModelExtent(0, 0, 10, 10)
            },
            provider);
        return new RuntimeLayerSelection(layer, sheet, requestFilter, 0);
    }

    private static Feature PointFeature(double x, double y, IDictionary<string, dynamic> attributes = null)
    {
        return new Feature(new GeometryFactory().CreatePoint(new Coordinate(x, y)), attributes);
    }

    private static async IAsyncEnumerable<Feature> EmitAsync(params Feature[] features)
    {
        await Task.Yield();
        foreach (var feature in features)
        {
            yield return feature;
        }
    }

    private static async IAsyncEnumerable<Feature> WaitUntilCanceledAsync(FakeProvider provider,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        provider.Started.TrySetResult();
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        yield break;
    }

    private sealed class FakeProvider : ISourceProvider
    {
        public string ProviderId => "postgis";
        public SourceDataKind DataKind { get; init; } = SourceDataKind.Vector;
        public int OpenCount { get; private set; }
        public int DisposeCount { get; private set; }
        public List<VectorReadRequest> Requests { get; } = [];
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Func<VectorReadRequest, CancellationToken, IAsyncEnumerable<Feature>> QueryFactory { get; set; } =
            EmptyAsync;

        public Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<ISourceReader> OpenAsync(SourceDefinition definition, SourceInfo info,
            SourceOpenContext context, CancellationToken cancellationToken)
        {
            OpenCount++;
            return Task.FromResult<ISourceReader>(new Reader(this, info));
        }

        private static async IAsyncEnumerable<Feature> EmptyAsync(VectorReadRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Yield();
            yield break;
        }

        private sealed class Reader(FakeProvider owner, SourceInfo info) : IVectorReader
        {
            public SourceInfo Info { get; } = info;

            public IAsyncEnumerable<Feature> QueryAsync(VectorReadRequest request, CancellationToken cancellationToken)
            {
                owner.Requests.Add(request);
                return owner.QueryFactory(request, cancellationToken);
            }

            public ValueTask DisposeAsync()
            {
                owner.DisposeCount++;
                return ValueTask.CompletedTask;
            }
        }
    }
}
