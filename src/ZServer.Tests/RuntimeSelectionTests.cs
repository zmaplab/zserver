using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using ZMap;
using ZMap.Model;
using ZMap.Source;
using ZMap.Source.Postgre;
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
        using var snapshot = CreateSnapshot();
        var checks = 0;
        var service = new RuntimeLayerQueryService(snapshot, (kind, _) =>
        {
            if (kind == "layer") checks++;
            return Task.FromResult(true);
        });
        var result = await service.SelectAsync(["roads-group", "roads"], ServiceType.WMS);

        Assert.Equal(3, result.ExpandedCount);
        Assert.Single(result.Selections);
        Assert.Equal(1, result.DrawnCount);
        Assert.Equal(3, checks);
        Assert.Equal("roads", result.Selections[0].Layer.Name);
    }

    /// <summary>服务白名单拒绝未发布目标并统一返回未定义错误。</summary>
    [Fact]
    public async Task RejectsLayerOutsideServiceWhitelist()
    {
        var snapshot = CreateSnapshot();
        var service = new RuntimeLayerQueryService(snapshot);
        await Assert.ThrowsAnyAsync<System.InvalidOperationException>(() =>
            service.SelectAsync(["roads"], ServiceType.WMTS));
    }

    /// <summary>禁用目标及其组不发布；空服务声明保留旧配置的开放行为。</summary>
    [Fact]
    public async Task DisabledTargetsAndServiceDeclarationsAreEnforced()
    {
        using var disabledLayer = CreateSnapshot(layerEnabled: false);
        var layerService = new RuntimeLayerQueryService(disabledLayer);
        await Assert.ThrowsAsync<RuntimeSelectionException>(() =>
            layerService.SelectAsync(["roads"], ServiceType.WMS));
        await Assert.ThrowsAsync<RuntimeSelectionException>(() =>
            layerService.SelectAsync(["roads-group"], ServiceType.WMS));

        using var disabledGroup = CreateSnapshot(groupEnabled: false);
        await Assert.ThrowsAsync<RuntimeSelectionException>(() =>
            new RuntimeLayerQueryService(disabledGroup).SelectAsync(["roads-group"], ServiceType.WMS));

        using var unrestricted = CreateSnapshot(unrestrictedServices: true);
        var open = new RuntimeLayerQueryService(unrestricted);
        Assert.Single((await open.SelectAsync(["roads"], ServiceType.WMTS)).Selections);
        Assert.Single((await open.SelectAsync(["roads-group"], ServiceType.WMTS)).Selections);

        using var mixed = CreateSnapshot(groupWmtsOnly: true);
        await Assert.ThrowsAsync<RuntimeSelectionException>(() =>
            new RuntimeLayerQueryService(mixed).SelectAsync(["roads-group"], ServiceType.WMTS));
    }

    /// <summary>组成员未授权时整个目标失败，错误不暴露成员或请求样式。</summary>
    [Fact]
    public async Task DeniedGroupMemberRejectsEntireSelectionBeforeStyleValidation()
    {
        using var snapshot = CreateSnapshot();
        var service = new RuntimeLayerQueryService(snapshot,
            (kind, resource) => Task.FromResult(kind != "layer"));
        var error = await Assert.ThrowsAnyAsync<System.InvalidOperationException>(() =>
            service.SelectAsync(["roads-group"], ServiceType.WMS, "private-style"));
        Assert.Equal("The requested layer is not published.", error.Message);
        var missing = await Assert.ThrowsAnyAsync<System.InvalidOperationException>(() =>
            service.SelectAsync(["missing-group"], ServiceType.WMS));
        Assert.Equal(missing.Message, error.Message);
    }

    /// <summary>组成员没有同名样式时回退默认样式；独立图层仍严格验证样式。</summary>
    [Fact]
    public async Task GroupMemberFallsBackToDefaultStyle()
    {
        using var snapshot = CreateSnapshot();
        var service = new RuntimeLayerQueryService(snapshot);
        var group = await service.SelectAsync(["roads-group"], ServiceType.WMS, "other-style");
        Assert.Single(group.Selections);
        Assert.Equal("roads-style", group.Selections[0].StyleSheet.Id);
        Assert.Equal(0, group.Selections[0].TargetIndex);
        await Assert.ThrowsAnyAsync<System.InvalidOperationException>(() =>
            service.SelectAsync(["roads"], ServiceType.WMS, "other-style"));
    }

    /// <summary>图层授权使用资源组标识，与旧选择器的权限资源保持一致。</summary>
    [Fact]
    public async Task AuthorizationUsesResourceGroupId()
    {
        using var snapshot = CreateSnapshot();
        string authorizedResource = null;
        var service = new RuntimeLayerQueryService(snapshot, (kind, resource) =>
        {
            if (kind == "layer") authorizedResource = resource;
            return Task.FromResult(true);
        });
        var result = await service.SelectAsync(["roads"], ServiceType.WMS);
        Assert.Single(result.Selections);
        Assert.Equal("main", authorizedResource);
    }

    /// <summary>跨目标重复图层只绘制首次选择，同时所有目标均先完成授权。</summary>
    [Fact]
    public async Task BatchSelectionDeduplicatesAcrossTargets()
    {
        using var snapshot = CreateSnapshot();
        var checks = 0;
        var service = new RuntimeLayerQueryService(snapshot, (kind, _) =>
        {
            if (kind == "layer") checks++;
            return Task.FromResult(true);
        });
        var result = await service.SelectTargetsAsync([
            new RuntimeLayerTarget("roads", null, null),
            new RuntimeLayerTarget("roads", null, null)
        ], ServiceType.WMS);
        Assert.Equal(2, checks);
        Assert.Equal(2, result.ExpandedCount);
        Assert.Single(result.Selections);
        Assert.Equal(0, result.Selections[0].TargetIndex);
    }

    /// <summary>多目标样式与过滤保持原始下标；重复目标保留首次结果但仍完成授权。</summary>
    [Fact]
    public async Task SelectionPreservesTargetStylesFiltersAndFirstDuplicate()
    {
        const string firstFilter = """{"field":"height","operator":"GreaterThan","value":10}""";
        const string secondFilter = """{"field":"depth","operator":"LessThan","value":5}""";
        using var snapshot = CreateSnapshot(richSelection: true);
        var checks = 0;
        var service = new RuntimeLayerQueryService(snapshot, (kind, _) =>
        {
            if (kind == "layer") checks++;
            return Task.FromResult(true);
        });
        var result = await service.SelectTargetsAsync([
            new RuntimeLayerTarget("roads", "roads-night", firstFilter),
            new RuntimeLayerTarget("land", "land-default", secondFilter),
            new RuntimeLayerTarget("roads", "roads-style", secondFilter)
        ], ServiceType.WMS);
        Assert.Equal(3, result.ExpandedCount);
        Assert.Equal(2, result.DrawnCount);
        Assert.Equal(3, checks);
        Assert.Collection(result.Selections,
            selection =>
            {
                Assert.Equal("roads", selection.Layer.Name);
                Assert.Equal("roads-night", selection.StyleSheet.Id);
                Assert.Equal(firstFilter, selection.RequestFilter);
                Assert.Equal(0, selection.TargetIndex);
            },
            selection =>
            {
                Assert.Equal("land", selection.Layer.Name);
                Assert.Equal("land-default", selection.StyleSheet.Id);
                Assert.Equal(secondFilter, selection.RequestFilter);
                Assert.Equal(1, selection.TargetIndex);
            });
    }

    /// <summary>并发选择各自保持样式和过滤，不修改快照中的图层默认设置。</summary>
    [Fact]
    public async Task ConcurrentSelectionsDoNotMutateSharedLayer()
    {
        const string filter = """{"field":"height","operator":"GreaterThan","value":10}""";
        using var snapshot = CreateSnapshot(richSelection: true);
        var service = new RuntimeLayerQueryService(snapshot);
        var tasks = Enumerable.Range(0, 40).Select(index => Task.Run(async () =>
        {
            var style = index % 2 == 0 ? "roads-style" : "roads-night";
            var requestFilter = index % 2 == 0 ? null : filter;
            var result = await service.SelectAsync(["roads"], ServiceType.WMS, style, requestFilter);
            var selection = Assert.Single(result.Selections);
            Assert.Equal(style, selection.StyleSheet.Id);
            Assert.Equal(requestFilter, selection.RequestFilter);
        }));
        await Task.WhenAll(tasks);
        Assert.Equal("roads-style", snapshot.Layers["roads"].DefaultStyleSheet.Id);
        Assert.Null(snapshot.Layers["roads"].DataBinding.DefinitionFilter);
    }

    /// <summary>组样式仅在成员支持时应用，否则按成员回退默认样式。</summary>
    [Fact]
    public async Task GroupStyleMatchesEachMemberAndFallsBackIndependently()
    {
        using var snapshot = CreateSnapshot(richSelection: true);
        var service = new RuntimeLayerQueryService(snapshot);
        var result = await service.SelectAsync(["roads-group"], ServiceType.WMS, "roads-night");
        Assert.Collection(result.Selections,
            selection => Assert.Equal("roads-night", selection.StyleSheet.Id),
            selection => Assert.Equal("land-default", selection.StyleSheet.Id));
        var unknown = await service.SelectAsync(["roads-group"], ServiceType.WMS, "missing");
        Assert.Collection(unknown.Selections,
            selection => Assert.Equal("roads-style", selection.StyleSheet.Id),
            selection => Assert.Equal("land-default", selection.StyleSheet.Id));
    }

    /// <summary>重复目标仍须校验后续样式，不能因首次选择已存在而忽略错误。</summary>
    [Fact]
    public async Task DuplicateTargetStillValidatesLaterStyle()
    {
        using var snapshot = CreateSnapshot();
        var service = new RuntimeLayerQueryService(snapshot);
        var error = await Assert.ThrowsAsync<RuntimeSelectionException>(() => service.SelectTargetsAsync([
            new RuntimeLayerTarget("roads", "roads-style", null),
            new RuntimeLayerTarget("roads", "missing-style", null)
        ], ServiceType.WMS));
        Assert.Equal("StyleNotDefined", error.Code);
    }

    /// <summary>较晚重复项被拒绝时整个请求失败，错误与不存在目标一致。</summary>
    [Fact]
    public async Task DeniedLaterDuplicateDoesNotLeakTarget()
    {
        using var snapshot = CreateSnapshot();
        var checks = 0;
        var service = new RuntimeLayerQueryService(snapshot, (kind, _) =>
            Task.FromResult(kind != "layer" || ++checks == 1));
        var denied = await Assert.ThrowsAsync<RuntimeSelectionException>(() => service.SelectTargetsAsync([
            new RuntimeLayerTarget("roads", null, null),
            new RuntimeLayerTarget("roads", null, null)
        ], ServiceType.WMS));
        var missing = await Assert.ThrowsAsync<RuntimeSelectionException>(() =>
            service.SelectAsync(["missing"], ServiceType.WMS));
        Assert.Equal(2, checks);
        Assert.Equal(missing.Code, denied.Code);
        Assert.Equal(missing.Message, denied.Message);
    }

    /// <summary>权限服务异常按拒绝处理，异常内容不进入协议错误。</summary>
    [Fact]
    public async Task AuthorizationFailureDoesNotExposeExceptionDetails()
    {
        using var snapshot = CreateSnapshot();
        var service = new RuntimeLayerQueryService(snapshot,
            (_, _) => Task.FromException<bool>(new System.InvalidOperationException("private detail")));
        var error = await Assert.ThrowsAnyAsync<System.InvalidOperationException>(() =>
            service.SelectAsync(["roads"], ServiceType.WMS));
        Assert.Equal("The requested layer is not published.", error.Message);
    }

    /// <summary>属于资源组的图层组必须使用限定名称，不能通过裸名绕过解析。</summary>
    [Fact]
    public async Task GroupWithResourceGroupRequiresQualifiedName()
    {
        using var snapshot = CreateSnapshot(qualifiedGroup: true);
        var service = new RuntimeLayerQueryService(snapshot);
        await Assert.ThrowsAnyAsync<System.InvalidOperationException>(() =>
            service.SelectAsync(["roads-group"], ServiceType.WMS));
        var result = await service.SelectAsync(["main:roads-group"], ServiceType.WMS);
        Assert.Single(result.Selections);
    }

    /// <summary>图层与限定组同名时，裸名指向图层，限定名指向图层组。</summary>
    [Fact]
    public async Task QualifiedGroupAndSameNameLayerRemainDistinct()
    {
        using var snapshot = CreateSnapshot(qualifiedGroup: true, groupName: "roads");
        var service = new RuntimeLayerQueryService(snapshot);
        var layer = await service.SelectAsync(["roads"], ServiceType.WMS);
        var group = await service.SelectAsync(["main:roads"], ServiceType.WMS);
        Assert.Equal(1, layer.ExpandedCount);
        Assert.Equal(2, group.ExpandedCount);
    }

    /// <summary>限定组被拒绝时，同名图层不允许通过限定名绕过组授权。</summary>
    [Fact]
    public async Task DeniedQualifiedGroupDoesNotFallBackToSameNameLayer()
    {
        using var snapshot = CreateSnapshot(qualifiedGroup: true, groupName: "roads");
        var service = new RuntimeLayerQueryService(snapshot,
            (kind, _) => Task.FromResult(kind != "group"));
        Assert.Single((await service.SelectAsync(["roads"], ServiceType.WMS)).Selections);
        var error = await Assert.ThrowsAsync<RuntimeSelectionException>(() =>
            service.SelectAsync(["main:roads"], ServiceType.WMS));
        Assert.Equal("LayerNotDefined", error.Code);
    }

    /// <summary>协议目标名区分大小写，避免请求指向不同的已发布资源。</summary>
    [Fact]
    public async Task LayerAndGroupNamesAreCaseSensitive()
    {
        using var snapshot = CreateSnapshot();
        var service = new RuntimeLayerQueryService(snapshot);
        await Assert.ThrowsAnyAsync<System.InvalidOperationException>(() =>
            service.SelectAsync(["ROADS"], ServiceType.WMS));
        await Assert.ThrowsAnyAsync<System.InvalidOperationException>(() =>
            service.SelectAsync(["ROADS-GROUP"], ServiceType.WMS));
    }

    /// <summary>组展开后，成员选择保留组级可见范围供渲染阶段使用。</summary>
    [Fact]
    public async Task GroupVisibilityIsPreservedOnSelections()
    {
        var limit = new VisibleLimit(VisibleLimitUnits.Scale, 1000, 2000);
        using var snapshot = CreateSnapshot(groupVisible: limit);
        var result = await new RuntimeLayerQueryService(snapshot).SelectAsync(["roads-group"], ServiceType.WMS);
        Assert.Equal(limit, Assert.Single(result.Selections).GroupVisibleLimit);
    }

    /// <summary>矢量源不能以栅格符号器进行绘制，选择阶段返回样式错误。</summary>
    [Fact]
    public async Task RejectsStyleIncompatibleWithSourceKind()
    {
        using var snapshot = CreateSnapshot(incompatibleStyle: true);
        var service = new RuntimeLayerQueryService(snapshot);
        var error = await Assert.ThrowsAnyAsync<System.InvalidOperationException>(() =>
            service.SelectAsync(["roads"], ServiceType.WMS));
        Assert.Equal("The requested style is not applicable.", error.Message);
    }

    /// <summary>纯 V2 符号器按声明的数据形态参与样式适用性检查。</summary>
    /// <param name="sourceKind">图层数据源形态。</param>
    /// <param name="kind">符号器声明的数据形态。</param>
    /// <param name="expected">该符号器是否适用于图层。</param>
    [Theory]
    [InlineData(SourceDataKind.Vector, SymbolizerKind.Vector, true)]
    [InlineData(SourceDataKind.Vector, SymbolizerKind.Raster, false)]
    [InlineData(SourceDataKind.Raster, SymbolizerKind.Vector, false)]
    [InlineData(SourceDataKind.Raster, SymbolizerKind.Raster, true)]
    [InlineData(SourceDataKind.Tile, SymbolizerKind.Vector, false)]
    [InlineData(SourceDataKind.Tile, SymbolizerKind.Raster, true)]
    [InlineData(SourceDataKind.Vector, SymbolizerKind.Unspecified, false)]
    public void V2SymbolizerKindControlsCompatibility(SourceDataKind sourceKind, SymbolizerKind kind, bool expected)
    {
        using var snapshot = CreateSnapshot(sourceKind: sourceKind);
        var sheet = new StyleSheet([new StyleRule { Symbolizers = [new KindSymbolizer(kind)] }]);
        Assert.Equal(expected, RuntimeStyleCompatibility.IsApplicable(snapshot.Layers["roads"], sheet));
    }

    private sealed class KindSymbolizer(SymbolizerKind kind) : Symbolizer
    {
        public override SymbolizerKind Kind => kind;
    }

    /// <summary>不支持过滤的 Provider 不得忽略客户端指定的过滤。</summary>
    [Fact]
    public async Task RejectsFilterForUnsupportedProvider()
    {
        using var snapshot = CreateSnapshot();
        var service = new RuntimeLayerQueryService(snapshot);
        var error = await Assert.ThrowsAnyAsync<System.InvalidOperationException>(() =>
            service.SelectAsync(["roads"], ServiceType.WMS, filter: """{"Field":"x","Operator":"Equal","Value":1}"""));
        Assert.Equal("The requested filter is not supported.", error.Message);
    }

    /// <summary>PostGIS 请求过滤中的非法字段在选择阶段被拒绝，无需打开数据源。</summary>
    [Fact]
    public async Task RejectsInvalidPostgisFilterBeforeOpeningReader()
    {
        using var provider = new PostgreSourceProvider();
        using var snapshot = CreateSnapshot(sourceProvider: provider);
        var service = new RuntimeLayerQueryService(snapshot);
        var error = await Assert.ThrowsAsync<RuntimeSelectionException>(() => service.SelectAsync(
            ["roads"], ServiceType.WMS, filter: """{"field":"id OR true","operator":"Equal","value":1}"""));
        Assert.Equal("FilterDefinedError", error.Code);
    }

    private static RuntimeSnapshot CreateSnapshot(bool qualifiedGroup = false, bool incompatibleStyle = false,
        VisibleLimit? groupVisible = null, SourceDataKind sourceKind = SourceDataKind.Vector,
        string groupName = "roads-group", bool richSelection = false, bool layerEnabled = true,
        bool groupEnabled = true, bool unrestrictedServices = false, bool groupWmtsOnly = false,
        ISourceProvider sourceProvider = null)
    {
        var provider = sourceProvider ?? new FakeProvider(sourceKind, richSelection);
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
        var style = new StyleSheet([new StyleRule { Id = "roads-style", Name = "roads-style",
                Symbolizers = incompatibleStyle ? [new RasterSymbolizer()] : [] }],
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
                Services = unrestrictedServices ? ImmutableHashSet<ServiceType>.Empty :
                    ImmutableHashSet<ServiceType>.Empty.Add(ServiceType.WMS),
                Enabled = layerEnabled
            }),
            ImmutableDictionary<string, LayerGroupDefinition>.Empty.Add(groupName,
                new LayerGroupDefinition
                {
                    Id = groupName,
                    Name = groupName,
                    ResourceGroupId = qualifiedGroup ? "main" : null,
                    VisibleLimit = groupVisible,
                    LayerIds = ["roads", "roads"],
                    Services = unrestrictedServices ? ImmutableHashSet<ServiceType>.Empty :
                        ImmutableHashSet<ServiceType>.Empty.Add(groupWmtsOnly ? ServiceType.WMTS : ServiceType.WMS),
                    Enabled = groupEnabled
                }));
        if (richSelection)
        {
            var roads = model.Layers["roads"] with { AvailableStyles = ["roads-style", "roads-night"] };
            var land = roads with
            {
                Id = "land", Name = "land", AvailableStyles = ["land-default"],
                DefaultStyleSheetId = "land-default"
            };
            var group = model.Groups[groupName] with { LayerIds = ["roads", "land"] };
            model = new ConfigurationModel(model.ResourceGroups, model.Sources,
                model.StyleSheets.Add("roads-night", new StyleSheet([], "roads-night"))
                    .Add("land-default", new StyleSheet([], "land-default")),
                model.Layers.SetItem("roads", roads).Add("land", land),
                model.Groups.SetItem(groupName, group));
        }
        return new RuntimeSnapshotBuilder().Build(model, 1);
    }

    private sealed class FakeProvider(SourceDataKind sourceKind, bool supportsRequestFilter) : ISourceProvider
    {
        public string ProviderId => "postgis";
        public SourceDataKind DataKind => sourceKind;
        public bool SupportsRequestFilter => supportsRequestFilter;
        public void ValidateRequestFilter(string filter) => Newtonsoft.Json.Linq.JObject.Parse(filter);
        public Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
            CancellationToken cancellationToken) => throw new System.NotSupportedException();
        public Task<ISourceReader> OpenAsync(SourceDefinition definition, SourceInfo info,
            SourceOpenContext context, CancellationToken cancellationToken) => throw new System.NotSupportedException();
    }
}
