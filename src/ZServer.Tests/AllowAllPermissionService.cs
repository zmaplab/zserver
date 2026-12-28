using System.Collections.Generic;
using System.Threading.Tasks;
using ZMap.Permission;

namespace ZServer.Tests;

/// <summary>测试专用的权限服务替身；生产程序集不得保留无条件放行入口。</summary>
internal sealed class AllowAllPermissionService : IPermissionService
{
    /// <summary>记录收到授权检查的资源，便于断言兼容路径确实执行了授权。</summary>
    public List<string> Calls { get; } = [];

    /// <summary>始终允许，仅用于与授权无关的快照/生命周期测试。</summary>
    public ValueTask<bool> EnforceAsync(string resource)
    {
        Calls.Add(resource);
        return ValueTask.FromResult(true);
    }
}
