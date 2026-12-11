using System.Collections.Immutable;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using ZMap;
using ZMap.Model;
using ZMap.Source;
using ZMap.Style;
using ZServer.Model;
using ZServer.Runtime;

namespace ZServer.Tests;

/// <summary>验证新运行时图层选择的组展开、服务白名单和首次出现去重。</summary>
public class RuntimeSelectionTests
{
    /// <summary>组成员按配置顺序展开，同名图层只保留首次出现。</summary>
    [Fact]
    public async Task ExpandsGroupAndDeduplicatesByLayerName()
    {
        var snapshot = CreateSnapshot();
        var service = new RuntimeLayerQueryService(snapshot);
        var result = await service.SelectAsync(["roads-group", "roads"], ServiceType.WMS);

        Assert.Equal(3, result.ExpandedCount);
        Assert.Single(result.Selections);
        Assert.Equal(1, result.DrawnCount);
        Assert.Equal("roads", result.Selections[0].Layer.Name);
    }

    /// <summary>服务白名单拒绝未发布目标并统一返回未定义错误。</summary>
    [Fact]
    public async Task RejectsLayerOutsideServiceWhitelist()
    {
        var snapshot = CreateSnapshot();
        var service = new RuntimeLayerQueryService(snapshot);
        await Assert.ThrowsAsync<System.InvalidOperationException>(() =>
            service.SelectAsync(["roads"], ServiceType.WMTS));
    }

    private static RuntimeSnapshot CreateSnapshot()
    {
        var provider = new FakeProvider();
        var catalog = new SourceCatalog(
            ImmutableDictionary<string, ConnectionProfileDefinition>.Empty,
            ImmutableDictionary<string, SourceDefinition>.Empty.Add("roads",
                new DatabaseSourceDefinition
                {
                    Id = "roads", Name = "roads", ConnectionProfileId = "legacy", TableOrView = "roads"
                }),
            ImmutableDictionary<string, SourceInfo>.Empty.Add("roads",
                new SourceInfo { Srid = 4326, Format = "postgis", Extent = new ModelExtent(0, 0, 1, 1) }),
            ImmutableDictionary<string, ResolvedConnectionProfile>.Empty,
            ImmutableDictionary<string, RemoteEndpointProfileDefinition>.Empty,
            ImmutableDictionary<string, ISourceProvider>.Empty.Add("roads", provider),
            [provider], null, [], null);
        var style = new StyleSheet([new StyleRule { Id = "roads-style", Name = "roads-style" }],
            "roads-style");
        var model = new ConfigurationModel(
            ImmutableDictionary<string, ResourceGroupDefinition>.Empty.Add("main",
                new ResourceGroupDefinition { Id = "main", Name = "main" }),
            catalog,
            ImmutableDictionary<string, StyleSheet>.Empty.Add("roads-style", style),
            ImmutableDictionary<string, LayerDefinition>.Empty.Add("roads", new LayerDefinition
            {
                Id = "roads",
                Name = "roads",
                ResourceGroupId = "main",
                DataBinding = new LayerDataBinding { SourceId = "roads" },
                AvailableStyles = ["roads-style"],
                DefaultStyleSheetId = "roads-style",
                Services = ImmutableHashSet<ServiceType>.Empty.Add(ServiceType.WMS),
                Enabled = true
            }),
            ImmutableDictionary<string, LayerGroupDefinition>.Empty.Add("roads-group",
                new LayerGroupDefinition
                {
                    Id = "roads-group",
                    Name = "roads-group",
                    LayerIds = ["roads", "roads"],
                    Services = ImmutableHashSet<ServiceType>.Empty.Add(ServiceType.WMS),
                    Enabled = true
                }));
        return new RuntimeSnapshotBuilder().Build(model, 1);
    }

    private sealed class FakeProvider : ISourceProvider
    {
        public string ProviderId => "postgis";
        public SourceDataKind DataKind => SourceDataKind.Vector;
        public Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
            CancellationToken cancellationToken) => throw new System.NotSupportedException();
        public Task<ISourceReader> OpenAsync(SourceDefinition definition, SourceInfo info,
            SourceOpenContext context, CancellationToken cancellationToken) => throw new System.NotSupportedException();
    }
}
