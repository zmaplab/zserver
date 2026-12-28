using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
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
    private const string ReadAction = "read";
    private const int MaxBatchSize = 256;

    /// <summary>执行资源授权；未配置权限接口时保持现有开放行为。</summary>
    /// <param name="resource">需要授权的资源标识。</param>
    /// <returns>允许时为 true；缺少身份、凭据或外部服务拒绝时为 false。</returns>
    public ValueTask<bool> EnforceAsync(string resource)
    {
        return EnforceAsync(resource, CancellationToken.None);
    }

    /// <summary>执行资源授权，并把请求取消信号传递到外部权限接口调用。</summary>
    /// <param name="resource">需要授权的资源标识。</param>
    /// <param name="cancellationToken">单资源授权取消信号。</param>
    /// <returns>允许时为 true；缺少身份、凭据或外部服务拒绝时为 false。</returns>
    public async ValueTask<bool> EnforceAsync(string resource, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var api = optionsMonitor.CurrentValue.PermissionApi;
        if (string.IsNullOrEmpty(api))
        {
            return true;
        }

        var identity = await GetIdentityAsync();
        if (identity == null)
        {
            return false;
        }

        var cacheKey = BuildCacheKey(identity, api, resource);
        if (memoryCache.TryGetValue(cacheKey, out bool cached))
        {
            LogDecision(cached, resource);
            return cached;
        }

        var (allowed, cacheable) = await RequestPermissionAsync(api, identity, resource, cancellationToken);
        if (cacheable)
        {
            // 只缓存权限接口明确返回的成功结果；异常、非 2xx 和无法解析的响应不写入缓存。
            memoryCache.Set(cacheKey, allowed, TimeSpan.FromMinutes(10));
        }

        LogDecision(allowed, resource);
        return allowed;
    }

    /// <summary>批量执行资源授权，复用身份与缓存并把未缓存资源合并为外部批量请求。</summary>
    /// <param name="resources">需要授权的资源标识集合。</param>
    /// <param name="cancellationToken">批量授权取消信号。</param>
    /// <returns>按资源标识映射的授权结果。</returns>
    public async Task<IReadOnlyDictionary<string, bool>> EnforceBatchAsync(
        IReadOnlyCollection<string> resources, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(resources);
        cancellationToken.ThrowIfCancellationRequested();
        var results = new Dictionary<string, bool>(StringComparer.Ordinal);
        var distinct = resources.Where(resource => !string.IsNullOrWhiteSpace(resource))
            .Distinct(StringComparer.Ordinal).ToList();
        if (distinct.Count == 0)
        {
            return results;
        }

        var api = optionsMonitor.CurrentValue.PermissionApi;
        if (string.IsNullOrEmpty(api))
        {
            foreach (var resource in distinct)
            {
                results[resource] = true;
            }

            return results;
        }

        var identity = await GetIdentityAsync();
        if (identity == null)
        {
            foreach (var resource in distinct)
            {
                results[resource] = false;
            }

            return results;
        }

        var uncached = new List<string>();
        foreach (var resource in distinct)
        {
            var cacheKey = BuildCacheKey(identity, api, resource);
            if (memoryCache.TryGetValue(cacheKey, out bool cached))
            {
                results[resource] = cached;
                LogDecision(cached, resource);
            }
            else
            {
                uncached.Add(resource);
            }
        }

        for (var offset = 0; offset < uncached.Count; offset += MaxBatchSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var batch = uncached.GetRange(offset, Math.Min(MaxBatchSize, uncached.Count - offset));
            var (decisions, cacheable) = await SendPermissionRequestAsync(api, identity, batch,
                cancellationToken);
            for (var index = 0; index < batch.Count; index++)
            {
                var resource = batch[index];
                var allowed = decisions != null && index < decisions.Length && decisions[index];
                if (cacheable)
                {
                    memoryCache.Set(BuildCacheKey(identity, api, resource), allowed, TimeSpan.FromMinutes(10));
                }

                results[resource] = allowed;
                LogDecision(allowed, resource);
            }
        }

        return results;
    }

    private async Task<CallerIdentity> GetIdentityAsync()
    {
        CallerIdentity identity;
        try
        {
            identity = await callerIdentityAccessor.GetAsync();
        }
        catch (Exception exception)
        {
            logger.LogWarning("读取调用者身份失败：{ExceptionType}", exception.GetType().Name);
            return null;
        }

        if (identity == null || string.IsNullOrEmpty(identity.UserId))
        {
            logger.LogWarning("权限接口已配置，但请求没有可用的调用者身份");
            return null;
        }

        if (!identity.HasCredential)
        {
            logger.LogWarning("权限接口已配置，但调用者缺少可转发的认证凭据");
            return null;
        }

        return identity;
    }

    private void LogDecision(bool allowed, string resource)
    {
        if (!allowed)
        {
            logger.LogWarning("鉴权失败 资源: {Resource}, 操作: read, 效果: {Effect}", resource,
                PolicyEffect.Allow);
        }
        else
        {
            logger.LogDebug("鉴权成功, 资源: {Resource}, 操作: read, 效果: {Effect}", resource,
                PolicyEffect.Allow);
        }
    }

    private async Task<(bool Allowed, bool Cacheable)> RequestPermissionAsync(string api,
        CallerIdentity identity, string resource, CancellationToken cancellationToken)
    {
        var (decisions, cacheable) = await SendPermissionRequestAsync(api, identity, [resource],
            cancellationToken);
        return (decisions is { Length: > 0 } && decisions[0], cacheable);
    }

    private async Task<(bool[] Decisions, bool Cacheable)> SendPermissionRequestAsync(string api,
        CallerIdentity identity, IReadOnlyList<string> resources, CancellationToken cancellationToken)
    {
        try
        {
            using var request = CreatePermissionRequest(api, identity, resources);
            var client = clientFactory.CreateClient("PermissionService");
            using var response = await client.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                // 非 2xx 视为权限服务故障：本次按拒绝处理，但不缓存，避免把瞬时故障固定 10 分钟。
                logger.LogWarning("权限接口返回失败状态：{StatusCode}", (int)response.StatusCode);
                return (Array.Empty<bool>(), false);
            }

            var result = await JsonSerializer.DeserializeAsync<bool[]>(
                await response.Content.ReadAsStreamAsync(cancellationToken), options: null, cancellationToken);
            if (result == null || result.Length != resources.Count)
            {
                // 按数组下标对应资源的协议要求结果数量严格一致；不匹配时整个批次全部拒绝且不缓存。
                logger.LogWarning("权限接口返回结果数量不匹配");
                return (Array.Empty<bool>(), false);
            }

            return (result, true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            // 不记录请求头、用户标识或响应内容；失败时按拒绝处理且不缓存。
            logger.LogWarning("调用权限接口失败：{ExceptionType}", exception.GetType().Name);
            return (Array.Empty<bool>(), false);
        }
    }

    private static HttpRequestMessage CreatePermissionRequest(string api, CallerIdentity identity,
        IReadOnlyList<string> resources)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, api);
        var rules = resources.Select(resource => new
        {
            Action = ReadAction,
            Resource = resource,
            PolicyEffect = PolicyEffect.Allow.Name
        });
        request.Content = new StringContent(JsonSerializer.Serialize(rules), Encoding.UTF8, "application/json");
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

        return request;
    }

    private static string BuildCacheKey(CallerIdentity identity, string api, string resource)
    {
        // 用户标识在 Token 方案下可能是共享令牌，因此缓存键只保存摘要。
        var credential = identity.AccessToken ?? identity.GatewayIdentity ?? string.Empty;
        var raw = string.Join('\n', api, identity.UserId, credential, ReadAction, resource, PolicyEffect.Allow.Name);
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
        return $"PermissionService:{digest}";
    }
}
