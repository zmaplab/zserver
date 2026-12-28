using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ZMap;
using ZMap.Engine.Runtime;
using ZMap.Ogc;

namespace ZServer.Runtime;

/// <summary>执行运行时图层选择，将目标、样式、过滤和权限错误统一为协议结果。</summary>
internal sealed class RuntimeLayerSelectionExecutor
{
    private readonly RuntimePermissionQuery _permissionQuery;

    /// <summary>创建图层选择执行器。</summary>
    /// <param name="permissionQuery">运行时权限查询工厂；不得为 null。</param>
    /// <exception cref="ArgumentNullException">权限查询工厂为 null。</exception>
    public RuntimeLayerSelectionExecutor(RuntimePermissionQuery permissionQuery)
    {
        _permissionQuery = permissionQuery ?? throw new ArgumentNullException(nameof(permissionQuery));
    }

    /// <summary>解析并授权全部请求目标。</summary>
    /// <param name="snapshot">固定版本快照。</param>
    /// <param name="targets">按请求顺序排列的目标名称。</param>
    /// <param name="styles">与目标对应的样式数组；可为空。</param>
    /// <param name="filters">与目标对应的过滤数组；可为空。</param>
    /// <param name="service">协议服务类型。</param>
    /// <param name="queryableLayersOnly">为 true 时拒绝图层组和不可查询图层。</param>
    /// <param name="requireSelections">无可用图层时是否返回 LayerNotDefined。</param>
    /// <param name="cancellationToken">选择与授权取消信号。</param>
    /// <returns>选择结果或协议错误信息。</returns>
    public async Task<RuntimeLayerSelectionOutcome> ExecuteAsync(
        RuntimeSnapshot snapshot,
        IReadOnlyList<string> targets,
        IReadOnlyList<string> styles,
        IReadOnlyList<string> filters,
        ServiceType service,
        bool queryableLayersOnly = false,
        bool requireSelections = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(targets);
        try
        {
            var requests = new RuntimeLayerTarget[targets.Count];
            for (var index = 0; index < targets.Count; index++)
            {
                requests[index] = new RuntimeLayerTarget(targets[index],
                    ElementAtOrDefault(styles, index), ElementAtOrDefault(filters, index));
            }

            var result = await _permissionQuery.Create(snapshot)
                .SelectTargetsAsync(requests, service, queryableLayersOnly, cancellationToken);
            if (requireSelections && result.Selections.IsDefaultOrEmpty)
            {
                return RuntimeLayerSelectionOutcome.Failure("LayerNotDefined",
                    "No authorized layers were selected.");
            }

            return RuntimeLayerSelectionOutcome.Success(result.Selections);
        }
        catch (RuntimeSelectionException exception)
        {
            return RuntimeLayerSelectionOutcome.Failure(exception.Code, exception.Message);
        }
    }

    private static string ElementAtOrDefault(IReadOnlyList<string> values, int index)
    {
        return values != null && index >= 0 && index < values.Count ? values[index] : null;
    }
}

/// <summary>运行时图层选择结果；失败时携带不泄露资源身份的协议错误信息。</summary>
internal sealed record RuntimeLayerSelectionOutcome(
    ImmutableArray<RuntimeLayerSelection> Selections,
    string ErrorCode,
    string ErrorMessage)
{
    /// <summary>是否成功完成选择。</summary>
    public bool IsSuccess => string.IsNullOrEmpty(ErrorCode);

    /// <summary>创建成功结果。</summary>
    /// <param name="selections">按请求顺序展开并去重的图层选择。</param>
    /// <returns>成功结果。</returns>
    public static RuntimeLayerSelectionOutcome Success(ImmutableArray<RuntimeLayerSelection> selections) =>
        new(selections, null, null);

    /// <summary>创建失败结果。</summary>
    /// <param name="code">协议错误码。</param>
    /// <param name="message">公开错误说明。</param>
    /// <returns>失败结果。</returns>
    public static RuntimeLayerSelectionOutcome Failure(string code, string message) =>
        new(default, code, message);

    /// <summary>将失败结果转换为协议渲染错误响应。</summary>
    /// <returns>携带 Stream.Null 的协议错误结果。</returns>
    public MapResult ToErrorResult() =>
        new(Stream.Null, ErrorCode, ErrorMessage);
}
