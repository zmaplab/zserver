using System;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ZMap.Permission;

namespace ZServer.Permission;

/// <summary>
/// 通过外部权限接口完成资源授权。身份来自宿主访问器或 Orleans 请求上下文，
/// 不依赖 HttpContext，因此独立 silo 也能按传播的身份作出真实授权决定。
/// </summary>
/// <param name="optionsMonitor">权限接口配置。</param>
/// <param name="callerIdentityAccessor">当前调用者身份来源。</param>
/// <param name="logger">不记录凭据或用户标识的日志。</param>
/// <param name="clientFactory">内部权限请求使用的 HTTP 客户端工厂。</param>
/// <param name="memoryCache">按身份、操作和资源隔离的授权结果缓存。</param>
public class PermissionService(
    IOptionsMonitor<PermissionOptions> optionsMonitor,
    ICallerIdentityAccessor callerIdentityAccessor,
    ILogger<PermissionService> logger,
    IHttpClientFactory clientFactory,
    IMemoryCache memoryCache) : IPermissionService
{
    /// <summary>执行资源授权；未配置权限接口时保持现有开放行为。</summary>
    /// <param name="action">请求的操作。</param>
    /// <param name="resource">需要授权的资源标识。</param>
    /// <param name="policyEffect">权限策略效果。</param>
    /// <returns>允许时为 true；缺少身份、凭据或外部服务拒绝时为 false。</returns>
    public async ValueTask<bool> EnforceAsync(string action, string resource, PolicyEffect policyEffect)
    {
        var api = optionsMonitor.CurrentValue.PermissionApi;
        if (string.IsNullOrEmpty(api))
        {
            return true;
        }

        CallerIdentity identity;
        try
        {
            identity = await callerIdentityAccessor.GetAsync();
        }
        catch (Exception exception)
        {
            logger.LogWarning("读取调用者身份失败：{ExceptionType}", exception.GetType().Name);
            return false;
        }

        if (identity == null || string.IsNullOrEmpty(identity.UserId))
        {
            logger.LogWarning("权限接口已配置，但请求没有可用的调用者身份");
            return false;
        }

        if (!identity.HasCredential)
        {
            logger.LogWarning("权限接口已配置，但调用者缺少可转发的认证凭据");
            return false;
        }

        var cacheKey = BuildCacheKey(identity, api, action, resource, policyEffect);
        if (memoryCache.TryGetValue(cacheKey, out bool cached))
        {
            LogDecision(cached, resource, action, policyEffect);
            return cached;
        }

        var (allowed, cacheable) = await RequestPermissionAsync(api, identity, action, resource, policyEffect);
        if (cacheable)
        {
            // 只缓存权限接口明确返回的成功结果；异常、非 2xx 和无法解析的响应不写入缓存。
            memoryCache.Set(cacheKey, allowed, TimeSpan.FromMinutes(10));
        }

        LogDecision(allowed, resource, action, policyEffect);
        return allowed;
    }

    private void LogDecision(bool allowed, string resource, string action, PolicyEffect policyEffect)
    {
        if (!allowed)
        {
            logger.LogWarning("鉴权失败 资源: {Resource}, 操作: {Action}, 效果: {Effect}", resource, action,
                policyEffect);
        }
        else
        {
            logger.LogDebug("鉴权成功, 资源: {Resource}, 操作: {Action}, 效果: {Effect}", resource, action,
                policyEffect);
        }
    }

    private async Task<(bool Allowed, bool Cacheable)> RequestPermissionAsync(string api, CallerIdentity identity,
        string action, string resource, PolicyEffect policyEffect)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, api);
            using var content = new StringContent(JsonSerializer.Serialize(new[]
            {
                new
                {
                    Action = action,
                    Resource = resource,
                    PolicyEffect = policyEffect.Name
                }
            }), Encoding.UTF8, "application/json");
            request.Headers.TryAddWithoutValidation("Internal-Caller", "true");
            // 优先转发 OAuth 令牌；没有时使用网关已校验的凭据。凭据不进入日志或缓存键。
            if (!string.IsNullOrEmpty(identity.AccessToken))
            {
                request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {identity.AccessToken}");
            }
            else if (!string.IsNullOrEmpty(identity.GatewayIdentity))
            {
                request.Headers.TryAddWithoutValidation("X-Userinfo", identity.GatewayIdentity);
            }

            request.Content = content;
            var client = clientFactory.CreateClient("PermissionService");
            using var response = await client.SendAsync(request);
            if (!response.IsSuccessStatusCode)
            {
                // 非 2xx 视为权限服务故障：本次按拒绝处理，但不缓存，避免把瞬时故障固定 10 分钟。
                logger.LogWarning("权限接口返回失败状态：{StatusCode}", (int)response.StatusCode);
                return (false, false);
            }

            var result = await JsonSerializer.DeserializeAsync<bool[]>(
                await response.Content.ReadAsStreamAsync());
            if (result is not { Length: > 0 })
            {
                logger.LogWarning("权限接口返回了无法解析的响应");
                return (false, false);
            }

            return (result[0], true);
        }
        catch (Exception exception)
        {
            // 不记录请求头、用户标识或响应内容；失败时按拒绝处理且不缓存。
            logger.LogWarning("调用权限接口失败：{ExceptionType}", exception.GetType().Name);
            return (false, false);
        }
    }

    private static string BuildCacheKey(CallerIdentity identity, string api, string action, string resource,
        PolicyEffect policyEffect)
    {
        // 用户标识在 Token 方案下可能是共享令牌，因此缓存键只保存摘要。
        var credential = identity.AccessToken ?? identity.GatewayIdentity ?? string.Empty;
        var raw = string.Join('\n', api, identity.UserId, credential, action, resource, policyEffect.Name);
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
        return $"PermissionService:{digest}";
    }
}
