using System;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using ZMap.Permission;
using ZServer.Grains.Permission;

namespace ZServer.API.Permission;

/// <summary>读取 Orleans 传播的身份；本地 HTTP 调用回退到当前 HttpContext。</summary>
/// <param name="httpContextAccessor">当前 HTTP 上下文。</param>
public sealed class AspNetCallerIdentityAccessor(IHttpContextAccessor httpContextAccessor) : ICallerIdentityAccessor
{
    /// <summary>取得调用者身份；优先使用已传播到 grain 的字符串，其次使用当前 HTTP 请求。</summary>
    /// <returns>调用者身份或 null。</returns>
    public async ValueTask<CallerIdentity> GetAsync()
    {
        var propagated = OrleansCallerIdentityAccessor.Read();
        if (propagated != null)
        {
            return propagated;
        }

        var context = httpContextAccessor.HttpContext;
        if (context?.User?.Identity?.IsAuthenticated != true)
        {
            return null;
        }

        var userId = context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (string.IsNullOrEmpty(userId))
        {
            userId = context.User.FindFirst(ClaimTypes.Name)?.Value;
        }

        if (string.IsNullOrEmpty(userId))
        {
            return null;
        }

        var accessToken = await context.GetTokenAsync("access_token");
        var gatewayIdentity = await context.GetTokenAsync("gateway_identity");
        var scheme = context.User.Identity.AuthenticationType;
        if (string.IsNullOrEmpty(accessToken) && string.Equals(scheme, "Token", StringComparison.Ordinal))
        {
            accessToken = userId;
        }

        if (string.IsNullOrEmpty(gatewayIdentity) &&
            string.Equals(scheme, "GatewayBearer", StringComparison.Ordinal) &&
            context.Request.Headers.TryGetValue("X-Userinfo", out var gatewayHeader))
        {
            gatewayIdentity = gatewayHeader.ToString();
        }

        return new CallerIdentity(userId, scheme, accessToken, gatewayIdentity);
    }
}
