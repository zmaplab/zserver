using System.Threading.Tasks;
using ZMap.Permission;
using ZServer.Interfaces.Permission;

namespace ZServer.Grains.Permission;

/// <summary>从 Orleans RequestContext 读取宿主传播的调用者身份，供 silo 内权限检查使用。</summary>
public sealed class OrleansCallerIdentityAccessor : ICallerIdentityAccessor
{
    /// <summary>读取当前 grain 调用携带的身份；未传播时返回 null。</summary>
    /// <returns>调用者身份或 null；不记录任何键值。</returns>
    public ValueTask<CallerIdentity> GetAsync()
    {
        return ValueTask.FromResult(OrleansCallerContext.Read());
    }
}
