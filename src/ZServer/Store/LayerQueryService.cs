using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using ZMap;
using ZMap.Infrastructure;
using ZMap.Ogc;
using ZMap.Permission;
using ZMap.Source;
using ZMap.Style;

namespace ZServer.Store;

/// <summary>在固定配置快照内展开协议目标，并生成请求级、已授权的图层选择。</summary>
/// <param name="layerGroupStore">当前快照的图层组存储。</param>
/// <param name="layerStore">当前快照的图层存储。</param>
public sealed class LayerQueryService(
    ILayerGroupStore layerGroupStore,
    ILayerStore layerStore)
    : ILayerQueryService
{
    private const string LayerNotDefinedCode = "LayerNotDefined";
    private const string LayerNotDefinedMessage = "The requested layer is not published.";

    private static readonly Lazy<ILogger> Logger = new(Log.CreateLogger<LayerQueryService>());

    /// <summary>解析原始目标、展开组、校验发布/样式/过滤，并对每个展开成员独立授权。</summary>
    /// <param name="queryList">按原始协议顺序排列的目标。</param>
    /// <param name="service">请求所属协议。</param>
    /// <param name="permissionService">权限服务。</param>
    /// <param name="traceIdentifier">不含凭据的跟踪标识。</param>
    /// <returns>请求级选择结果；失败时 Code/Message 为协议错误。</returns>
    /// <exception cref="ArgumentNullException">目标列表或权限服务为空。</exception>
    public async Task<LayerSelectionResult> SelectAsync(IReadOnlyList<LayerQuery> queryList, ServiceType service,
        IPermissionService permissionService, string traceIdentifier)
    {
        ArgumentNullException.ThrowIfNull(queryList);
        ArgumentNullException.ThrowIfNull(permissionService);

        var pending = new List<PendingSelection>();
        var owned = new List<Layer>();
        var success = false;
        try
        {
            // 第一阶段只解析目标、成员与发布服务，并完成授权判定。此阶段绝不校验样式或过滤，
            // 因此未授权目标不会因 StyleNotDefined/FilterDefinedError 暴露存在性或已发布样式。
            for (var i = 0; i < queryList.Count; i++)
            {
                var query = queryList[i] ?? throw new ArgumentException("Layer target cannot be null.", nameof(queryList));
                var target = string.IsNullOrEmpty(query.ResourceGroup)
                    ? query.Layer
                    : $"{query.ResourceGroup}:{query.Layer}";
                if (string.IsNullOrWhiteSpace(query.Layer))
                {
                    Logger.Value.LogWarning("[{TraceIdentifier}] 请求目标为空", traceIdentifier);
                    return LayerSelectionResult.Failure(LayerNotDefinedCode, LayerNotDefinedMessage);
                }

                LayerGroup layerGroup = null;
                Layer directLayer = null;
                if (!string.IsNullOrEmpty(query.ResourceGroup))
                {
                    layerGroup = await layerGroupStore.FindAsync(query.ResourceGroup, query.Layer);
                    if (layerGroup == null)
                    {
                        directLayer = await layerStore.FindAsync(query.ResourceGroup, query.Layer);
                    }
                }
                else
                {
                    // 直接图层名称全局唯一，优先按裸名解析；仅无资源组的图层组才能使用裸名回退。
                    directLayer = await layerStore.FindAsync(query.Layer);
                    if (directLayer == null)
                    {
                        var candidateGroup = await layerGroupStore.FindAsync(query.Layer);
                        if (candidateGroup != null)
                        {
                            if (string.IsNullOrEmpty(candidateGroup.ResourceGroup?.Name))
                            {
                                layerGroup = candidateGroup;
                            }
                            else
                            {
                                // 带资源组的组必须使用可请求限定名，释放不使用的副本。
                                DisposeLayers(candidateGroup.Layers ?? []);
                            }
                        }
                    }
                }

                if (layerGroup != null)
                {
                    // 组副本的成员资源全部由本方法拥有，失败时统一释放。
                    if (layerGroup.Layers != null)
                    {
                        foreach (var member in layerGroup.Layers)
                        {
                            if (member != null) owned.Add(member);
                        }
                    }

                    if (!layerGroup.Enabled || !layerGroup.IsPublishedFor(service))
                    {
                        Logger.Value.LogWarning("[{TraceIdentifier}] 图层组 {Target} 未发布服务 {Service}",
                            traceIdentifier, target, service);
                        return LayerSelectionResult.Failure(LayerNotDefinedCode, LayerNotDefinedMessage);
                    }

                    if (layerGroup.Layers == null || layerGroup.Layers.Count == 0)
                    {
                        Logger.Value.LogWarning("[{TraceIdentifier}] 图层组 {Target} 没有成员", traceIdentifier, target);
                        return LayerSelectionResult.Failure(LayerNotDefinedCode, LayerNotDefinedMessage);
                    }

                    foreach (var member in layerGroup.Layers)
                    {
                        if (member == null || !member.Enabled || !member.IsPublishedFor(service))
                        {
                            Logger.Value.LogWarning("[{TraceIdentifier}] 图层组 {Target} 的成员未发布服务 {Service}",
                                traceIdentifier, target, service);
                            return LayerSelectionResult.Failure(LayerNotDefinedCode, LayerNotDefinedMessage);
                        }

                        if (!await IsAuthorizedAsync(member, target, permissionService, traceIdentifier))
                        {
                            return LayerSelectionResult.Failure(LayerNotDefinedCode, LayerNotDefinedMessage);
                        }

                        pending.Add(new PendingSelection(member, i, target, query.Style, query.Filter, true, false));
                    }
                }
                else if (directLayer != null)
                {
                    owned.Add(directLayer);
                    if (!directLayer.Enabled || !directLayer.IsPublishedFor(service))
                    {
                        Logger.Value.LogWarning("[{TraceIdentifier}] 图层 {Target} 未发布服务 {Service}",
                            traceIdentifier, target, service);
                        return LayerSelectionResult.Failure(LayerNotDefinedCode, LayerNotDefinedMessage);
                    }

                    if (!await IsAuthorizedAsync(directLayer, target, permissionService, traceIdentifier))
                    {
                        return LayerSelectionResult.Failure(LayerNotDefinedCode, LayerNotDefinedMessage);
                    }

                    pending.Add(new PendingSelection(directLayer, i, target, query.Style, query.Filter, false, true));
                }
                else
                {
                    Logger.Value.LogWarning("[{TraceIdentifier}] 图层 {Target} 不存在", traceIdentifier, target);
                    return LayerSelectionResult.Failure(LayerNotDefinedCode, LayerNotDefinedMessage);
                }
            }

            // 第二阶段只对已经完成发布与授权判定的目标校验样式和请求过滤。
            var expanded = new List<LayerSelection>(pending.Count);
            var seenNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in pending)
            {
                var duplicate = !seenNames.Add(item.Layer.Name);
                if (!TryBindSelection(item, duplicate, traceIdentifier, out var selection, out var code,
                        out var message))
                {
                    return LayerSelectionResult.Failure(code, message);
                }

                expanded.Add(selection);
            }

            success = true;
            return LayerSelectionResult.Success(expanded);
        }
        finally
        {
            if (!success)
            {
                DisposeLayers(owned);
            }
        }
    }

    private async ValueTask<bool> IsAuthorizedAsync(Layer layer, string target, IPermissionService permissionService,
        string traceIdentifier)
    {
        var resource = string.IsNullOrEmpty(layer.ResourceId) ? layer.Name : layer.ResourceId;
        bool allowed;
        try
        {
            allowed = await permissionService.EnforceAsync("read", resource, PolicyEffect.Allow);
        }
        catch (Exception exception)
        {
            // 权限服务失败时按拒绝处理，不把身份、资源或异常详情返回给客户端。
            Logger.Value.LogWarning("[{TraceIdentifier}] 权限检查失败：{ExceptionType}", traceIdentifier,
                exception.GetType().Name);
            allowed = false;
        }

        if (!allowed)
        {
            // 未授权目标与不存在目标返回完全相同的协议错误，避免枚举图层、成员和已发布样式。
            Logger.Value.LogWarning("[{TraceIdentifier}] 拒绝访问目标 {Target}", traceIdentifier, target);
        }

        return allowed;
    }

    private static void DisposeLayers(IEnumerable<Layer> layers)
    {
        var disposedSources = new HashSet<ISource>(ReferenceEqualityComparer.Instance);
        foreach (var layer in layers)
        {
            if (layer.Source == null || !disposedSources.Add(layer.Source)) continue;
            ResourceDisposal.DisposeSafely(layer.Source);
        }
    }

    /// <summary>枚举当前快照允许指定服务、且成员完整的目标，供能力文档做授权过滤。</summary>
    /// <param name="service">请求所属协议。</param>
    /// <param name="traceIdentifier">不含凭据的请求跟踪标识。</param>
    /// <returns>按图层与图层组配置顺序排列的可发布目标。</returns>
    public async Task<IReadOnlyList<LayerCapability>> GetPublishedTargetsAsync(ServiceType service,
        string traceIdentifier)
    {
        var layers = new List<Layer>();
        var groups = new List<LayerGroup>();
        var owned = new List<Layer>();
        try
        {
            // 图层和组成员都是快照副本，能力描述生成后统一释放。
            layers = await layerStore.GetAllAsync();
            owned.AddRange(layers);
            groups = await layerGroupStore.GetAllAsync();
            foreach (var group in groups)
            {
                if (group.Layers == null) continue;
                foreach (var member in group.Layers)
                {
                    if (member != null) owned.Add(member);
                }
            }

            var layerNames = new HashSet<string>(layers.Select(x => x.Name), StringComparer.Ordinal);
            var result = new List<LayerCapability>();
            foreach (var layer in layers)
            {
                if (!IsPublishable(layer, service, traceIdentifier))
                {
                    continue;
                }

                // 直接图层名称全局唯一，使用现有裸名即可请求。
                result.Add(CreateCapability(layer, layer.Name));
            }

            foreach (var group in groups)
            {
                if (!group.Enabled || !group.IsPublishedFor(service) || group.Layers is not { Count: > 0 } ||
                    group.Layers.Any(member => !IsPublishable(member, service, traceIdentifier)))
                {
                    continue;
                }

                var members = group.Layers.Select(member => CreateCapability(member, member.Name)).ToList();
                var styleIds = members.SelectMany(x => x.StyleIds).Distinct(StringComparer.Ordinal).ToList();
                var srids = members.Select(x => x.Srids).Aggregate((left, right) => left.Intersect(right).ToList());
                if (srids.Count == 0)
                {
                    // 空交集表示没有任何网格集可同时服务全部成员，不能广告该组。
                    Logger.Value.LogWarning("[{TraceIdentifier}] 图层组 {Group} 没有共同的 SRID，忽略该目标",
                        traceIdentifier, group.Name);
                    continue;
                }

                var requestName = string.IsNullOrEmpty(group.ResourceGroup?.Name)
                    ? group.Name
                    : $"{group.ResourceGroup.Name}:{group.Name}";
                if (string.IsNullOrEmpty(group.ResourceGroup?.Name) && layerNames.Contains(requestName))
                {
                    // 无资源组时裸名与直接图层冲突，无法无歧义地请求该组，拒绝广告。
                    Logger.Value.LogWarning("[{TraceIdentifier}] 图层组 {Group} 与同名图层冲突，忽略该目标",
                        traceIdentifier, group.Name);
                    continue;
                }

                result.Add(new LayerCapability(group.Name, requestName, group.Name,
                    members.Any(x => x.Queryable), styleIds, srids, members));
            }

            return result;
        }
        finally
        {
            DisposeLayers(owned);
        }
    }

    private static LayerCapability CreateCapability(Layer layer, string requestName)
        => new(layer.Name,
            requestName,
            string.IsNullOrEmpty(layer.ResourceId) ? layer.Name : layer.ResourceId,
            layer.Source is SpatialDatabaseSource,
            layer.AvailableStyles.Where(x => IsStyleApplicable(layer, x))
                .Select(x => x.Id).Where(x => !string.IsNullOrEmpty(x)).Distinct(StringComparer.Ordinal).ToList(),
            layer.Source is { Srid: > 0 } ? [layer.Source.Srid] : [],
            []);

    private static bool IsPublishable(Layer layer, ServiceType service, string traceIdentifier)
    {
        if (layer == null || !layer.Enabled || !layer.IsPublishedFor(service))
        {
            Logger.Value.LogDebug("[{TraceIdentifier}] 能力文档忽略未发布图层", traceIdentifier);
            return false;
        }

        var defaultStyle = layer.DefaultStyleSheet;
        if (!string.IsNullOrEmpty(defaultStyle.Id) && !IsStyleApplicable(layer, defaultStyle))
        {
            Logger.Value.LogDebug("[{TraceIdentifier}] 能力文档忽略样式不适用的图层", traceIdentifier);
            return false;
        }

        return true;
    }

    /// <summary>兼容旧调用：按 WMS 规则返回首次出现的绘制图层，并必须使用真实权限服务。</summary>
    /// <param name="queryList">按原始协议顺序排列的目标。</param>
    /// <param name="permissionService">真实权限服务；不再提供无条件放行实现。</param>
    /// <param name="traceIdentifier">请求跟踪标识。</param>
    /// <returns>图层、绘制数与原始目标下标。</returns>
    public async Task<LayerQueryResult> GetLayersAsync(List<LayerQuery> queryList, IPermissionService permissionService,
        string traceIdentifier)
    {
        var selection = await SelectAsync(queryList, ServiceType.WMS, permissionService, traceIdentifier);
        if (!selection.IsSuccess)
        {
            selection.Dispose();
            return new LayerQueryResult([], 0, []);
        }

        var layers = selection.DetachDrawnLayers();
        var indices = selection.Drawn.Select(x => x.TargetIndex).ToList();
        selection.Dispose();
        return new LayerQueryResult(layers.ToList(), layers.Count, indices);
    }

    private bool TryBindSelection(PendingSelection pending, bool isDuplicate,
        string traceIdentifier, out LayerSelection selection, out string code, out string message)
    {
        selection = null;
        code = null;
        message = null;
        var layer = pending.Layer;

        // 直接请求严格匹配已发布样式；组请求由 ResolveStyle 回退成员默认样式。
        var styleSheet = ResolveStyle(layer, pending.StyleName, pending.StrictStyle);
        if (styleSheet == null)
        {
            Logger.Value.LogWarning("[{TraceIdentifier}] 目标 {Target} 请求未发布样式", traceIdentifier, pending.Target);
            code = "StyleNotDefined";
            message = "The requested style is not published for this layer.";
            return false;
        }

        if (!IsStyleApplicable(layer, styleSheet))
        {
            Logger.Value.LogWarning("[{TraceIdentifier}] 目标 {Target} 的样式不适用于数据形态", traceIdentifier,
                pending.Target);
            code = "StyleNotDefined";
            message = "The requested style is not applicable to this layer.";
            return false;
        }

        if (!TryValidateFilter(layer, pending.Target, pending.Filter, traceIdentifier, out var normalizedFilter))
        {
            code = "FilterDefinedError";
            message = "The request filter is invalid or unsupported for this layer.";
            return false;
        }

        try
        {
            layer.Filter = normalizedFilter;
            layer.SelectStyleSheet(styleSheet);
        }
        catch (ArgumentException exception)
        {
            Logger.Value.LogWarning("[{TraceIdentifier}] 目标 {Target} 样式选择失败：{ExceptionType}",
                traceIdentifier, pending.Target, exception.GetType().Name);
            code = "StyleNotDefined";
            message = "The requested style is not published for this layer.";
            return false;
        }

        selection = new LayerSelection(layer, pending.TargetIndex, pending.Target, styleSheet.Id,
            normalizedFilter, pending.IsGroupMember, isDuplicate);
        return true;
    }

    private static StyleSheet ResolveStyle(Layer layer, string styleName, bool strict)
    {
        if (string.IsNullOrWhiteSpace(styleName))
        {
            return layer.DefaultStyleSheet;
        }

        var available = layer.AvailableStyles;
        var selected = available.FirstOrDefault(x => string.Equals(x.Id, styleName, StringComparison.Ordinal));
        if (selected != null)
        {
            return selected;
        }

        return strict ? null : layer.DefaultStyleSheet;
    }

    private static bool IsStyleApplicable(Layer layer, StyleSheet styleSheet)
    {
        var vector = layer.Source is IVectorSource;
        var raster = layer.Source is IRasterSource || layer.Source is ITiledSource;
        if (!vector && !raster)
        {
            return true;
        }

        foreach (var rule in styleSheet.Rules)
        {
            foreach (var style in rule.Styles)
            {
                if (vector && style is RasterStyle)
                {
                    return false;
                }

                if (raster && style is VectorStyle)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool TryValidateFilter(Layer layer, string target, string filter, string traceIdentifier,
        out string normalized)
    {
        normalized = null;
        if (string.IsNullOrWhiteSpace(filter))
        {
            return true;
        }

        if (layer.Source is not IRequestFilterValidator validator)
        {
            Logger.Value.LogWarning("[{TraceIdentifier}] 目标 {Target} 的数据源不支持请求过滤", traceIdentifier,
                target);
            return false;
        }

        try
        {
            validator.ValidateRequestFilter(filter);
            normalized = filter;
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or JsonException)
        {
            Logger.Value.LogWarning("[{TraceIdentifier}] 目标 {Target} 的请求过滤无效：{ExceptionType}",
                traceIdentifier, target, exception.GetType().Name);
            return false;
        }
    }

    private sealed record PendingSelection(
        Layer Layer,
        int TargetIndex,
        string Target,
        string StyleName,
        string Filter,
        bool IsGroupMember,
        bool StrictStyle);
}
