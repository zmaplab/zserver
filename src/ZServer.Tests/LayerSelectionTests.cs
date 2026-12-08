using System;
using System.Collections.Concurrent;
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
using ZMap.Ogc;
using ZMap.Ogc.Wms;
using ZMap.Permission;
using ZMap.Source;
using ZMap.Source.Postgre;
using ZMap.Style;
using ZServer.Store;

namespace ZServer.Tests;

/// <summary>验证请求级 LayerSelection 的展开顺序、去重、样式、过滤、服务白名单和成员授权。</summary>
public class LayerSelectionTests
{
    private const string ValidFilter = """{"field":"height","operator":"GreaterThan","value":10}""";

    /// <summary>多个原始目标的样式与过滤按下标对齐，不因展开、排序或去重错位。</summary>
    [Fact]
    public async Task StylesAndFiltersStayAlignedWithOriginalTargets()
    {
        var roads = CreateLayer("roads", [ServiceType.WMS], ["roads-day", "roads-night"]);
        var lakes = CreateLayer("lakes", [ServiceType.WMS], ["lakes-day", "lakes-night"]);
        var service = CreateService(("roads", roads), ("lakes", lakes));
        const string secondFilter = """{"field":"depth","operator":"LessThan","value":5}""";

        using var result = await service.SelectAsync(
        [
            new LayerQuery(null, "roads", "roads-night", ValidFilter),
            new LayerQuery(null, "lakes", "lakes-night", secondFilter)
        ], ServiceType.WMS, new RecordingPermission(), "trace");

        Assert.True(result.IsSuccess, result.Message);
        Assert.Equal(["roads", "lakes"], result.Layers.Select(x => x.Name));
        Assert.Equal([0, 1], result.Drawn.Select(x => x.TargetIndex));
        Assert.Equal(["roads-night", "lakes-night"], result.Drawn.Select(x => x.StyleId));
        Assert.Equal([ValidFilter, secondFilter], result.Drawn.Select(x => x.Filter));
        Assert.Equal(2, result.ExpandedCount);
        Assert.Equal(2, result.DrawnCount);
    }

    /// <summary>直接请求同名图层两次时保留首次样式与过滤，但仍校验并授权后续项。</summary>
    [Fact]
    public async Task RepeatedDirectLayerKeepsFirstSelectionAndAuthorizesLaterDuplicate()
    {
        var roads = CreateLayer("roads", [ServiceType.WMS], ["roads-day", "roads-night"]);
        var service = CreateService(("roads", roads));
        var permission = new RecordingPermission();

        using var result = await service.SelectAsync(
        [
            new LayerQuery(null, "roads", "roads-night", ValidFilter),
            new LayerQuery(null, "roads", "roads-day", """{"field":"name","operator":"Equal","value":"x"}""")
        ], ServiceType.WMS, permission, "trace");

        Assert.True(result.IsSuccess, result.Message);
        Assert.Equal(2, result.ExpandedCount);
        Assert.Equal(1, result.DrawnCount);
        var first = Assert.Single(result.Drawn);
        Assert.Equal("roads-night", first.StyleId);
        Assert.Equal(ValidFilter, first.Filter);
        Assert.Equal(0, first.TargetIndex);
        Assert.False(first.IsDuplicate);
        Assert.True(result.Expanded[1].IsDuplicate);
        Assert.Equal("roads-day", result.Expanded[1].StyleId);
        Assert.Equal(2, permission.Calls.Count);
        Assert.All(permission.Calls, call => Assert.Equal("roads", call.Resource));
    }

    /// <summary>组内成员按配置顺序展开，样式按已发布 ID 精确匹配，未命中成员回退默认。</summary>
    [Fact]
    public async Task GroupMatchesPublishedStylePerMemberAndFallsBackToDefault()
    {
        var roads = CreateLayer("roads", [ServiceType.WMS], ["roads-day", "roads-night"]);
        var land = CreateLayer("landuse", [ServiceType.WMS], ["landuse-default"]);
        var group = CreateGroup("transport", [roads, land], [ServiceType.WMS]);
        var service = CreateServiceWithGroup([("roads", roads), ("landuse", land)], group);

        using var result = await service.SelectAsync([new LayerQuery("owner", "transport", "roads-night")],
            ServiceType.WMS, new RecordingPermission(), "trace");

        Assert.True(result.IsSuccess, result.Message);
        Assert.Equal(["roads", "landuse"], result.Layers.Select(x => x.Name));
        Assert.Equal("roads-night", result.Drawn[0].StyleId);
        Assert.Equal("landuse-default", result.Drawn[1].StyleId);
        Assert.All(result.Drawn, selection => Assert.True(selection.IsGroupMember));

        using var unknown = await service.SelectAsync([new LayerQuery("owner", "transport", "not-published")],
            ServiceType.WMS, new RecordingPermission(), "trace");
        Assert.True(unknown.IsSuccess, unknown.Message);
        Assert.Equal("roads-day", unknown.Drawn[0].StyleId);
        Assert.Equal("landuse-default", unknown.Drawn[1].StyleId);

        using var blank = await service.SelectAsync([new LayerQuery("owner", "transport", "")],
            ServiceType.WMS, new RecordingPermission(), "trace");
        Assert.True(blank.IsSuccess, blank.Message);
        Assert.Equal("roads-day", blank.Drawn[0].StyleId);
    }

    /// <summary>直接请求未知、未发布或不适用于数据形态的样式必须失败，空样式使用默认。</summary>
    [Fact]
    public async Task DirectUnknownOrInapplicableStyleFails()
    {
        var roads = CreateLayer("roads", [ServiceType.WMS], ["roads-day"]);
        var rasterOnly = CreateLayer("raster", [ServiceType.WMS], ["raster-default"], rasterStyle: true);
        var vectorOnly = CreateLayer("vector", [ServiceType.WMS], ["vector-default"]);
        var service = CreateService(("roads", roads), ("raster", rasterOnly), ("vector", vectorOnly));

        using var unknown = await service.SelectAsync([new LayerQuery(null, "roads", "night")],
            ServiceType.WMS, new RecordingPermission(), "trace");
        Assert.Equal("StyleNotDefined", unknown.Code);
        Assert.Empty(unknown.Layers);

        using var inapplicable = await service.SelectAsync([new LayerQuery(null, "vector", "raster-default")],
            ServiceType.WMS, new RecordingPermission(), "trace");
        Assert.Equal("StyleNotDefined", inapplicable.Code);

        using var blank = await service.SelectAsync([new LayerQuery(null, "roads", null)],
            ServiceType.WMS, new RecordingPermission(), "trace");
        Assert.True(blank.IsSuccess, blank.Message);
        Assert.Equal("roads-day", blank.Drawn[0].StyleId);
    }

    /// <summary>组内重复成员只绘制首次出现项，但后续项仍完成样式与权限校验。</summary>
    [Fact]
    public async Task DuplicateMemberInsideGroupIsValidatedButNotDrawn()
    {
        var roads = CreateLayer("roads", [ServiceType.WMS], ["roads-day", "roads-night"]);
        var group = CreateGroup("twice", [roads, roads], [ServiceType.WMS]);
        var service = CreateServiceWithGroup([("roads", roads)], group);
        var permission = new RecordingPermission();

        using var result = await service.SelectAsync([new LayerQuery("owner", "twice", "roads-night", ValidFilter)],
            ServiceType.WMS, permission, "trace");

        Assert.True(result.IsSuccess, result.Message);
        Assert.Equal(2, result.ExpandedCount);
        Assert.Equal(1, result.DrawnCount);
        Assert.Equal("roads-night", result.Drawn[0].StyleId);
        Assert.True(result.Expanded[1].IsDuplicate);
        Assert.Equal(2, permission.Calls.Count);
    }

    /// <summary>禁用图层或图层组不能被请求，也不进入能力文档。</summary>
    [Fact]
    public async Task DisabledTargetIsNotPublished()
    {
        var disabledLayer = CreateLayer("disabled", [ServiceType.WMS], ["default"]);
        disabledLayer.Enabled = false;
        var disabledGroup = CreateGroup("disabled-group", [CreateLayer("normal", [ServiceType.WMS], ["default"])],
            [ServiceType.WMS]);
        disabledGroup.Enabled = false;
        var service = CreateServiceWithGroup([("disabled", disabledLayer)], disabledGroup);

        using var layer = await service.SelectAsync([new LayerQuery(null, "disabled", null)],
            ServiceType.WMS, new RecordingPermission(), "trace");
        Assert.Equal("LayerNotDefined", layer.Code);

        using var group = await service.SelectAsync([new LayerQuery("owner", "disabled-group", null)],
            ServiceType.WMS, new RecordingPermission(), "trace");
        Assert.Equal("LayerNotDefined", group.Code);

        var targets = await service.GetPublishedTargetsAsync(ServiceType.WMS, "trace");
        Assert.DoesNotContain(targets, target => target.Name == "disabled");
        Assert.DoesNotContain(targets, target => target.Name == "disabled-group");
    }

    /// <summary>显式服务白名单限制目标与每个成员；空声明保持旧配置的开放语义。</summary>
    [Fact]
    public async Task ServiceWhitelistRestrictsExplicitDeclarationsOnly()
    {
        var wmtsOnly = CreateLayer("wmts-only", [ServiceType.WMTS], ["default"]);
        var unrestricted = CreateLayer("legacy", [], ["default"]);
        var mixed = CreateGroup("mixed", [wmtsOnly], [ServiceType.WMS]);
        var legacyGroup = CreateGroup("legacy-group", [unrestricted], []);
        var service = CreateServiceWithGroup([("wmts-only", wmtsOnly), ("legacy", unrestricted)], mixed,
            legacyGroup);

        using var direct = await service.SelectAsync([new LayerQuery(null, "wmts-only", null)],
            ServiceType.WMS, new RecordingPermission(), "trace");
        Assert.Equal("LayerNotDefined", direct.Code);

        using var group = await service.SelectAsync([new LayerQuery("owner", "mixed", null)],
            ServiceType.WMS, new RecordingPermission(), "trace");
        Assert.Equal("LayerNotDefined", group.Code);

        using var open = await service.SelectAsync([new LayerQuery(null, "legacy", null)],
            ServiceType.WMTS, new RecordingPermission(), "trace");
        Assert.True(open.IsSuccess, open.Message);

        using var legacy = await service.SelectAsync([new LayerQuery("owner", "legacy-group", null)],
            ServiceType.WMS, new RecordingPermission(), "trace");
        Assert.True(legacy.IsSuccess, legacy.Message);
    }

    /// <summary>拒绝同名图层中较晚出现的未授权项，且不返回该图层或配置细节。</summary>
    [Fact]
    public async Task UnauthorizedLaterDuplicateFailsWithoutLeakingLayer()
    {
        var roads = CreateLayer("roads", [ServiceType.WMS], ["roads-day"]);
        var service = CreateService(("roads", roads));
        var permission = new RecordingPermission
        {
            Decide = (_, call) => call == 1
        };

        using var result = await service.SelectAsync(
        [
            new LayerQuery(null, "roads", null),
            new LayerQuery(null, "roads", null)
        ], ServiceType.WMS, permission, "trace");

        Assert.Equal("LayerNotDefined", result.Code);
        Assert.Equal("The requested layer is not published.", result.Message);
        Assert.Empty(result.Layers);
        Assert.DoesNotContain("roads", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, permission.Calls.Count);
    }

    /// <summary>
    /// 未授权目标必须与不存在目标返回完全相同的协议错误：已存在/不存在图层、
    /// 已发布/未发布样式和非法过滤都不得暴露样式、过滤或成员存在性。
    /// </summary>
    [Fact]
    public async Task UnauthorizedTargetResponsesAreIndistinguishableFromMissingTargets()
    {
        var secret = CreateLayer("secret", [ServiceType.WMS], ["secret-day", "secret-night"]);
        var wmtsOnly = CreateLayer("wmts-only", [ServiceType.WMTS], ["wmts-default"]);
        var service = CreateService(("secret", secret), ("wmts-only", wmtsOnly));
        var deny = new RecordingPermission { Decide = (_, _) => false };
        var allow = new RecordingPermission();

        using var existingDenied = await service.SelectAsync(
            [new LayerQuery(null, "secret", "secret-night")], ServiceType.WMS, deny, "trace");
        using var missingDenied = await service.SelectAsync(
            [new LayerQuery(null, "missing", "secret-night")], ServiceType.WMS, deny, "trace");
        using var unpublishedStyleDenied = await service.SelectAsync(
            [new LayerQuery(null, "secret", "not-published")], ServiceType.WMS, deny, "trace");
        using var invalidFilterDenied = await service.SelectAsync(
            [new LayerQuery(null, "secret", "secret-night", """{"field":"id OR true","operator":"Equal","value":1}""")],
            ServiceType.WMS, deny, "trace");
        using var missingStyleDenied = await service.SelectAsync(
            [new LayerQuery(null, "missing", "not-published")], ServiceType.WMS, deny, "trace");
        using var notPublishedDenied = await service.SelectAsync(
            [new LayerQuery(null, "wmts-only", "wmts-default")], ServiceType.WMS, deny, "trace");

        var expected = (existingDenied.Code, existingDenied.Message);
        Assert.Equal(("LayerNotDefined", "The requested layer is not published."), expected);
        foreach (var result in new[]
                 {
                     missingDenied, unpublishedStyleDenied, invalidFilterDenied, missingStyleDenied,
                     notPublishedDenied
                 })
        {
            Assert.Equal(expected, (result.Code, result.Message));
            Assert.Empty(result.Layers);
            Assert.DoesNotContain("secret", result.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("secret-night", result.Message, StringComparison.OrdinalIgnoreCase);
        }

        // 授权用户仍能得到真实的样式/过滤错误，说明错误差异只由授权结果消除。
        using var authorizedStyle = await service.SelectAsync(
            [new LayerQuery(null, "secret", "not-published")], ServiceType.WMS, allow, "trace");
        Assert.Equal("StyleNotDefined", authorizedStyle.Code);
        using var authorizedFilter = await service.SelectAsync(
            [new LayerQuery(null, "secret", "secret-night", """{"field":"id OR true","operator":"Equal","value":1}""")],
            ServiceType.WMS, allow, "trace");
        Assert.Equal("FilterDefinedError", authorizedFilter.Code);
    }

    /// <summary>未授权组成员与不存在的组同样不可区分，且不会返回成员名或样式细节。</summary>
    [Fact]
    public async Task UnauthorizedGroupMembersAreIndistinguishableFromMissingGroups()
    {
        var secret = CreateLayer("secret", [ServiceType.WMS], ["secret-night"]);
        var group = CreateGroup("transport", [secret], [ServiceType.WMS]);
        var service = CreateServiceWithGroup([("secret", secret)], group);
        var deny = new RecordingPermission { Decide = (_, _) => false };

        using var existingDenied = await service.SelectAsync(
            [new LayerQuery("owner", "transport", "secret-night")], ServiceType.WMS, deny, "trace");
        using var missingDenied = await service.SelectAsync(
            [new LayerQuery("owner", "missing", "secret-night")], ServiceType.WMS, deny, "trace");
        using var invalidStyleDenied = await service.SelectAsync(
            [new LayerQuery("owner", "transport", "not-published")], ServiceType.WMS, deny, "trace");
        using var invalidFilterDenied = await service.SelectAsync(
            [new LayerQuery("owner", "transport", "secret-night",
                """{"field":"id OR true","operator":"Equal","value":1}""")],
            ServiceType.WMS, deny, "trace");

        var expected = ("LayerNotDefined", "The requested layer is not published.");
        Assert.Equal(expected, (existingDenied.Code, existingDenied.Message));
        Assert.Equal(expected, (missingDenied.Code, missingDenied.Message));
        Assert.Equal(expected, (invalidStyleDenied.Code, invalidStyleDenied.Message));
        Assert.Equal(expected, (invalidFilterDenied.Code, invalidFilterDenied.Message));
        Assert.All(new[] { existingDenied, missingDenied, invalidStyleDenied, invalidFilterDenied },
            result => Assert.Empty(result.Layers));
    }

    /// <summary>兼容入口必须使用调用方提供的真实权限服务，不能再无条件放行。</summary>
    [Fact]
    public async Task CompatibilityQueryUsesSuppliedPermissionService()
    {
        var roads = CreateLayer("roads", [ServiceType.WMS], ["default"]);
        var service = CreateService(("roads", roads));
        var deny = new RecordingPermission { Decide = (_, _) => false };

        var result = await service.GetLayersAsync([new LayerQuery(null, "roads", null)], deny, "trace");

        Assert.Empty(result.Layers);
        Assert.Single(deny.Calls);
        Assert.Equal("roads", deny.Calls[0].Resource);
    }

    /// <summary>能力文档目标枚举遵循同一服务白名单，并排除成员不完整的图层组。</summary>
    [Fact]
    public async Task CapabilityTargetsUsePublishedServicesOnly()
    {
        var wms = CreateLayer("wms", [ServiceType.WMS], ["default"]);
        var wmts = CreateLayer("wmts", [ServiceType.WMTS], ["default"]);
        var partial = CreateGroup("partial", [wms, wmts], [ServiceType.WMS]);
        var complete = CreateGroup("complete", [wms], [ServiceType.WMS]);
        var service = CreateServiceWithGroup([("wms", wms), ("wmts", wmts)], complete, partial);

        var targets = await service.GetPublishedTargetsAsync(ServiceType.WMS, "trace");

        Assert.Contains(targets, target => target.Name == "wms");
        Assert.DoesNotContain(targets, target => target.Name == "wmts");
        Assert.Contains(targets, target => target.Name == "complete");
        Assert.DoesNotContain(targets, target => target.Name == "partial");
        var completeTarget = Assert.Single(targets, target => target.Name == "complete");
        Assert.Single(completeTarget.Members);
    }

    /// <summary>固定 DefinitionFilter 不被请求过滤覆盖，非法请求过滤在查询和授权前失败。</summary>
    [Fact]
    public async Task RequestFilterIsValidatedAndFixedFilterIsPreserved()
    {
        var roads = CreateLayer("roads", [ServiceType.WMS], ["roads-day"]);
        var source = Assert.IsType<PostgreSource>(roads.Source);
        source.Where = "status = 'active'";
        var service = CreateService(("roads", roads));

        using var valid = await service.SelectAsync([new LayerQuery(null, "roads", null, ValidFilter)],
            ServiceType.WMS, new RecordingPermission(), "trace");
        Assert.True(valid.IsSuccess, valid.Message);
        var selected = Assert.IsType<PostgreSource>(valid.Layers[0].Source);
        Assert.Equal("status = 'active'", selected.Where);
        Assert.Equal(ValidFilter, valid.Drawn[0].Filter);

        using var invalid = await service.SelectAsync(
            [new LayerQuery(null, "roads", null, """{"field":"id OR true","operator":"Equal","value":1}""")],
            ServiceType.WMS, new RecordingPermission(), "trace");
        Assert.Equal("FilterDefinedError", invalid.Code);
        Assert.Empty(invalid.Layers);
    }

    /// <summary>组配置首项位于上层：展开列表交给 Map 后按倒序读取/绘制。</summary>
    [Fact]
    public async Task GroupFirstMemberIsDrawnLast()
    {
        var records = new List<string>();
        var roads = CreateLayer("roads", [ServiceType.WMS], ["default"], recording: records);
        var land = CreateLayer("landuse", [ServiceType.WMS], ["default"], recording: records);
        var group = CreateGroup("transport", [roads, land], [ServiceType.WMS]);
        var service = CreateServiceWithGroup([("roads", roads), ("landuse", land)], group);

        using var selection = await service.SelectAsync([new LayerQuery("owner", "transport", null)],
            ServiceType.WMS, new RecordingPermission(), "trace");
        Assert.True(selection.IsSuccess, selection.Message);

        var map = new Map();
        await map.SetId("trace").SetSrid(4326).SetZoom(new Zoom(1, ZoomUnits.Matrix))
            .SetGraphicsContextFactory(new EmptyGraphicsProvider())
            .AddLayers(selection.Layers);
        await using var image = await map.GetImageAsync(
            new Viewport { Extent = new Envelope(-10, 10, -10, 10), Width = 64, Height = 64 }, "image/png");

        Assert.Equal(["landuse", "roads"], records);
    }

    /// <summary>并发请求使用独立副本，不改变共享 Layer 的样式或过滤状态。</summary>
    [Fact]
    public async Task ConcurrentRequestsDoNotMutateSharedLayer()
    {
        var roads = CreateLayer("roads", [ServiceType.WMS], ["roads-day", "roads-night"]);
        var service = CreateService(("roads", roads));

        var tasks = Enumerable.Range(0, 40).Select(async i =>
        {
            var style = i % 2 == 0 ? "roads-day" : "roads-night";
            using var result = await service.SelectAsync(
                [new LayerQuery(null, "roads", style, i % 2 == 0 ? null : ValidFilter)],
                ServiceType.WMS, new RecordingPermission(), "trace");
            Assert.True(result.IsSuccess, result.Message);
            Assert.Equal(style, result.Drawn[0].StyleId);
            Assert.Equal(i % 2 == 0 ? null : ValidFilter, result.Drawn[0].Layer.Filter);
        });
        await Task.WhenAll(tasks);

        Assert.Null(roads.Filter);
        Assert.Null(roads.RequestStyleSheet);
        Assert.Equal("roads-day", roads.DefaultStyleSheetId);
        Assert.Empty(roads.DefaultStyleSheet.Rules.SelectMany(x => x.Styles));
    }

    /// <summary>固定过滤与请求过滤在 SQL 层以 AND 组合，请求值仍走参数占位符。</summary>
    [Fact]
    public void FixedAndRequestFiltersCombineWithAnd()
    {
        var source = new PostgreSource("Host=localhost;Database=test;Username=test")
        {
            Table = "roads",
            Geometry = "geom",
            Srid = 4326,
            Where = "status = 'active'"
        };

        var parameters = new Dictionary<string, object>();
        var sql = source.GetRequestSql(ValidFilter, parameters);

        Assert.True(sql.Contains("status = @filter0"), sql);
        Assert.Contains("height > @filter1", sql);
        Assert.Equal(2, parameters.Count);
        Assert.DoesNotContain("10", sql);
    }

    /// <summary>GetMap 与 GetFeatureInfo 使用相同的请求过滤，且查询实际传入过滤。</summary>
    [Fact]
    public async Task GetFeatureInfoAndGetMapPassTheSameWinningFilter()
    {
        var source = new RecordingDatabaseSource("roads") { Srid = 4326, Table = "roads" };
        var layer = new Layer(null, [ServiceType.WMS], "roads", source, [])
        {
            Envelope = new Envelope(-180, 180, -90, 90),
            Buffers = []
        };
        layer.ConfigureStyles([new StyleSheet([], "roads-default")], "roads-default");
        var service = CreateService(("roads", layer));
        var wms = new WmsService(new RecordingPermission(), new EmptyGraphicsProvider(), new EmptyHttpClientFactory(),
            service);

        using var map = await wms.GetMapAsync("roads", "", "EPSG:4326", "-10,-10,10,10", 64, 64, "image/png",
            false, null, 0, null, ValidFilter, new Dictionary<string, object>());
        Assert.True(map.Code == null, map.Message);

        var info = await wms.GetFeatureInfoAsync("roads", "EPSG:4326", "-10,-10,10,10", 64, 64,
            "application/json", 1, 32, 32, new Dictionary<string, object>(), "", ValidFilter);
        Assert.Null(info.Code);

        Assert.Equal(2, source.Filters.Count);
        Assert.All(source.Filters, filter => Assert.Equal(ValidFilter, filter));
    }

    private static LayerQueryService CreateService(params (string Name, Layer Layer)[] layers)
        => CreateServiceWithGroup(layers, null, null);

    private static LayerQueryService CreateServiceWithGroup((string Name, Layer Layer)[] layers, LayerGroup group = null,
        LayerGroup secondGroup = null)
    {
        var dictionary = layers.ToDictionary(x => x.Name, x => x.Layer, StringComparer.Ordinal);
        var groups = new Dictionary<string, LayerGroup>(StringComparer.Ordinal);
        if (group != null) groups.Add(group.Name, group);
        if (secondGroup != null) groups.Add(secondGroup.Name, secondGroup);
        return new LayerQueryService(new GroupStore(groups), new LayerStore(dictionary));
    }

    private static Layer CreateLayer(string name, ServiceType[] services, string[] styles,
        bool rasterStyle = false, List<string> recording = null)
    {
        ISource source = recording == null
            ? new PostgreSource("Host=localhost;Database=test;Username=test") { Srid = 4326 }
            : new RecordingVectorSource(name, recording) { Srid = 4326 };
        var rules = rasterStyle
            ? new List<StyleGroup> { new() { Styles = [new RasterStyle()] } }
            : [];
        var layer = new Layer(null, services.ToHashSet(), name, source, rules)
        {
            Envelope = new Envelope(-180, 180, -90, 90),
            Buffers = []
        };
        var defaultId = styles[0];
        var sheets = styles.Select(id => new StyleSheet(
            rasterStyle ? [new StyleGroup { Styles = [new RasterStyle()] }] : [], id)).ToList();
        layer.ConfigureStyles(sheets, defaultId);
        return layer;
    }

    private static LayerGroup CreateGroup(string name, Layer[] layers, ServiceType[] services)
        => new()
        {
            Name = name,
            ResourceGroup = new ResourceGroup { Id = "owner", Name = "owner" },
            Services = services.ToHashSet(),
            Layers = layers.ToList()
        };

    private sealed class RecordingPermission : IPermissionService
    {
        private readonly object _gate = new();

        public List<(string Action, string Resource)> Calls { get; } = [];

        public Func<string, int, bool> Decide { get; set; }

        public ValueTask<bool> EnforceAsync(string action, string resource, PolicyEffect policyEffect)
        {
            lock (_gate)
            {
                Calls.Add((action, resource));
                return ValueTask.FromResult(Decide?.Invoke(resource, Calls.Count) ?? true);
            }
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

    private sealed class GroupStore(Dictionary<string, LayerGroup> groups) : ILayerGroupStore
    {
        public Task RefreshAsync(List<JObject> configurations) => Task.CompletedTask;

        public ValueTask<LayerGroup> FindAsync(string resourceGroup, string layerGroupName)
        {
            if (string.IsNullOrEmpty(resourceGroup) ||
                !groups.TryGetValue(layerGroupName, out var group) ||
                group.ResourceGroup?.Name != resourceGroup)
            {
                return ValueTask.FromResult<LayerGroup>(null);
            }

            return ValueTask.FromResult(group.Clone());
        }

        public ValueTask<LayerGroup> FindAsync(string layerGroupName)
            => ValueTask.FromResult(groups.TryGetValue(layerGroupName, out var group) ? group.Clone() : null);

        public ValueTask<List<LayerGroup>> GetAllAsync()
            => ValueTask.FromResult(groups.Values.Select(x => x.Clone()).ToList());

        public ValueTask<List<LayerGroup>> GetListAsync(string resourceGroup)
            => ValueTask.FromResult(groups.Values
                .Where(x => x.ResourceGroup?.Name == resourceGroup)
                .Select(x => x.Clone()).ToList());
    }

    private sealed class RecordingVectorSource(string name, List<string> records) : VectorSourceBase
    {
        public override Envelope Envelope => new(-180, 180, -90, 90);

        public override async IAsyncEnumerable<Feature> GetFeaturesAsync(Envelope extent, string filter,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            records.Add(name);
            await Task.CompletedTask;
            yield break;
        }

        public override ISource Clone() => new RecordingVectorSource(name, records)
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

    private sealed class RecordingDatabaseSource(string name) : SpatialDatabaseSource("Host=localhost"),
        IRequestFilterValidator
    {
        public List<string> Filters { get; } = [];

        public RecordingDatabaseSource(string name, List<string> filters) : this(name)
        {
            Filters = filters;
            Srid = 4326;
            Table = name;
        }

        public override Envelope Envelope => new(-180, 180, -90, 90);

        public void ValidateRequestFilter(string filter)
        {
            var token = JObject.Parse(filter);
            if (token["field"]?.Value<string>()?.Contains("bad", StringComparison.Ordinal) == true)
            {
                throw new ArgumentException("Invalid request filter.", nameof(filter));
            }
        }

        public override ISource Clone() => new RecordingDatabaseSource(name, Filters)
        {
            Name = Name,
            Srid = Srid,
            CoordinateSystem = CoordinateSystem,
            Table = Table,
            Geometry = Geometry
        };

        public override void Dispose()
        {
        }

        public override async IAsyncEnumerable<Feature> GetFeaturesAsync(Envelope extent, string filter,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Filters.Add(filter);
            await Task.CompletedTask;
            yield break;
        }
    }

    private sealed class EmptyGraphicsProvider : IGraphicsServiceProvider
    {
        public IGraphicsService Create(int width, int height) => new EmptyGraphics();
    }

    private sealed class EmptyGraphics : IGraphicsService
    {
        public string TraceIdentifier { get; set; }
        public int Width => 64;
        public int Height => 64;

        public Stream GetImage(string format, bool bordered = false) => new MemoryStream([1]);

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

    private sealed class EmptyHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }
}
