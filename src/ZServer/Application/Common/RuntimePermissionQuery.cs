using System;
using ZMap.Engine.Runtime;
using ZMap.Permission;

namespace ZServer.Runtime;

/// <summary>为固定运行时快照创建带权限检查回调的图层查询服务。</summary>
internal sealed class RuntimePermissionQuery
{
    private readonly IPermissionService _permissionService;

    /// <summary>创建运行时权限查询工厂。</summary>
    /// <param name="permissionService">请求授权服务；不得为 null。</param>
    /// <exception cref="ArgumentNullException">授权服务为 null。</exception>
    public RuntimePermissionQuery(IPermissionService permissionService)
    {
        _permissionService = permissionService ?? throw new ArgumentNullException(nameof(permissionService));
    }

    /// <summary>创建绑定到指定快照的图层查询服务。</summary>
    /// <param name="snapshot">固定版本快照；不得为 null。</param>
    /// <returns>带单资源与批量授权回调的运行时图层查询服务。</returns>
    public RuntimeLayerQueryService Create(RuntimeSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return new RuntimeLayerQueryService(snapshot,
            authorizeBatch: (resources, cancellationToken) =>
                _permissionService.EnforceBatchAsync(resources, cancellationToken),
            authorizeWithCancellation: (_, resource, cancellationToken) =>
                _permissionService.EnforceAsync(resource, cancellationToken).AsTask());
    }
}
