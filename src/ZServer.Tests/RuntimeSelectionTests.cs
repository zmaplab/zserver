using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using ZMap;
using ZMap.Configuration;
using ZMap.Engine.Runtime;
using ZMap.Model;
using ZMap.Permission;
using ZMap.Rendering;
using ZMap.Renderer.SkiaSharp;
using ZMap.Source;
using ZMap.Source.Postgre;
using ZMap.Style;
using ZServer.Runtime;

namespace ZServer.Tests;

/// <summary>验证新运行时图层选择的组展开、服务白名单和首次出现去重。</summary>
public class RuntimeSelectionTests
{
    /// <summary>候选发布前拒绝数据形态或后端不支持的符号器。</summary>
    /// <param name="incompatible">是否构造矢量源与栅格样式的不兼容组合。</param>
    /// <param name="unsupported">是否构造后端不支持的 Sprite 样式。</param>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void PublicationRejectsIncompatibleStyle(bool incompatible, bool unsupported)
    {
        var error = Assert.Throws<ModelValidationException>(() => CreateSnapshot(
            incompatibleStyle: incompatible, unsupportedSymbolizer: unsupported,
            backend: new SkiaImageRenderBackend()));
        Assert.Equal("unsupported", error.Code);
        Assert.Equal("layers.roads.availableStyles", error.Path);
    }

    /// <summary>后端能力检查允许正常样式候选发布。</summary>
    [Fact]
    public void PublicationAcceptsSupportedStyle()
    {
        using var snapshot = CreateSnapshot(supportedSymbolizer: true, backend: new SkiaImageRenderBackend());
        Assert.NotNull(snapshot.Layers["roads"]);
    }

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

    /// <summary>能力文档共享发布规则，并按协议坐标系约束过滤目标。</summary>
    [Fact]
    public async Task PublishedTargetsShareRulesAndApplySridFilter()
    {
        using var snapshot = CreateSnapshot(unrestrictedServices: true);
        var service = new RuntimeLayerQueryService(snapshot);
        var all = await service.GetPublishedTargetsAsync(ServiceType.WMS);
        Assert.Single(all.Layers);
        Assert.Single(all.Groups);

        var unsupported = await service.GetPublishedTargetsAsync(ServiceType.WMTS, srid => srid == 3857);
        Assert.Empty(unsupported.Layers);
        Assert.Empty(unsupported.Groups);

        var supported = await service.GetPublishedTargetsAsync(ServiceType.WMTS, srid => srid == 4326);
        Assert.Single(supported.Layers);
        Assert.Single(supported.Groups);

        var denied = new RuntimeLayerQueryService(snapshot, (_, _) => Task.FromResult(false));
        var visible = await denied.GetPublishedTargetsAsync(ServiceType.WMS);
        Assert.Empty(visible.Layers);
        Assert.Empty(visible.Groups);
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

    /// <summary>未显式配置图层授权身份时使用图层自身标识。</summary>
    [Fact]
    public async Task AuthorizationUsesLayerId()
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
        Assert.Equal("roads", authorizedResource);
    }

    /// <summary>批量授权展开并去重资源，只调用一次批量回调，不调用单资源回调。</summary>
    [Fact]
    public async Task BatchSelectionAuthorizesDeduplicatedResourcesOnce()
    {
        using var snapshot = CreateSnapshot(qualifiedGroup: true, independentAuthorization: true);
        var batchCalls = 0;
        var singleCalls = 0;
        var resourcesSeen = new List<string>();
        using var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        var service = new RuntimeLayerQueryService(snapshot,
            (_, _) =>
            {
                singleCalls++;
                return Task.FromResult(false);
            },
            (resources, cancellationToken) =>
            {
                batchCalls++;
                Assert.Equal(token, cancellationToken);
                resourcesSeen.AddRange(resources);
                return Task.FromResult<IReadOnlyDictionary<string, bool>>(
                    resources.ToDictionary(resource => resource, _ => true));
            });

        var result = await service.SelectTargetsAsync([
            new RuntimeLayerTarget("main:roads-group", null, null),
            new RuntimeLayerTarget("main:roads-group", null, null)
        ], ServiceType.WMS, cancellationToken: token);

        Assert.Equal(1, batchCalls);
        Assert.Equal(0, singleCalls);
        Assert.Equal(["tenant-auth", "group-auth", "roads-auth"], resourcesSeen);
        Assert.Equal(4, result.ExpandedCount);
        Assert.Single(result.Selections);
        Assert.Equal("roads", result.Selections[0].Layer.Name);
    }

    /// <summary>批量授权中任一父级或成员被拒绝时整个组目标失败且不泄露资源身份。</summary>
    [Theory]
    [InlineData("tenant-auth")]
    [InlineData("group-auth")]
    [InlineData("roads-auth")]
    public async Task BatchSelectionRejectsDeniedParentOrGroupMember(string deniedResource)
    {
        using var snapshot = CreateSnapshot(qualifiedGroup: true, independentAuthorization: true);
        var batchCalls = 0;
        var service = new RuntimeLayerQueryService(snapshot, authorizeBatch: (resources, _) =>
        {
            batchCalls++;
            return Task.FromResult<IReadOnlyDictionary<string, bool>>(
                resources.ToDictionary(resource => resource,
                    resource => !string.Equals(resource, deniedResource, StringComparison.Ordinal)));
        });
        var error = await Assert.ThrowsAsync<RuntimeSelectionException>(() => service.SelectTargetsAsync([
            new RuntimeLayerTarget("main:roads-group", "private-style", null)
        ], ServiceType.WMS));
        var missing = await Assert.ThrowsAsync<RuntimeSelectionException>(() =>
            service.SelectAsync(["missing"], ServiceType.WMS));
        Assert.Equal("LayerNotDefined", error.Code);
        Assert.Equal(missing.Message, error.Message);
        Assert.Equal(1, batchCalls);
    }

    /// <summary>批量授权异常按拒绝处理，异常内容不进入协议错误。</summary>
    [Fact]
    public async Task BatchAuthorizationFailureDoesNotExposeExceptionDetails()
    {
        using var snapshot = CreateSnapshot();
        var service = new RuntimeLayerQueryService(snapshot,
            authorizeBatch: (_, _) => Task.FromException<IReadOnlyDictionary<string, bool>>(
                new InvalidOperationException("private detail")));
        var error = await Assert.ThrowsAsync<RuntimeSelectionException>(() =>
            service.SelectAsync(["roads"], ServiceType.WMS));
        Assert.Equal("LayerNotDefined", error.Code);
        Assert.Equal("The requested layer is not published.", error.Message);
        Assert.DoesNotContain("private detail", error.Message, StringComparison.Ordinal);
    }

    /// <summary>批量授权阶段的请求取消会向上传播，而不是被转换为权限拒绝。</summary>
    [Fact]
    public async Task SelectionCancellationPropagatesToBatchAuthorization()
    {
        using var snapshot = CreateSnapshot();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new RuntimeLayerQueryService(snapshot, authorizeBatch: async (_, cancellationToken) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return System.Collections.Immutable.ImmutableDictionary<string, bool>.Empty;
        });
        using var cancellation = new CancellationTokenSource();
        var selection = service.SelectTargetsAsync([
            new RuntimeLayerTarget("roads", null, null)
        ], ServiceType.WMS, cancellationToken: cancellation.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => selection);
    }

    /// <summary>兼容单资源授权路径同样传播请求取消信号，并通过生产权限查询工厂传入令牌。</summary>
    [Fact]
    public async Task CompatibilitySingleAuthorizationReceivesCancellationFromPermissionQuery()
    {
        using var snapshot = CreateSnapshot();
        var permission = new TokenAwarePermission();
        var service = new RuntimePermissionQuery(permission).Create(snapshot);
        using var cancellation = new CancellationTokenSource();
        var selection = service.SelectAsync(["roads"], ServiceType.WMS, cancellationToken: cancellation.Token);
        await permission.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(cancellation.Token, permission.ObservedToken);
        Assert.Equal(0, permission.LegacyCalls);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => selection);
    }

    private sealed class TokenAwarePermission : IPermissionService
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken ObservedToken { get; private set; }
        public int LegacyCalls { get; private set; }

        public ValueTask<bool> EnforceAsync(string resource)
        {
            LegacyCalls++;
            return ValueTask.FromResult(false);
        }

        public async ValueTask<bool> EnforceAsync(string resource, CancellationToken cancellationToken)
        {
            ObservedToken = cancellationToken;
            Started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return true;
        }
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

    /// <summary>V2 资源组、图层组和图层使用独立身份，并按父级到子级顺序授权。</summary>
    [Fact]
    public async Task IndependentAuthorizationChecksParentAndOwnResources()
    {
        using var snapshot = CreateSnapshot(qualifiedGroup: true, independentAuthorization: true);
        var checks = new List<(string Kind, string Resource)>();
        var service = new RuntimeLayerQueryService(snapshot, (kind, resource) =>
        {
            checks.Add((kind, resource));
            return Task.FromResult(true);
        });

        await service.SelectAsync(["main:roads-group"], ServiceType.WMS);

        Assert.Equal([
            ("resourceGroup", "tenant-auth"),
            ("group", "group-auth"),
            ("resourceGroup", "tenant-auth"),
            ("layer", "roads-auth"),
            ("resourceGroup", "tenant-auth"),
            ("layer", "roads-auth")
        ], checks);
    }

    /// <summary>资源组或图层独立授权失败时均拒绝访问。</summary>
    [Theory]
    [InlineData("main")]
    [InlineData("roads")]
    public async Task DeniedResourceGroupOrLayerBlocksSelection(string denied)
    {
        using var snapshot = CreateSnapshot();
        var checks = new List<string>();
        var service = new RuntimeLayerQueryService(snapshot, (_, resource) =>
        {
            checks.Add(resource);
            return Task.FromResult(resource != denied);
        });

        var error = await Assert.ThrowsAsync<RuntimeSelectionException>(() =>
            service.SelectAsync(["roads"], ServiceType.WMS));
        Assert.Equal("LayerNotDefined", error.Code);
        Assert.Equal(denied == "main" ? ["main"] : new[] { "main", "roads" }, checks);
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

    /// <summary>查询目标在权限检查后拒绝图层组和不可查询的图层。</summary>
    [Fact]
    public async Task FeatureInfoSelectionRejectsGroupsAndNonQueryableLayersAfterAuthorization()
    {
        using var vector = CreateSnapshot(qualifiedGroup: true, independentAuthorization: true);
        var permitted = new RuntimeLayerQueryService(vector, (_, _) => Task.FromResult(true));
        var groupError = await Assert.ThrowsAsync<RuntimeSelectionException>(() =>
            permitted.SelectTargetsAsync([new RuntimeLayerTarget("main:roads-group", null, null)],
                ServiceType.WMS, queryableLayersOnly: true));
        Assert.Equal("LayerNotQueryable", groupError.Code);

        var denied = new RuntimeLayerQueryService(vector, (_, _) => Task.FromResult(false));
        var deniedError = await Assert.ThrowsAsync<RuntimeSelectionException>(() =>
            denied.SelectTargetsAsync([new RuntimeLayerTarget("main:roads-group", null, null)],
                ServiceType.WMS, queryableLayersOnly: true));
        Assert.Equal("LayerNotDefined", deniedError.Code);

        using var raster = CreateSnapshot(sourceKind: SourceDataKind.Tile);
        var rasterService = new RuntimeLayerQueryService(raster);
        var rasterError = await Assert.ThrowsAsync<RuntimeSelectionException>(() =>
            rasterService.SelectTargetsAsync([new RuntimeLayerTarget("roads", null, null)],
                ServiceType.WMS, queryableLayersOnly: true));
        Assert.Equal("LayerNotQueryable", rasterError.Code);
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
        ISourceProvider sourceProvider = null, IImageRenderBackend backend = null,
        bool unsupportedSymbolizer = false, bool supportedSymbolizer = false,
        bool independentAuthorization = false)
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
                Symbolizers = incompatibleStyle ? [new RasterSymbolizer()] :
                    unsupportedSymbolizer ? [new SpriteFillSymbolizer()] :
                    supportedSymbolizer ? [new FillSymbolizer()] : [] }],
            "roads-style");
        var model = new ConfigurationModel(
            ImmutableDictionary<string, ResourceGroupDefinition>.Empty.Add("main",
                new ResourceGroupDefinition
                {
                    Id = "main",
                    Name = "main",
                    AuthorizationResourceId = independentAuthorization ? "tenant-auth" : null
                }),
            catalog,
            ImmutableDictionary<string, StyleSheet>.Empty.Add("roads-style", style),
            ImmutableDictionary<string, LayerDefinition>.Empty.Add("roads", new LayerDefinition
            {
                Id = "roads",
                Name = "roads",
                ResourceGroupId = "main",
                AuthorizationResourceId = independentAuthorization ? "roads-auth" : null,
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
                    AuthorizationResourceId = independentAuthorization ? "group-auth" : null,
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
        try
        {
            return new RuntimeSnapshotBuilder().Build(model, 1, backend: backend);
        }
        catch
        {
            catalog.Dispose();
            throw;
        }
    }

    private sealed class FakeProvider(SourceDataKind sourceKind, bool supportsRequestFilter) : ISourceProvider
    {
        public string ProviderId => "postgis";
        public SourceDataKind DataKind => sourceKind;
        public bool SupportsRequestFilter => supportsRequestFilter;
        public void ValidateRequestFilter(string filter)
        {
            try { Newtonsoft.Json.Linq.JObject.Parse(filter); }
            catch (Newtonsoft.Json.JsonException exception)
            {
                throw new ArgumentException("Invalid filter.", exception);
            }
        }
        public Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
            CancellationToken cancellationToken) => throw new System.NotSupportedException();
        public Task<ISourceReader> OpenAsync(SourceDefinition definition, SourceInfo info,
            SourceOpenContext context, CancellationToken cancellationToken) => throw new System.NotSupportedException();
    }
}
