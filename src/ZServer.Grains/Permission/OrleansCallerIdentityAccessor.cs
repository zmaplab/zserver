using System.Threading.Tasks;
using Orleans.Runtime;
using ZMap.Permission;

namespace ZServer.Grains.Permission;

/// <summary>从 Orleans RequestContext 读取宿主传播的调用者身份，供 silo 内权限检查使用。</summary>
public sealed class OrleansCallerIdentityAccessor : ICallerIdentityAccessor
{
    /// <summary>读取当前 grain 调用携带的身份字符串；未传播时返回 null。</summary>
    /// <returns>调用者身份或 null；不记录任何键值。</returns>
    public ValueTask<CallerIdentity> GetAsync()
    {
        var userId = RequestContext.Get(CallerContextKeys.UserId) as string;
        if (string.IsNullOrEmpty(userId))
        {
            return ValueTask.FromResult<CallerIdentity>(null);
        }

        var scheme = RequestContext.Get(CallerContextKeys.Scheme) as string;
        var accessToken = RequestContext.Get(CallerContextKeys.AccessToken) as string;
        var gatewayIdentity = RequestContext.Get(CallerContextKeys.GatewayIdentity) as string;
        return ValueTask.FromResult(new CallerIdentity(userId, scheme, accessToken, gatewayIdentity));
    }

    /// <summary>静态入口，供 HTTP 宿主在没有请求作用域时复用同一读取逻辑。</summary>
    /// <returns>调用者身份或 null。</returns>
    public static CallerIdentity Read()
    {
        var userId = RequestContext.Get(CallerContextKeys.UserId) as string;
        if (string.IsNullOrEmpty(userId))
        {
            return null;
        }

        return new CallerIdentity(userId,
            RequestContext.Get(CallerContextKeys.Scheme) as string,
            RequestContext.Get(CallerContextKeys.AccessToken) as string,
            RequestContext.Get(CallerContextKeys.GatewayIdentity) as string);
    }
}
