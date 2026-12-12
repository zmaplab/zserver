using System.Collections.Generic;
using System.Collections.Immutable;
using System.Threading;
using System.Threading.Tasks;
using NetTopologySuite.Geometries;
using Xunit;
using ZMap;
using ZMap.Model;
using ZMap.Runtime;
using ZMap.Source;
using ZMap.Style;
using ZServer.Model;
using ZServer.Runtime;

namespace ZServer.Tests;

/// <summary>验证 Runtime GetFeatureInfo 的 VectorReader 查询和 Fields 裁剪。</summary>
public class RuntimeFeatureInfoTests
{
    /// <summary>Runtime 查询返回命中要素并移除未请求字段。</summary>
    [Fact]
    public async Task QueriesRuntimeVectorAndProjectsFields()
    {
        var provider = new FeatureProvider();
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
                    DefinitionFilter = "kind = 1",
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
            "kind = 2",
            CancellationToken.None);

        Assert.Null(result.Code);
        var feature = Assert.Single(result.Features);
        Assert.Equal("Main road", feature.Attributes["name"]);
        Assert.False(feature.Attributes.Exists("secret"));
        Assert.Equal("(kind = 1) AND (kind = 2)", provider.LastRequest.Filter);
        Assert.Equal(1, provider.LastRequest.MaxFeatures);
    }

    private sealed class FeatureProvider : ISourceProvider
    {
        public string ProviderId => "postgis";
        public SourceDataKind DataKind => SourceDataKind.Vector;
        public VectorReadRequest LastRequest { get; private set; }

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
                yield return new Feature(new GeometryFactory().CreatePoint(new Coordinate(5, 5)), attributes);
            }

            public ValueTask DisposeAsync()
            {
                return ValueTask.CompletedTask;
            }
        }
    }
}
