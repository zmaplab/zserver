using System;
using Orleans.Runtime;
using ZMap.Permission;

namespace ZServer.Interfaces.Permission;

/// <summary>通过 Orleans RequestContext 写入、读取和清理调用者身份的共享协议。</summary>
public static class OrleansCallerContext
{
    private static readonly IDisposable NoopScope = new Scope(false);

    /// <summary>读取当前 Orleans 调用携带的调用者身份；未传播或缺少用户标识时返回 null。</summary>
    /// <returns>调用者身份或 null；不记录任何键值。</returns>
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

    /// <summary>将已经认证的调用者写入当前 Orleans RequestContext，供后续 grain 调用传播。</summary>
    /// <param name="identity">已捕获的身份；为空时返回不执行任何操作的作用域。</param>
    /// <returns>释放时清除身份的令牌。</returns>
    public static IDisposable Begin(CallerIdentity identity)
    {
        if (identity == null)
        {
            return NoopScope;
        }

        SetOrRemove(CallerContextKeys.UserId, identity.UserId);
        SetOrRemove(CallerContextKeys.Scheme, identity.Scheme);
        SetOrRemove(CallerContextKeys.AccessToken, identity.AccessToken);
        SetOrRemove(CallerContextKeys.GatewayIdentity, identity.GatewayIdentity);
        return new Scope(true);
    }

    /// <summary>清除当前 Orleans RequestContext 中的调用者身份。</summary>
    public static void Clear()
    {
        RequestContext.Remove(CallerContextKeys.UserId);
        RequestContext.Remove(CallerContextKeys.Scheme);
        RequestContext.Remove(CallerContextKeys.AccessToken);
        RequestContext.Remove(CallerContextKeys.GatewayIdentity);
    }

    private static void SetOrRemove(string key, string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            RequestContext.Remove(key);
        }
        else
        {
            RequestContext.Set(key, value);
        }
    }

    private sealed class Scope : IDisposable
    {
        private readonly bool _active;

        public Scope(bool active)
        {
            _active = active;
        }

        public void Dispose()
        {
            if (_active)
            {
                Clear();
            }
        }
    }
}
