using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ZMap.Permission;
using ZMap.Runtime;

namespace ZMap.Engine.Runtime;

/// <summary>
/// 统一执行运行时资源的分层授权。
/// </summary>
internal static class RuntimeAuthorization
{
    /// <summary>按资源组父级和图层自身身份授权。</summary>
    internal static Task<bool> AuthorizeLayerAsync(
        RuntimeLayer layer,
        Func<string, string, Task<bool>> authorize)
    {
        ArgumentNullException.ThrowIfNull(layer);
        return AuthorizeLayerCoreAsync(layer, authorize, CancellationToken.None);
    }

    /// <summary>按资源组父级和图层自身身份授权，并向回调传播取消信号。</summary>
    internal static Task<bool> AuthorizeLayerAsync(
        RuntimeLayer layer,
        Func<string, string, CancellationToken, Task<bool>> authorize,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(layer);
        return AuthorizeLayerCoreAsync(layer, authorize, cancellationToken);
    }

    /// <summary>按资源组父级和图层组自身身份授权。</summary>
    internal static Task<bool> AuthorizeGroupAsync(
        RuntimeLayerGroup group,
        Func<string, string, Task<bool>> authorize)
    {
        ArgumentNullException.ThrowIfNull(group);
        return AuthorizeGroupCoreAsync(group, authorize, CancellationToken.None);
    }

    /// <summary>按资源组父级和图层组自身身份授权，并向回调传播取消信号。</summary>
    internal static Task<bool> AuthorizeGroupAsync(
        RuntimeLayerGroup group,
        Func<string, string, CancellationToken, Task<bool>> authorize,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(group);
        return AuthorizeGroupCoreAsync(group, authorize, cancellationToken);
    }

    /// <summary>按资源组父级和图层自身身份授权。</summary>
    internal static Task<bool> AuthorizeLayerAsync(
        RuntimeLayer layer,
        IPermissionService permissionService,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(permissionService);
        return AuthorizeLayerCoreAsync(layer,
            (_, resource, token) => permissionService.EnforceAsync(resource, token).AsTask(),
            cancellationToken);
    }

    /// <summary>按资源组父级和图层组自身身份授权。</summary>
    internal static Task<bool> AuthorizeGroupAsync(
        RuntimeLayerGroup group,
        IPermissionService permissionService,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(permissionService);
        return AuthorizeGroupCoreAsync(group,
            (_, resource, token) => permissionService.EnforceAsync(resource, token).AsTask(),
            cancellationToken);
    }

    /// <summary>收集图层授权所需的资源组父级和图层身份。</summary>
    internal static void AddLayerResources(RuntimeLayer layer, ICollection<string> resources,
        ISet<string> seen)
    {
        ArgumentNullException.ThrowIfNull(layer);
        if (ShouldCheckResourceGroup(layer.ResourceGroup))
        {
            AddResource(layer.ResourceGroupAuthorizationResourceId, resources, seen);
        }

        AddResource(layer.AuthorizationResourceId, resources, seen);
    }

    /// <summary>收集图层组授权所需的资源组父级和图层组身份。</summary>
    internal static void AddGroupResources(RuntimeLayerGroup group, ICollection<string> resources,
        ISet<string> seen)
    {
        ArgumentNullException.ThrowIfNull(group);
        if (ShouldCheckResourceGroup(group.ResourceGroup))
        {
            AddResource(group.ResourceGroupAuthorizationResourceId, resources, seen);
        }

        AddResource(group.LayerGroupAuthorizationResourceId, resources, seen);
    }

    /// <summary>按资源组父级和图层自身身份检查批量授权结果。</summary>
    internal static bool IsLayerAuthorized(RuntimeLayer layer, IReadOnlyDictionary<string, bool> decisions)
    {
        ArgumentNullException.ThrowIfNull(layer);
        if (ShouldCheckResourceGroup(layer.ResourceGroup) &&
            !IsResourceAuthorized(layer.ResourceGroupAuthorizationResourceId, decisions))
        {
            return false;
        }

        return IsResourceAuthorized(layer.AuthorizationResourceId, decisions);
    }

    /// <summary>按资源组父级和图层组自身身份检查批量授权结果。</summary>
    internal static bool IsGroupAuthorized(RuntimeLayerGroup group, IReadOnlyDictionary<string, bool> decisions)
    {
        ArgumentNullException.ThrowIfNull(group);
        if (ShouldCheckResourceGroup(group.ResourceGroup) &&
            !IsResourceAuthorized(group.ResourceGroupAuthorizationResourceId, decisions))
        {
            return false;
        }

        return IsResourceAuthorized(group.LayerGroupAuthorizationResourceId, decisions);
    }

    private static void AddResource(string resource, ICollection<string> resources, ISet<string> seen)
    {
        if (!string.IsNullOrWhiteSpace(resource) && seen.Add(resource))
        {
            resources.Add(resource);
        }
    }

    private static bool IsResourceAuthorized(string resource, IReadOnlyDictionary<string, bool> decisions)
    {
        return !string.IsNullOrWhiteSpace(resource) && decisions != null &&
               decisions.TryGetValue(resource, out var allowed) && allowed;
    }

    private static Task<bool> AuthorizeLayerCoreAsync(
        RuntimeLayer layer,
        Func<string, string, Task<bool>> authorize,
        CancellationToken cancellationToken)
    {
        return AuthorizeLayerCoreAsync(layer,
            authorize == null ? null : (kind, resource, _) => authorize(kind, resource),
            cancellationToken);
    }

    private static async Task<bool> AuthorizeLayerCoreAsync(
        RuntimeLayer layer,
        Func<string, string, CancellationToken, Task<bool>> authorize,
        CancellationToken cancellationToken)
    {
        if (authorize == null)
            return true;

        if (ShouldCheckResourceGroup(layer.ResourceGroup) &&
            !await InvokeAsync(authorize, "resourceGroup", layer.ResourceGroupAuthorizationResourceId,
                cancellationToken))
            return false;

        return await InvokeAsync(authorize, "layer", layer.AuthorizationResourceId, cancellationToken);
    }

    private static Task<bool> AuthorizeGroupCoreAsync(
        RuntimeLayerGroup group,
        Func<string, string, Task<bool>> authorize,
        CancellationToken cancellationToken)
    {
        return AuthorizeGroupCoreAsync(group,
            authorize == null ? null : (kind, resource, _) => authorize(kind, resource),
            cancellationToken);
    }

    private static async Task<bool> AuthorizeGroupCoreAsync(
        RuntimeLayerGroup group,
        Func<string, string, CancellationToken, Task<bool>> authorize,
        CancellationToken cancellationToken)
    {
        if (authorize == null)
            return true;

        if (ShouldCheckResourceGroup(group.ResourceGroup) &&
            !await InvokeAsync(authorize, "resourceGroup", group.ResourceGroupAuthorizationResourceId,
                cancellationToken))
            return false;

        return await InvokeAsync(authorize, "group", group.LayerGroupAuthorizationResourceId,
            cancellationToken);
    }

    private static bool ShouldCheckResourceGroup(RuntimeResourceGroup resourceGroup)
    {
        return resourceGroup != null;
    }

    private static async Task<bool> InvokeAsync(
        Func<string, string, CancellationToken, Task<bool>> authorize,
        string kind,
        string resource,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(resource))
            return false;

        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return await authorize(kind, resource, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }
}
