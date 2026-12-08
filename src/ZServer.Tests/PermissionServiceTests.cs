using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Orleans.Runtime;
using Xunit;
using ZMap.Permission;
using ZServer.Grains.Permission;
using ZServer.Permission;

namespace ZServer.Tests;

/// <summary>验证权限服务在开放模式、身份传播和真实外部响应下的允许/拒绝路径。</summary>
public class PermissionServiceTests
{
    /// <summary>未配置权限接口时不要求身份，保持现有开放行为。</summary>
    [Fact]
    public async Task UnconfiguredPermissionApiKeepsOpenBehavior()
    {
        var handler = new PermissionHandler { Allowed = false };
        var service = CreateService(null, null, handler);

        Assert.True(await service.EnforceAsync("read", "roads", PolicyEffect.Allow));
        Assert.Empty(handler.Requests);
    }

    /// <summary>配置接口后使用传播的令牌调用真实 HTTP 路径，并按真实响应允许或拒绝。</summary>
    [Fact]
    public async Task ConfiguredPermissionApiSendsPropagatedTokenAndUsesResponse()
    {
        var handler = new PermissionHandler { Allowed = true };
        var service = CreateService("https://permissions.example/check",
            new CallerIdentity("user-1", "JwtBearer", "secret-token"), handler);

        Assert.True(await service.EnforceAsync("read", "roads", PolicyEffect.Allow));
        var request = Assert.Single(handler.Requests);
        Assert.Equal("Bearer secret-token", request.Authorization);
        Assert.Equal("true", request.InternalCaller);

        handler.Allowed = false;
        Assert.False(await service.EnforceAsync("read", "lakes", PolicyEffect.Allow));
        Assert.Equal(2, handler.Requests.Count);
    }

    /// <summary>配置接口但缺少身份或凭据时必须拒绝，且不调用外部接口。</summary>
    [Fact]
    public async Task ConfiguredPermissionApiDeniesWithoutIdentity()
    {
        var handler = new PermissionHandler { Allowed = true };
        var noIdentity = CreateService("https://permissions.example/check", null, handler);
        Assert.False(await noIdentity.EnforceAsync("read", "roads", PolicyEffect.Allow));

        var noCredential = CreateService("https://permissions.example/check",
            new CallerIdentity("user-1", "GatewayBearer"), handler);
        Assert.False(await noCredential.EnforceAsync("read", "roads", PolicyEffect.Allow));
        Assert.Empty(handler.Requests);
    }

    /// <summary>独立 silo 只依赖 Orleans RequestContext 传播的字符串即可完成授权。</summary>
    [Fact]
    public async Task OrleansRequestContextCarriesIdentityWithoutHttpContext()
    {
        RequestContext.Set(CallerContextKeys.UserId, "gateway-user");
        RequestContext.Set(CallerContextKeys.Scheme, "GatewayBearer");
        RequestContext.Set(CallerContextKeys.GatewayIdentity, "base64-userinfo");
        try
        {
            var identity = await new OrleansCallerIdentityAccessor().GetAsync();
            Assert.NotNull(identity);
            Assert.Equal("gateway-user", identity.UserId);
            Assert.Equal("base64-userinfo", identity.GatewayIdentity);

            var handler = new PermissionHandler { Allowed = true };
            var service = CreateService("https://permissions.example/check", identity, handler);
            Assert.True(await service.EnforceAsync("read", "roads", PolicyEffect.Allow));
            var request = Assert.Single(handler.Requests);
            Assert.Equal("base64-userinfo", request.GatewayIdentity);
        }
        finally
        {
            RequestContext.Remove(CallerContextKeys.UserId);
            RequestContext.Remove(CallerContextKeys.Scheme);
            RequestContext.Remove(CallerContextKeys.GatewayIdentity);
        }
    }

    /// <summary>用户标识和令牌不得以原文进入缓存键。</summary>
    [Fact]
    public async Task CredentialsAreHashedInCacheKeys()
    {
        var cache = new RecordingCache();
        var handler = new PermissionHandler { Allowed = true };
        var service = CreateService("https://permissions.example/check",
            new CallerIdentity("secret-user", "Token", "secret-token"), handler, cache);

        Assert.True(await service.EnforceAsync("read", "roads", PolicyEffect.Allow));
        var key = Assert.Single(cache.Keys);
        Assert.DoesNotContain("secret-user", key);
        Assert.DoesNotContain("secret-token", key);
    }

    /// <summary>权限服务异常或非 2xx 响应不得写入 10 分钟缓存，恢复后才缓存成功结果。</summary>
    [Fact]
    public async Task FailedPermissionResponsesAreNotCached()
    {
        var cache = new RecordingCache();
        var handler = new PermissionHandler
        {
            Allowed = true,
            StatusCode = HttpStatusCode.InternalServerError
        };
        var service = CreateService("https://permissions.example/check",
            new CallerIdentity("user-1", "JwtBearer", "secret-token"), handler, cache);

        Assert.False(await service.EnforceAsync("read", "roads", PolicyEffect.Allow));
        Assert.Empty(cache.Keys);
        Assert.Single(handler.Requests);

        handler.Exception = new HttpRequestException("network down");
        Assert.False(await service.EnforceAsync("read", "roads", PolicyEffect.Allow));
        Assert.Empty(cache.Keys);
        Assert.Equal(2, handler.Requests.Count);

        handler.Exception = null;
        handler.StatusCode = HttpStatusCode.OK;
        Assert.True(await service.EnforceAsync("read", "roads", PolicyEffect.Allow));
        var key = Assert.Single(cache.Keys);
        Assert.DoesNotContain("secret-token", key);
    }

    /// <summary>明确的拒绝结果属于可缓存的成功响应，后续请求不再调用外部接口。</summary>
    [Fact]
    public async Task SuccessfulDenyDecisionIsCached()
    {
        var cache = new RecordingCache();
        var handler = new PermissionHandler { Allowed = false };
        var service = CreateService("https://permissions.example/check",
            new CallerIdentity("user-1", "JwtBearer", "secret-token"), handler, cache);

        Assert.False(await service.EnforceAsync("read", "roads", PolicyEffect.Allow));
        Assert.False(await service.EnforceAsync("read", "roads", PolicyEffect.Allow));
        Assert.Single(handler.Requests);
        Assert.Single(cache.Keys);
    }

    /// <summary>诊断输出不得包含用户标识、令牌或网关身份原文。</summary>
    [Fact]
    public void CallerIdentityToStringRedactsCredentials()
    {
        var identity = new CallerIdentity("secret-user", "Token", "secret-token", "gateway-secret");
        var text = identity.ToString();

        Assert.DoesNotContain("secret-user", text);
        Assert.DoesNotContain("secret-token", text);
        Assert.DoesNotContain("gateway-secret", text);
        Assert.Contains("HasCredential = True", text);
    }

    private static PermissionService CreateService(string api, CallerIdentity identity, PermissionHandler handler,
        RecordingCache cache = null)
    {
        return new PermissionService(
            new Monitor(new PermissionOptions { PermissionApi = api }),
            new StaticAccessor(identity),
            NullLogger<PermissionService>.Instance,
            new Factory(handler),
            cache ?? new RecordingCache());
    }

    private sealed class Monitor(PermissionOptions value) : IOptionsMonitor<PermissionOptions>
    {
        public PermissionOptions CurrentValue => value;

        public PermissionOptions Get(string name) => value;

        public IDisposable OnChange(Action<PermissionOptions, string> listener) => null;
    }

    private sealed class StaticAccessor(CallerIdentity identity) : ICallerIdentityAccessor
    {
        public ValueTask<CallerIdentity> GetAsync() => ValueTask.FromResult(identity);
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, false);
    }

    private sealed class PermissionHandler : HttpMessageHandler
    {
        private readonly object _gate = new();

        public bool Allowed { get; set; }

        public HttpStatusCode StatusCode { get; set; } = HttpStatusCode.OK;

        public Exception Exception { get; set; }

        public List<RecordedRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var authorization = request.Headers.TryGetValues("Authorization", out var values)
                ? string.Join(",", values)
                : null;
            var gateway = request.Headers.TryGetValues("X-Userinfo", out var gatewayValues)
                ? string.Join(",", gatewayValues)
                : null;
            var internalCaller = request.Headers.TryGetValues("Internal-Caller", out var callerValues)
                ? string.Join(",", callerValues)
                : null;
            lock (_gate)
            {
                Requests.Add(new RecordedRequest(authorization, gateway, internalCaller));
            }

            if (Exception != null)
            {
                throw Exception;
            }

            await Task.CompletedTask;
            return new HttpResponseMessage(StatusCode)
            {
                Content = new StringContent(Allowed ? "[true]" : "[false]", Encoding.UTF8, "application/json")
            };
        }
    }

    private sealed record RecordedRequest(string Authorization, string GatewayIdentity, string InternalCaller);

    private sealed class RecordingCache : IMemoryCache
    {
        private readonly MemoryCache _inner = new(new MemoryCacheOptions());

        public List<string> Keys { get; } = [];

        public bool TryGetValue(object key, out object value) => _inner.TryGetValue(key, out value);

        public ICacheEntry CreateEntry(object key)
        {
            if (key is string text)
            {
                lock (Keys) Keys.Add(text);
            }

            return _inner.CreateEntry(key);
        }

        public void Remove(object key) => _inner.Remove(key);

        public void Dispose() => _inner.Dispose();
    }
}
