using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using ZMap.Permission;
using ZServer.Grains.Permission;
using ZServer.Interfaces.Permission;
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

        Assert.True(await service.EnforceAsync("roads"));
        Assert.Empty(handler.Requests);
    }

    /// <summary>配置接口后使用传播的令牌调用真实 HTTP 路径，并按真实响应允许或拒绝。</summary>
    [Fact]
    public async Task ConfiguredPermissionApiSendsPropagatedTokenAndUsesResponse()
    {
        var handler = new PermissionHandler { Allowed = true };
        var service = CreateService("https://permissions.example/check",
            new CallerIdentity("user-1", "JwtBearer", "secret-token"), handler);

        Assert.True(await service.EnforceAsync("roads"));
        var request = Assert.Single(handler.Requests);
        Assert.Equal("Bearer secret-token", request.Authorization);
        Assert.Equal("true", request.InternalCaller);
        using var payload = JsonDocument.Parse(request.Body);
        var rule = payload.RootElement[0];
        Assert.Equal("read", rule.GetProperty("Action").GetString());
        Assert.Equal("roads", rule.GetProperty("Resource").GetString());
        Assert.Equal("Allow", rule.GetProperty("PolicyEffect").GetString());

        handler.Allowed = false;
        Assert.False(await service.EnforceAsync("lakes"));
        Assert.Equal(2, handler.Requests.Count);
    }

    /// <summary>配置接口但缺少身份或凭据时必须拒绝，且不调用外部接口。</summary>
    [Fact]
    public async Task ConfiguredPermissionApiDeniesWithoutIdentity()
    {
        var handler = new PermissionHandler { Allowed = true };
        var noIdentity = CreateService("https://permissions.example/check", null, handler);
        Assert.False(await noIdentity.EnforceAsync("roads"));

        var noCredential = CreateService("https://permissions.example/check",
            new CallerIdentity("user-1", "GatewayBearer"), handler);
        Assert.False(await noCredential.EnforceAsync("roads"));
        Assert.Empty(handler.Requests);
    }

    /// <summary>独立 silo 只依赖共享 Orleans RequestContext 协议传播的身份即可完成授权。</summary>
    [Fact]
    public async Task OrleansRequestContextCarriesIdentityWithoutHttpContext()
    {
        Assert.Null(OrleansCallerContext.Read());
        using (OrleansCallerContext.Begin(new CallerIdentity("gateway-user", "GatewayBearer", null,
                   "base64-userinfo")))
        {
            var propagated = OrleansCallerContext.Read();
            Assert.NotNull(propagated);
            Assert.Equal("gateway-user", propagated.UserId);
            Assert.Equal("GatewayBearer", propagated.Scheme);
            Assert.Equal("base64-userinfo", propagated.GatewayIdentity);
            var identity = await new OrleansCallerIdentityAccessor().GetAsync();
            Assert.Equal(propagated, identity);

            var handler = new PermissionHandler { Allowed = true };
            var service = CreateService("https://permissions.example/check", identity, handler);
            Assert.True(await service.EnforceAsync("roads"));
            var request = Assert.Single(handler.Requests);
            Assert.Equal("base64-userinfo", request.GatewayIdentity);
        }

        Assert.Null(OrleansCallerContext.Read());
        Assert.Null(await new OrleansCallerIdentityAccessor().GetAsync());
    }

    /// <summary>用户标识和令牌不得以原文进入缓存键。</summary>
    [Fact]
    public async Task CredentialsAreHashedInCacheKeys()
    {
        var cache = new RecordingCache();
        var handler = new PermissionHandler { Allowed = true };
        var service = CreateService("https://permissions.example/check",
            new CallerIdentity("secret-user", "Token", "secret-token"), handler, cache);

        Assert.True(await service.EnforceAsync("roads"));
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

        Assert.False(await service.EnforceAsync("roads"));
        Assert.Empty(cache.Keys);
        Assert.Single(handler.Requests);

        handler.Exception = new HttpRequestException("network down");
        Assert.False(await service.EnforceAsync("roads"));
        Assert.Empty(cache.Keys);
        Assert.Equal(2, handler.Requests.Count);

        handler.Exception = null;
        handler.StatusCode = HttpStatusCode.OK;
        Assert.True(await service.EnforceAsync("roads"));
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

        Assert.False(await service.EnforceAsync("roads"));
        Assert.False(await service.EnforceAsync("roads"));
        Assert.Single(handler.Requests);
        Assert.Single(cache.Keys);
    }

    /// <summary>单资源授权将请求取消信号传递到外部 HTTP 请求。</summary>
    [Fact]
    public async Task SingleEnforcementPropagatesCancellationToExternalRequest()
    {
        var handler = new PermissionHandler { Allowed = true };
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.BeforeResponse = async cancellationToken =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        };
        var service = CreateService("https://permissions.example/check",
            new CallerIdentity("user-1", "JwtBearer", "secret-token"), handler);
        using var cancellation = new CancellationTokenSource();
        var call = service.EnforceAsync("roads", cancellation.Token).AsTask();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        Assert.Single(handler.Requests);

        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        handler.BeforeResponse = null;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.EnforceAsync("lakes", canceled.Token).AsTask());
        Assert.Single(handler.Requests);
    }

    /// <summary>批量授权把未缓存资源合并为单个请求，并按资源缓存明确结果。</summary>
    [Fact]
    public async Task BatchEnforcementUsesOneRequestAndCachesDecisions()
    {
        var cache = new RecordingCache();
        var handler = new PermissionHandler { Allowed = true };
        handler.DeniedResources.Add("lakes");
        var service = CreateService("https://permissions.example/check",
            new CallerIdentity("user-1", "JwtBearer", "secret-token"), handler, cache);

        var results = await service.EnforceBatchAsync(["roads", "lakes", "roads"]);

        Assert.Equal(2, results.Count);
        Assert.True(results["roads"]);
        Assert.False(results["lakes"]);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("Bearer secret-token", request.Authorization);
        Assert.Equal("true", request.InternalCaller);
        using var payload = JsonDocument.Parse(request.Body);
        Assert.Equal(2, payload.RootElement.GetArrayLength());
        Assert.Equal("roads", payload.RootElement[0].GetProperty("Resource").GetString());
        Assert.Equal("lakes", payload.RootElement[1].GetProperty("Resource").GetString());
        Assert.Equal(2, cache.Keys.Count);

        var cached = await service.EnforceBatchAsync(["roads", "lakes"]);
        Assert.True(cached["roads"]);
        Assert.False(cached["lakes"]);
        Assert.Single(handler.Requests);

        var mixed = await service.EnforceBatchAsync(["roads", "rivers"]);
        Assert.True(mixed["roads"]);
        Assert.True(mixed["rivers"]);
        var second = handler.Requests[1];
        using var secondPayload = JsonDocument.Parse(second.Body);
        Assert.Equal(1, secondPayload.RootElement.GetArrayLength());
        Assert.Equal("rivers", secondPayload.RootElement[0].GetProperty("Resource").GetString());
    }

    /// <summary>大量资源按有界批大小拆分请求，所有结果都被正确映射。</summary>
    [Fact]
    public async Task BatchEnforcementSplitsLargeResourceSets()
    {
        var handler = new PermissionHandler { Allowed = true };
        var service = CreateService("https://permissions.example/check",
            new CallerIdentity("user-1", "JwtBearer", "secret-token"), handler);
        var resources = Enumerable.Range(0, 300).Select(index => "resource-" + index).ToList();

        var results = await service.EnforceBatchAsync(resources);

        Assert.Equal(300, results.Count);
        Assert.All(resources, resource => Assert.True(results[resource]));
        Assert.Equal(2, handler.Requests.Count);
        using var first = JsonDocument.Parse(handler.Requests[0].Body);
        using var second = JsonDocument.Parse(handler.Requests[1].Body);
        Assert.Equal(256, first.RootElement.GetArrayLength());
        Assert.Equal(44, second.RootElement.GetArrayLength());
    }

    /// <summary>批量授权响应数量不足、过多或为空时整批拒绝且不缓存。</summary>
    /// <param name="responseLength">外部权限服务返回的结果数量。</param>
    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(0)]
    public async Task BatchEnforcementRejectsMismatchedResultCount(int responseLength)
    {
        var cache = new RecordingCache();
        var handler = new PermissionHandler { Allowed = true };
        handler.ResponseBodies.Enqueue(JsonSerializer.Serialize(
            Enumerable.Repeat(true, responseLength).ToArray()));
        var service = CreateService("https://permissions.example/check",
            new CallerIdentity("user-1", "JwtBearer", "secret-token"), handler, cache);

        var results = await service.EnforceBatchAsync(["roads", "lakes", "rivers"]);

        Assert.Equal(3, results.Count);
        Assert.All(results.Values, Assert.False);
        Assert.Empty(cache.Keys);
        Assert.Single(handler.Requests);
    }

    /// <summary>第二批响应异常时只拒绝并重试第二批，第一批已缓存结果继续生效。</summary>
    [Fact]
    public async Task BatchEnforcementSecondChunkFailureIsIsolatedFromFirstChunk()
    {
        var cache = new RecordingCache();
        var handler = new PermissionHandler { Allowed = true };
        handler.ResponseBodies.Enqueue(JsonSerializer.Serialize(Enumerable.Repeat(true, 256).ToArray()));
        handler.ResponseBodies.Enqueue("[true]");
        var service = CreateService("https://permissions.example/check",
            new CallerIdentity("user-1", "JwtBearer", "secret-token"), handler, cache);
        var resources = Enumerable.Range(0, 300).Select(index => "resource-" + index).ToList();

        var results = await service.EnforceBatchAsync(resources);

        Assert.Equal(300, results.Count);
        Assert.All(resources.Take(256), resource => Assert.True(results[resource]));
        Assert.All(resources.Skip(256), resource => Assert.False(results[resource]));
        Assert.Equal(256, cache.Keys.Count);
        Assert.Equal(2, handler.Requests.Count);

        var recovered = await service.EnforceBatchAsync(resources);
        Assert.All(resources, resource => Assert.True(recovered[resource]));
        Assert.Equal(3, handler.Requests.Count);
        using var retried = JsonDocument.Parse(handler.Requests[2].Body);
        Assert.Equal(44, retried.RootElement.GetArrayLength());
        Assert.Equal("resource-256", retried.RootElement[0].GetProperty("Resource").GetString());
        Assert.Equal(300, cache.Keys.Count);
    }

    /// <summary>批量授权缺少身份或凭据时统一拒绝且不访问外部接口。</summary>
    [Fact]
    public async Task BatchEnforcementDeniesWithoutIdentityOrCredential()
    {
        var handler = new PermissionHandler { Allowed = true };
        var noIdentity = CreateService("https://permissions.example/check", null, handler);
        var noIdentityResult = await noIdentity.EnforceBatchAsync(["roads", "lakes"]);
        Assert.All(noIdentityResult.Values, Assert.False);

        var noCredential = CreateService("https://permissions.example/check",
            new CallerIdentity("user-1", "GatewayBearer"), handler);
        var noCredentialResult = await noCredential.EnforceBatchAsync(["roads", "lakes"]);
        Assert.All(noCredentialResult.Values, Assert.False);
        Assert.Empty(handler.Requests);
    }

    /// <summary>批量授权失败按拒绝处理且不缓存，取消信号可以终止调用。</summary>
    [Fact]
    public async Task BatchEnforcementFailureIsNotCachedAndCancellationPropagates()
    {
        var cache = new RecordingCache();
        var handler = new PermissionHandler
        {
            Allowed = true,
            StatusCode = HttpStatusCode.InternalServerError
        };
        var service = CreateService("https://permissions.example/check",
            new CallerIdentity("user-1", "JwtBearer", "secret-token"), handler, cache);

        var failed = await service.EnforceBatchAsync(["roads", "lakes"]);
        Assert.All(failed.Values, Assert.False);
        Assert.Empty(cache.Keys);
        Assert.Single(handler.Requests);

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.EnforceBatchAsync(["rivers"], cancellation.Token));
        Assert.Single(handler.Requests);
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

        public HashSet<string> DeniedResources { get; } = new(StringComparer.Ordinal);

        public Queue<string> ResponseBodies { get; } = new();

        public HttpStatusCode StatusCode { get; set; } = HttpStatusCode.OK;

        public Exception Exception { get; set; }

        public Func<CancellationToken, Task> BeforeResponse { get; set; }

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
            var body = request.Content == null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            lock (_gate)
            {
                Requests.Add(new RecordedRequest(authorization, gateway, internalCaller, body));
            }

            if (Exception != null)
            {
                throw Exception;
            }

            if (BeforeResponse != null)
            {
                await BeforeResponse(cancellationToken);
            }
            string responseBody;
            lock (_gate)
            {
                if (ResponseBodies.Count > 0)
                {
                    responseBody = ResponseBodies.Dequeue();
                }
                else
                {
                    var decisions = new[] { Allowed };
                    if (!string.IsNullOrWhiteSpace(body))
                    {
                        try
                        {
                            using var payload = JsonDocument.Parse(body);
                            if (payload.RootElement.ValueKind == JsonValueKind.Array)
                            {
                                decisions = payload.RootElement.EnumerateArray()
                                    .Select(rule => Allowed && !DeniedResources.Contains(
                                        rule.TryGetProperty("Resource", out var resource)
                                            ? resource.GetString()
                                            : null))
                                    .ToArray();
                            }
                        }
                        catch (JsonException)
                        {
                        }
                    }

                    responseBody = JsonSerializer.Serialize(decisions);
                }
            }

            return new HttpResponseMessage(StatusCode)
            {
                Content = new StringContent(responseBody, Encoding.UTF8, "application/json")
            };
        }
    }

    private sealed record RecordedRequest(string Authorization, string GatewayIdentity, string InternalCaller, string Body);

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
