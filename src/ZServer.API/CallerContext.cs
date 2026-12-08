using System;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Orleans.Runtime;
using ZMap.Permission;

namespace ZServer.API;

/// <summary>把已认证的 HTTP 调用者写入 Orleans RequestContext，供跨进程 grain 完成真实授权。</summary>
public static class CallerContext
{
    private sealed class Scope : IDisposable
    {
        private readonly bool _active;

        internal Scope(bool active)
        {
            _active = active;
        }

        public void Dispose()
        {
            if (!_active) return;
            RequestContext.Remove(CallerContextKeys.UserId);
            RequestContext.Remove(CallerContextKeys.Scheme);
            RequestContext.Remove(CallerContextKeys.AccessToken);
            RequestContext.Remove(CallerContextKeys.GatewayIdentity);
        }
    }

    /// <summary>读取当前 HTTP 请求已经验证的身份和凭据，不修改 Orleans 请求上下文。</summary>
    /// <param name="context">当前 HTTP 上下文。</param>
    /// <returns>调用者身份；未认证或缺少稳定标识时为 null。</returns>
    public static async ValueTask<CallerIdentity> CaptureAsync(HttpContext context)
    {
        if (context?.User?.Identity?.IsAuthenticated != true)
        {
            return null;
        }

        var userId = context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (string.IsNullOrEmpty(userId))
        {
            userId = context.User.FindFirst(ClaimTypes.Name)?.Value;
        }

        var accessToken = await context.GetTokenAsync("access_token");
        var gatewayIdentity = await context.GetTokenAsync("gateway_identity");
        var scheme = context.User.Identity.AuthenticationType;
        if (string.IsNullOrEmpty(accessToken) && string.Equals(scheme, "Token", StringComparison.Ordinal) &&
            !string.IsNullOrEmpty(userId))
        {
            // Token 认证方案没有 OAuth access_token；共享令牌即已验证凭据。
            accessToken = userId;
        }

        if (string.IsNullOrEmpty(gatewayIdentity) &&
            string.Equals(scheme, "GatewayBearer", StringComparison.Ordinal) &&
            context.Request.Headers.TryGetValue("X-Userinfo", out var gatewayHeader))
        {
            gatewayIdentity = gatewayHeader.ToString();
        }

        if (string.IsNullOrEmpty(userId) && string.IsNullOrEmpty(accessToken) && string.IsNullOrEmpty(gatewayIdentity))
        {
            return null;
        }

        return new CallerIdentity(userId, scheme, accessToken, gatewayIdentity);
    }

    /// <summary>在调用者执行上下文中同步写入身份，确保后续 Orleans 调用携带该身份。</summary>
    /// <param name="identity">已捕获的身份；为空时返回不执行任何操作的作用域。</param>
    /// <returns>释放时清除 Orleans 请求上下文身份的令牌。</returns>
    public static IDisposable Begin(CallerIdentity identity)
    {
        if (identity == null)
        {
            return new Scope(false);
        }

        RequestContext.Set(CallerContextKeys.UserId, identity.UserId);
        RequestContext.Set(CallerContextKeys.Scheme, identity.Scheme);
        RequestContext.Remove(CallerContextKeys.AccessToken);
        RequestContext.Remove(CallerContextKeys.GatewayIdentity);
        if (!string.IsNullOrEmpty(identity.AccessToken))
        {
            RequestContext.Set(CallerContextKeys.AccessToken, identity.AccessToken);
        }

        if (!string.IsNullOrEmpty(identity.GatewayIdentity))
        {
            RequestContext.Set(CallerContextKeys.GatewayIdentity, identity.GatewayIdentity);
        }

        return new Scope(true);
    }
}
