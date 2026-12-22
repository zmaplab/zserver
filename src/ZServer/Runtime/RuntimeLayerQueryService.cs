using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using ZMap;
using ZMap.Infrastructure;
using ZMap.Model;
using ZMap.Runtime;
using ZMap.Style;

namespace ZServer.Runtime;

/// <summary>
/// 基于 RuntimeSnapshot 执行图层/图层组展开、样式选择、服务白名单和去重。
/// </summary>
public sealed class RuntimeLayerQueryService
{
    private readonly RuntimeSnapshot _snapshot;
    private readonly Func<string, string, Task<bool>> _authorize;
    private static readonly ILogger Logger = Log.CreateLogger<RuntimeLayerQueryService>();

    /// <summary>创建运行时选择服务。</summary>
    /// <param name="snapshot">固定版本快照。</param>
    /// <param name="authorize">资源授权回调；为空时按允许处理。</param>
    public RuntimeLayerQueryService(RuntimeSnapshot snapshot,
        Func<string, string, Task<bool>> authorize = null)
    {
        _snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
        _authorize = authorize;
    }

    /// <summary>
    /// 选择并展开请求目标。
    /// </summary>
    /// <param name="targets">原始目标名称，保持请求顺序。</param>
    /// <param name="service">协议服务类型。</param>
    /// <param name="styleId">请求样式标识；可为空。</param>
    /// <param name="filter">请求过滤；可为空。</param>
    /// <returns>去重后的请求级选择及展开统计。</returns>
    public Task<RuntimeLayerSelectionResult> SelectAsync(
        IEnumerable<string> targets,
        ServiceType service,
        string styleId = null,
        string filter = null)
    {
        ArgumentNullException.ThrowIfNull(targets);
        return SelectTargetsAsync(targets.Select(target => new RuntimeLayerTarget(target, styleId, filter)).ToList(),
            service);
    }

    /// <summary>批量解析并授权全部请求目标，然后按目标绑定样式和过滤。</summary>
    /// <param name="targets">按原请求顺序排列的目标、样式和过滤。</param>
    /// <param name="service">协议服务类型。</param>
    /// <returns>按请求顺序展开并去重的图层选择。</returns>
    /// <exception cref="ArgumentNullException">目标集合为 null。</exception>
    internal async Task<RuntimeLayerSelectionResult> SelectTargetsAsync(
        IReadOnlyList<RuntimeLayerTarget> targets, ServiceType service)
    {
        ArgumentNullException.ThrowIfNull(targets);
        var selections = new List<RuntimeLayerSelection>();
        var pending = new List<(RuntimeLayer Layer, int Index, bool StrictStyle, string StyleId, string Filter,
            VisibleLimit? GroupVisibleLimit)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var expanded = 0;
        var targetIndex = 0;

        foreach (var request in targets)
        {
            var target = request?.Name;
            if (string.IsNullOrWhiteSpace(target))
            {
                throw NotDefined();
            }

            if (_snapshot.Layers.TryGetValue(target, out var layer))
            {
                expanded++;
                await AddLayerAsync(layer, targetIndex++, service, pending, true, request.StyleId, request.Filter, null);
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
                    expanded++;
                    await AddLayerAsync(layer, targetIndex++, service, pending, true, request.StyleId, request.Filter, null);
                    continue;
                }
            }

            if (group == null || !group.Enabled || !group.IsPublishedFor(service) ||
                !await IsAuthorizedAsync("group", group.RequestName))
            {
                throw NotDefined();
            }

            if (group.Layers.IsDefaultOrEmpty) throw NotDefined();
            var groupIndex = targetIndex++;
            foreach (var member in group.Layers)
            {
                expanded++;
                await AddLayerAsync(member, groupIndex, service, pending, false, request.StyleId, request.Filter,
                    group.VisibleLimit);
            }
        }

        // 所有目标和组成员均完成权限检查后再处理样式，避免泄露未授权成员的信息。
        foreach (var (layer, index, strictStyle, styleId, filter, groupVisibleLimit) in pending)
        {
            if (!string.IsNullOrWhiteSpace(filter))
            {
                if (!layer.SourceProvider.SupportsRequestFilter)
                    throw new RuntimeSelectionException("FilterDefinedError", "The requested filter is not supported.");
                try { layer.SourceProvider.ValidateRequestFilter(
                    RuntimeFilters.Merge(layer.DataBinding.DefinitionFilter, filter)); }
                catch (Exception exception) when (exception is Newtonsoft.Json.JsonException or ArgumentException or NotSupportedException)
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

    private async Task AddLayerAsync(RuntimeLayer layer, int targetIndex, ServiceType service,
        List<(RuntimeLayer Layer, int Index, bool StrictStyle, string StyleId, string Filter,
            VisibleLimit? GroupVisibleLimit)> pending,
        bool strictStyle, string styleId, string filter, VisibleLimit? groupVisibleLimit)
    {
        var allowed = layer != null && layer.Enabled && layer.IsPublishedFor(service) &&
                      await IsAuthorizedAsync("layer", layer.AuthorizationResourceId);
        if (!allowed)
            throw NotDefined();
        pending.Add((layer, targetIndex, strictStyle, styleId, filter, groupVisibleLimit));
    }

    private async Task<bool> IsAuthorizedAsync(string kind, string name)
    {
        if (_authorize == null) return true;
        try { return await _authorize(kind, name); }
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
internal sealed record RuntimeLayerTarget(string Name, string StyleId, string Filter);

/// <summary>运行时目标解析失败；消息不得包含未授权资源的标识。</summary>
internal sealed class RuntimeSelectionException : InvalidOperationException
{
    /// <summary>创建可映射到协议响应的目标选择错误。</summary>
    /// <param name="code">协议错误代码。</param>
    /// <param name="message">不含资源身份的公开说明。</param>
    internal RuntimeSelectionException(string code, string message) : base(message) => Code = code;

    /// <summary>协议错误代码。</summary>
    internal string Code { get; }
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
