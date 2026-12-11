using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using ZMap;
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
    public async Task<RuntimeLayerSelectionResult> SelectAsync(
        IEnumerable<string> targets,
        ServiceType service,
        string styleId = null,
        string filter = null)
    {
        ArgumentNullException.ThrowIfNull(targets);
        var selections = new List<RuntimeLayerSelection>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var expanded = 0;
        var targetIndex = 0;

        foreach (var target in targets)
        {
            if (string.IsNullOrWhiteSpace(target))
            {
                throw NotDefined(target);
            }

            if (_snapshot.Layers.TryGetValue(target, out var layer))
            {
                expanded++;
                await AddLayerAsync(layer, targetIndex++, service, styleId, filter, seen, selections, true);
                continue;
            }

            layer = _snapshot.Layers.Values.FirstOrDefault(x =>
                string.Equals(x.RequestName, target, StringComparison.OrdinalIgnoreCase));
            if (layer != null)
            {
                expanded++;
                await AddLayerAsync(layer, targetIndex++, service, styleId, filter, seen, selections, true);
                continue;
            }

            var group = _snapshot.Groups.Values.FirstOrDefault(x =>
                string.Equals(x.RequestName, target, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(x.Name, target, StringComparison.OrdinalIgnoreCase));
            if (group == null || !group.Enabled || !group.IsPublishedFor(service) ||
                !await IsAuthorizedAsync("group", group.RequestName))
            {
                throw NotDefined(target);
            }

            foreach (var member in group.Layers)
            {
                expanded++;
                await AddLayerAsync(member, targetIndex++, service, styleId, filter, seen, selections, false);
            }
        }

        return new RuntimeLayerSelectionResult(selections.ToImmutableArray(), expanded, selections.Count);
    }

    private async Task AddLayerAsync(RuntimeLayer layer, int targetIndex, ServiceType service,
        string styleId, string filter, HashSet<string> seen, List<RuntimeLayerSelection> selections,
        bool throwOnDenied)
    {
        var allowed = layer.Enabled && layer.IsPublishedFor(service) &&
                      await IsAuthorizedAsync("layer", layer.Name);
        if (!allowed)
        {
            if (throwOnDenied)
            {
                throw NotDefined(layer.Name);
            }

            return;
        }

        if (!seen.Add(layer.Name))
        {
            return;
        }

        var style = layer.FindStyle(styleId);
        if (!string.IsNullOrWhiteSpace(styleId) && style == null)
        {
            throw NotDefined(styleId);
        }

        selections.Add(new RuntimeLayerSelection(layer, style ?? layer.DefaultStyleSheet, filter, targetIndex));
    }

    private async Task<bool> IsAuthorizedAsync(string kind, string name)
    {
        return _authorize == null || await _authorize(kind, name);
    }

    private static InvalidOperationException NotDefined(string name)
    {
        return new InvalidOperationException($"LayerNotDefined: '{name}'.");
    }
}

/// <summary>单个请求目标对应的运行时图层选择。</summary>
public sealed record RuntimeLayerSelection(
    RuntimeLayer Layer,
    StyleSheet StyleSheet,
    string RequestFilter,
    int TargetIndex);

/// <summary>运行时选择结果及展开/绘制统计。</summary>
public sealed record RuntimeLayerSelectionResult(
    ImmutableArray<RuntimeLayerSelection> Selections,
    int ExpandedCount,
    int DrawnCount);
