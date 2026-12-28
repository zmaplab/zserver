using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using ZMap.Infrastructure;
using ZMap.Model;
using ZMap.Runtime;
using ZMap.Style;

namespace ZMap.Engine.Runtime;

/// <summary>
/// 基于 RuntimeSnapshot 执行图层/图层组展开、样式选择、服务白名单和去重。
/// </summary>
public sealed class RuntimeLayerQueryService
{
    private readonly RuntimeSnapshot _snapshot;
    private readonly Func<string, string, CancellationToken, Task<bool>> _authorize;
    private readonly Func<IReadOnlyCollection<string>, CancellationToken, Task<IReadOnlyDictionary<string, bool>>>
        _authorizeBatch;
    private static readonly ILogger Logger = Log.CreateLogger<RuntimeLayerQueryService>();

    /// <summary>创建运行时选择服务。</summary>
    /// <param name="snapshot">固定版本快照。</param>
    /// <param name="authorize">单资源授权回调；为空时按允许处理。</param>
    /// <param name="authorizeBatch">批量授权回调；为空时回退到单资源授权。</param>
    /// <param name="authorizeWithCancellation">带取消信号的单资源授权回调；优先于 <paramref name="authorize"/>。</param>
    public RuntimeLayerQueryService(RuntimeSnapshot snapshot,
        Func<string, string, Task<bool>> authorize = null,
        Func<IReadOnlyCollection<string>, CancellationToken, Task<IReadOnlyDictionary<string, bool>>> authorizeBatch = null,
        Func<string, string, CancellationToken, Task<bool>> authorizeWithCancellation = null)
    {
        _snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
        _authorize = authorizeWithCancellation ??
                     (authorize == null ? null : (kind, resource, _) => authorize(kind, resource));
        _authorizeBatch = authorizeBatch;
    }

    /// <summary>
    /// 选择并展开请求目标。
    /// </summary>
    /// <param name="targets">原始目标名称，保持请求顺序。</param>
    /// <param name="service">协议服务类型。</param>
    /// <param name="styleId">请求样式标识；可为空。</param>
    /// <param name="filter">请求过滤；可为空。</param>
    /// <param name="cancellationToken">选择与授权取消信号。</param>
    /// <returns>去重后的请求级选择及展开统计。</returns>
    public Task<RuntimeLayerSelectionResult> SelectAsync(
        IEnumerable<string> targets,
        ServiceType service,
        string styleId = null,
        string filter = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(targets);
        return SelectTargetsAsync(targets.Select(target => new RuntimeLayerTarget(target, styleId, filter)).ToList(),
            service, cancellationToken: cancellationToken);
    }

    /// <summary>按协议发布规则和能力坐标系约束获取可公布且已授权的图层与图层组。</summary>
    /// <param name="service">协议服务类型。</param>
    /// <param name="supportsSrid">可选的坐标系支持检查；图层或图层组公共坐标系不支持时排除。</param>
    /// <param name="cancellationToken">授权取消信号。</param>
    /// <returns>已发布的图层和图层组，顺序与快照配置一致。</returns>
    public async Task<RuntimePublishedTargets> GetPublishedTargetsAsync(ServiceType service,
        Func<int, bool> supportsSrid = null, CancellationToken cancellationToken = default)
    {
        // 能力文档必须保证目标无需指定样式即可请求，因此在启用/服务白名单/授权之外还检查默认样式适用性；
        // supportsSrid 用于 WMTS 网格支持检查，WMS 不传入该约束。
        cancellationToken.ThrowIfCancellationRequested();
        var candidateLayers = new List<RuntimeLayer>();
        foreach (var layer in _snapshot.Layers.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsLayerPublishedForService(layer, service) || !layer.DefaultStyleApplicable)
            {
                continue;
            }

            if (supportsSrid != null && (layer.SourceBinding.Info.Srid is not { } srid || !supportsSrid(srid)))
            {
                continue;
            }

            candidateLayers.Add(layer);
        }

        var candidateGroups = new List<RuntimeLayerGroup>();
        foreach (var group in _snapshot.Groups.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsPublishedGroup(group, service) ||
                _snapshot.Layers.Values.Any(layer =>
                    string.Equals(layer.Name, group.RequestName, StringComparison.Ordinal)))
            {
                continue;
            }

            var commonSrid = group.Layers[0].SourceBinding.Info.Srid;
            if (!commonSrid.HasValue || supportsSrid != null && !supportsSrid(commonSrid.Value))
            {
                continue;
            }

            var compatible = true;
            foreach (var member in group.Layers)
            {
                if (!IsLayerPublishedForService(member, service) || !member.DefaultStyleApplicable ||
                    member.SourceBinding.Info.Srid != commonSrid)
                {
                    compatible = false;
                    break;
                }
            }
            if (compatible)
            {
                candidateGroups.Add(group);
            }
        }

        if (_authorizeBatch != null)
        {
            var resources = new List<string>();
            var resourceSet = new HashSet<string>(StringComparer.Ordinal);
            foreach (var layer in candidateLayers)
            {
                RuntimeAuthorization.AddLayerResources(layer, resources, resourceSet);
            }
            foreach (var group in candidateGroups)
            {
                RuntimeAuthorization.AddGroupResources(group, resources, resourceSet);
                foreach (var member in group.Layers)
                {
                    RuntimeAuthorization.AddLayerResources(member, resources, resourceSet);
                }
            }

            var decisions = await AuthorizeBatchAsync(resources, cancellationToken);
            var publishedLayers = candidateLayers
                .Where(layer => RuntimeAuthorization.IsLayerAuthorized(layer, decisions)).ToList();
            var publishedGroups = candidateGroups
                .Where(group => RuntimeAuthorization.IsGroupAuthorized(group, decisions) &&
                                group.Layers.All(member => RuntimeAuthorization.IsLayerAuthorized(member, decisions)))
                .ToList();
            return new RuntimePublishedTargets(publishedLayers.ToImmutableArray(),
                publishedGroups.ToImmutableArray());
        }

        // 兼容仅提供单资源授权回调的调用方，保留逐级短路行为。
        var layers = new List<RuntimeLayer>();
        foreach (var layer in candidateLayers)
        {
            if (await RuntimeAuthorization.AuthorizeLayerAsync(layer, IsAuthorizedAsync, cancellationToken))
            {
                layers.Add(layer);
            }
        }

        var groups = new List<RuntimeLayerGroup>();
        foreach (var group in candidateGroups)
        {
            if (!await RuntimeAuthorization.AuthorizeGroupAsync(group, IsAuthorizedAsync, cancellationToken))
            {
                continue;
            }

            var authorized = true;
            foreach (var member in group.Layers)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (await RuntimeAuthorization.AuthorizeLayerAsync(member, IsAuthorizedAsync, cancellationToken))
                {
                    continue;
                }

                authorized = false;
                break;
            }
            if (authorized)
            {
                groups.Add(group);
            }
        }

        return new RuntimePublishedTargets(layers.ToImmutableArray(), groups.ToImmutableArray());
    }

    private async Task<IReadOnlyDictionary<string, bool>> AuthorizeBatchAsync(
        IReadOnlyCollection<string> resources, CancellationToken cancellationToken)
    {
        if (resources.Count == 0)
        {
            return ImmutableDictionary<string, bool>.Empty;
        }

        try
        {
            return await _authorizeBatch(resources, cancellationToken) ??
                   ImmutableDictionary<string, bool>.Empty;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            Logger.LogWarning("权限检查失败：{ExceptionType}", exception.GetType().Name);
            return ImmutableDictionary<string, bool>.Empty;
        }
    }

    /// <summary>
    /// 批量解析并授权全部请求目标，然后按目标绑定样式和过滤。
    /// 批量授权回调存在时先展开全部目标并去重收集资源，再执行一次批量授权；
    /// 仅提供单资源回调时保留逐级短路兼容路径。
    /// </summary>
    /// <param name="targets">按原请求顺序排列的目标、样式和过滤。</param>
    /// <param name="service">协议服务类型。</param>
    /// <param name="queryableLayersOnly">为 true 时拒绝图层组和不可查询的图层。</param>
    /// <param name="cancellationToken">选择与授权取消信号。</param>
    /// <returns>按请求顺序展开并去重的图层选择。</returns>
    /// <exception cref="ArgumentNullException">目标集合为 null。</exception>
    /// <exception cref="RuntimeSelectionException">目标不存在、未授权或样式/过滤不合法。</exception>
    public async Task<RuntimeLayerSelectionResult> SelectTargetsAsync(
        IReadOnlyList<RuntimeLayerTarget> targets, ServiceType service,
        bool queryableLayersOnly = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(targets);
        cancellationToken.ThrowIfCancellationRequested();
        var planned = PlanTargets(targets, service, cancellationToken, out var expanded);
        if (_authorizeBatch != null)
        {
            var resources = new List<string>();
            var seenResources = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in planned)
            {
                CollectAuthorizationResources(item, resources, seenResources);
            }

            var decisions = await AuthorizeBatchAsync(resources, cancellationToken);
            foreach (var item in planned)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsPlannedTargetAuthorized(item, decisions))
                {
                    throw NotDefined();
                }
            }
        }
        else
        {
            foreach (var item in planned)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await AuthorizePlannedTargetSingleAsync(item, cancellationToken);
            }
        }

        var pending = new List<(RuntimeLayer Layer, int Index, bool StrictStyle, string StyleId, string Filter,
            VisibleLimit? GroupVisibleLimit)>();
        var containsGroup = false;
        foreach (var item in planned)
        {
            if (item.Group == null)
            {
                pending.Add((item.Layer, item.TargetIndex, true, item.Request.StyleId, item.Request.Filter, null));
                continue;
            }

            containsGroup = true;
            foreach (var member in item.Group.Layers)
            {
                pending.Add((member, item.TargetIndex, false, item.Request.StyleId, item.Request.Filter,
                    item.Group.VisibleLimit));
            }
        }

        // 所有目标和组成员均完成权限检查后再处理样式，避免泄露未授权成员的信息。
        if (queryableLayersOnly && (containsGroup || pending.Any(item => !item.Layer.Queryable)))
            throw new RuntimeSelectionException("LayerNotQueryable", "The requested target is not queryable.");
        var selections = new List<RuntimeLayerSelection>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (layer, index, strictStyle, styleId, filter, groupVisibleLimit) in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!string.IsNullOrWhiteSpace(filter))
            {
                if (!layer.SourceBinding.Provider.SupportsRequestFilter)
                    throw new RuntimeSelectionException("FilterDefinedError", "The requested filter is not supported.");
                try
                {
                    layer.SourceBinding.Provider.ValidateRequestFilter(
                        filter,
                        layer.SourceBinding.Info,
                        layer.DataBinding.Fields.IsDefaultOrEmpty
                            ? null
                            : layer.DataBinding.Fields.ToHashSet(StringComparer.Ordinal));
                }
                catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
                {
                    throw new RuntimeSelectionException("FilterDefinedError", "The requested filter is invalid.");
                }
            }

            var style = layer.FindStyle(styleId);
            if (!string.IsNullOrWhiteSpace(styleId) && style == null && strictStyle)
                throw new RuntimeSelectionException("StyleNotDefined", "The requested style is not published.");
            style ??= layer.DefaultStyleSheet;
            if (!RuntimeStyleCompatibility.IsApplicable(layer, style))
                throw new RuntimeSelectionException("StyleNotDefined", "The requested style is not applicable.");
            if (seen.Add(layer.Name))
                selections.Add(new RuntimeLayerSelection(layer, style, filter, index, groupVisibleLimit));
        }

        return new RuntimeLayerSelectionResult(selections.ToImmutableArray(), expanded, selections.Count);
    }

    private List<PlannedTarget> PlanTargets(IReadOnlyList<RuntimeLayerTarget> targets, ServiceType service,
        CancellationToken cancellationToken, out int expanded)
    {
        var planned = new List<PlannedTarget>();
        var targetIndex = 0;
        expanded = 0;
        foreach (var request in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var target = request?.Name;
            if (string.IsNullOrWhiteSpace(target))
            {
                throw NotDefined();
            }

            if (_snapshot.Layers.TryGetValue(target, out var layer))
            {
                if (!IsLayerPublishedForService(layer, service))
                {
                    throw NotDefined();
                }

                planned.Add(new PlannedTarget(request, targetIndex++, layer, null));
                expanded++;
                continue;
            }

            var group = _snapshot.Groups.Values.FirstOrDefault(x =>
                string.Equals(x.RequestName, target, StringComparison.Ordinal));
            if (group == null)
            {
                layer = _snapshot.Layers.Values.FirstOrDefault(x =>
                    string.Equals(x.RequestName, target, StringComparison.Ordinal));
                if (layer != null)
                {
                    if (!IsLayerPublishedForService(layer, service))
                    {
                        throw NotDefined();
                    }

                    planned.Add(new PlannedTarget(request, targetIndex++, layer, null));
                    expanded++;
                    continue;
                }
            }

            if (!IsGroupPublishedForService(group, service))
            {
                throw NotDefined();
            }

            planned.Add(new PlannedTarget(request, targetIndex++, null, group));
            if (!group.Layers.IsDefaultOrEmpty)
            {
                expanded += group.Layers.Length;
                foreach (var member in group.Layers)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!IsLayerPublishedForService(member, service))
                    {
                        throw NotDefined();
                    }
                }
            }
        }

        return planned;
    }

    private static void CollectAuthorizationResources(PlannedTarget target, ICollection<string> resources,
        ISet<string> seen)
    {
        if (target.Group == null)
        {
            RuntimeAuthorization.AddLayerResources(target.Layer, resources, seen);
            return;
        }

        RuntimeAuthorization.AddGroupResources(target.Group, resources, seen);
        if (!target.Group.Layers.IsDefaultOrEmpty)
        {
            foreach (var member in target.Group.Layers)
            {
                RuntimeAuthorization.AddLayerResources(member, resources, seen);
            }
        }
    }

    private static bool IsPlannedTargetAuthorized(PlannedTarget target,
        IReadOnlyDictionary<string, bool> decisions)
    {
        if (target.Group == null)
        {
            return RuntimeAuthorization.IsLayerAuthorized(target.Layer, decisions);
        }

        if (!RuntimeAuthorization.IsGroupAuthorized(target.Group, decisions) ||
            target.Group.Layers.IsDefaultOrEmpty)
        {
            return false;
        }

        foreach (var member in target.Group.Layers)
        {
            if (!RuntimeAuthorization.IsLayerAuthorized(member, decisions))
            {
                return false;
            }
        }

        return true;
    }

    private async Task AuthorizePlannedTargetSingleAsync(PlannedTarget target,
        CancellationToken cancellationToken)
    {
        if (target.Group == null)
        {
            if (!await RuntimeAuthorization.AuthorizeLayerAsync(target.Layer, IsAuthorizedAsync,
                    cancellationToken))
            {
                throw NotDefined();
            }

            return;
        }

        if (!await RuntimeAuthorization.AuthorizeGroupAsync(target.Group, IsAuthorizedAsync,
                cancellationToken) ||
            target.Group.Layers.IsDefaultOrEmpty)
        {
            throw NotDefined();
        }

        foreach (var member in target.Group.Layers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!await RuntimeAuthorization.AuthorizeLayerAsync(member, IsAuthorizedAsync, cancellationToken))
            {
                throw NotDefined();
            }
        }
    }

    private sealed record PlannedTarget(
        RuntimeLayerTarget Request,
        int TargetIndex,
        RuntimeLayer Layer,
        RuntimeLayerGroup Group);

    private static bool IsLayerPublishedForService(RuntimeLayer layer, ServiceType service) =>
        layer != null && layer.Enabled && layer.IsPublishedFor(service);

    private static bool IsGroupPublishedForService(RuntimeLayerGroup group, ServiceType service) =>
        group != null && group.Enabled && group.IsPublishedFor(service);

    private static bool IsPublishedGroup(RuntimeLayerGroup group, ServiceType service) =>
        IsGroupPublishedForService(group, service) && !group.Layers.IsDefaultOrEmpty;

    private async Task<bool> IsAuthorizedAsync(string kind, string name, CancellationToken cancellationToken)
    {
        if (_authorize == null) return true;
        cancellationToken.ThrowIfCancellationRequested();
        try { return await _authorize(kind, name, cancellationToken); }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception)
        {
            Logger.LogWarning("权限检查失败：{ExceptionType}", exception.GetType().Name);
            return false;
        }
    }

    private static RuntimeSelectionException NotDefined()
    {
        return new RuntimeSelectionException("LayerNotDefined", "The requested layer is not published.");
    }

    // 限定组与图层别名冲突时保留裸图层名，使能力文档中两个目标均可请求。
    internal static string AdvertisedLayerName(RuntimeSnapshot snapshot, RuntimeLayer layer) =>
        snapshot.Groups.Values.Any(group => group.RequestName != layer.Name &&
            string.Equals(group.RequestName, layer.RequestName, StringComparison.Ordinal))
            ? layer.Name
            : layer.RequestName;
}

/// <summary>单个协议目标及其对应的样式和过滤。</summary>
/// <param name="Name">图层或图层组请求名称。</param>
/// <param name="StyleId">样式标识；为空时使用默认样式。</param>
/// <param name="Filter">请求过滤；为空时不追加过滤。</param>
public sealed record RuntimeLayerTarget(string Name, string StyleId, string Filter);

/// <summary>运行时目标解析失败；消息不得包含未授权资源的标识。</summary>
public sealed class RuntimeSelectionException : InvalidOperationException
{
    /// <summary>创建可映射到协议响应的目标选择错误。</summary>
    /// <param name="code">协议错误代码。</param>
    /// <param name="message">不含资源身份的公开说明。</param>
    public RuntimeSelectionException(string code, string message) : base(message) => Code = code;

    /// <summary>协议错误代码。</summary>
    public string Code { get; }
}

/// <summary>单个请求目标对应的运行时图层选择。</summary>
/// <param name="Layer">待绘制图层。</param>
/// <param name="StyleSheet">本次请求使用的已发布样式。</param>
/// <param name="RequestFilter">请求附加过滤；可为空。</param>
/// <param name="TargetIndex">原始请求目标下标。</param>
/// <param name="GroupVisibleLimit">组展开时的可见范围；独立图层为 null。</param>
public sealed record RuntimeLayerSelection(
    RuntimeLayer Layer,
    StyleSheet StyleSheet,
    string RequestFilter,
    int TargetIndex,
    VisibleLimit? GroupVisibleLimit = null);

/// <summary>运行时选择结果及展开/绘制统计。</summary>
public sealed record RuntimeLayerSelectionResult(
    ImmutableArray<RuntimeLayerSelection> Selections,
    int ExpandedCount,
    int DrawnCount);

/// <summary>能力文档可公布的已发布且已授权目标。</summary>
/// <param name="Layers">可见图层，按快照顺序排列。</param>
/// <param name="Groups">可见图层组，按快照顺序排列。</param>
public sealed record RuntimePublishedTargets(
    ImmutableArray<RuntimeLayer> Layers,
    ImmutableArray<RuntimeLayerGroup> Groups);
