using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;
using Orleans.Runtime;
using Xunit;
using ZMap.Permission;
using ZServer.API;
using ZServer.Permission;
using ZServer.Store;

namespace ZServer.Tests;

/// <summary>通过真实 HTTP 控制器、Orleans grain 和外部权限 HTTP 响应验证允许/拒绝路径。</summary>
[Collection("Authorization integration")]
public class AuthorizationIntegrationTests
{
    private const string AllowToken = "allow-token-0000000000000000000000";
    private const string DenyToken = "deny-token-00000000000000000000000";

    /// <summary>WMTS/XYZ/WMS 在缓存前后都执行真实授权，未授权请求不返回像素。</summary>
    [Fact]
    public async Task ControllerAndGrainEnforcePermissionApi()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "auth-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var allowPrevious = Environment.GetEnvironmentVariable("ZSERVER_EnableAuthorization");
        var permissionPrevious = Environment.GetEnvironmentVariable("ZSERVER_permissionApi");
        var allowTokenPrevious = Environment.GetEnvironmentVariable("ZSERVER_tokens__0");
        var denyTokenPrevious = Environment.GetEnvironmentVariable("ZSERVER_tokens__1");
        Environment.SetEnvironmentVariable("ZSERVER_EnableAuthorization", "true");
        Environment.SetEnvironmentVariable("ZSERVER_permissionApi", "https://permissions.local/check");
        Environment.SetEnvironmentVariable("ZSERVER_tokens__0", AllowToken);
        Environment.SetEnvironmentVariable("ZSERVER_tokens__1", DenyToken);
        try
        {
            var handler = new PermissionHandler(AllowToken);
            using var factory = new AuthorizationFactory(handler);
            using var client = factory.CreateClient();
            var configuration = factory.Services.GetRequiredService<IConfiguration>();
            Assert.Equal("true", configuration["EnableAuthorization"]);
            Assert.Contains(AllowToken, configuration.GetSection("tokens").Get<HashSet<string>>());
            Assert.Equal("https://permissions.local/check",
                factory.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<PermissionOptions>>()
                    .CurrentValue.PermissionApi);
            var snapshots = factory.Services.GetRequiredService<ConfigurationSnapshots>();
            var cog = Path.Combine(AppContext.BaseDirectory, "fixtures", "tiny-cog.tif");
            var sourceFile = Path.Combine(directory, "tiny-cog.tif");
            File.Copy(cog, sourceFile, true);
            await snapshots.PublishAsync([JObject.Parse($$"""
            {
              "sourceSecurity": { "allowedFileRoots": ["{{directory.Replace("\\", "\\\\")}}"] },
              "sources": {
                "cog": {
                  "provider": "ZMap.Source.CloudOptimizedGeoTIFF.COGGeoTiffSource, ZMap.Source.CloudOptimizedGeoTIFF",
                  "file": "{{sourceFile.Replace("\\", "\\\\")}}"
                }
              },
              "layers": { "secured": { "source": "cog", "services": ["WMS", "WMTS"] } }
            }
            """)]);

            var map = "/wms?request=GetMap&layers=secured&styles=&srs=EPSG:3857&bbox=0,0,512,512" +
                      "&width=256&height=256&format=image/png&transparent=true";
            using var invalid = await client.GetAsync(map + "&z-tk=invalid");
            Assert.Equal(HttpStatusCode.Unauthorized, invalid.StatusCode);

            using var allowedMap = await client.GetAsync(map + "&z-tk=" + AllowToken);
            Assert.Equal(HttpStatusCode.OK, allowedMap.StatusCode);
            var allowedMapBody = await allowedMap.Content.ReadAsStringAsync();
            Assert.Contains(factory.Accessor.Seen,
                identity => identity != null && identity.UserId == AllowToken && identity.HasCredential);
            Assert.True(allowedMap.Content.Headers.ContentType?.MediaType == "image/png", allowedMapBody);

            using var lowerCaseMap = await client.GetAsync(map.Replace("request=GetMap", "request=getmap") +
                                                         "&z-tk=" + AllowToken);
            Assert.True(lowerCaseMap.Content.Headers.ContentType?.MediaType == "image/png",
                await lowerCaseMap.Content.ReadAsStringAsync());

            using var deniedMap = await client.GetAsync(map + "&z-tk=" + DenyToken);
            var deniedMapBody = await deniedMap.Content.ReadAsStringAsync();
            Assert.Contains("LayerNotDefined", deniedMapBody);
            Assert.DoesNotContain("secured", deniedMapBody);
            Assert.DoesNotContain("image/png", deniedMap.Content.Headers.ContentType?.MediaType ?? "");

            // 未授权时，不存在图层、未发布样式和非法过滤都必须与已存在图层返回同一错误。
            using var deniedMissing = await client.GetAsync(
                map.Replace("layers=secured", "layers=missing") + "&z-tk=" + DenyToken);
            var deniedMissingBody = await deniedMissing.Content.ReadAsStringAsync();
            Assert.Contains("LayerNotDefined", deniedMissingBody);
            Assert.DoesNotContain("missing", deniedMissingBody);

            using var deniedStyle = await client.GetAsync(
                map.Replace("styles=", "styles=not-published") + "&z-tk=" + DenyToken);
            var deniedStyleBody = await deniedStyle.Content.ReadAsStringAsync();
            Assert.Contains("LayerNotDefined", deniedStyleBody);
            Assert.DoesNotContain("StyleNotDefined", deniedStyleBody);

            using var deniedFilter = await client.GetAsync(map + "&Z_FILTER=" +
                                                          Uri.EscapeDataString(
                                                              """{"field":"id OR true","operator":"Equal","value":1}""") +
                                                          "&z-tk=" + DenyToken);
            var deniedFilterBody = await deniedFilter.Content.ReadAsStringAsync();
            Assert.Contains("LayerNotDefined", deniedFilterBody);
            Assert.DoesNotContain("FilterDefinedError", deniedFilterBody);

            var tile = "/wmts?layer=secured&style=&format=image/png&tileMatrixSet=EPSG:3857" +
                       "&tileMatrix=1&tileRow=0&tileCol=1";
            using var allowedTile = await client.GetAsync(tile + "&z-tk=" + AllowToken);
            var allowedTileBody = await allowedTile.Content.ReadAsStringAsync();
            Assert.True(allowedTile.Content.Headers.ContentType?.MediaType == "image/png", allowedTileBody);

            // 允许请求已经可能写入共享瓦片缓存；后续拒绝请求仍必须在读取缓存前失败。
            using var deniedTile = await client.GetAsync(tile + "&z-tk=" + DenyToken);
            var deniedTileBody = await deniedTile.Content.ReadAsStringAsync();
            Assert.Contains("LayerNotDefined", deniedTileBody);
            Assert.DoesNotContain("secured", deniedTileBody);

            using var deniedXyz = await client.GetAsync("/xyz/secured?x=0&y=0&z=0&z-tk=" + DenyToken);
            var deniedXyzBody = await deniedXyz.Content.ReadAsStringAsync();
            Assert.Contains("LayerNotDefined", deniedXyzBody);
            Assert.DoesNotContain("secured", deniedXyzBody);

            var featureInfo = "/wms?request=GetFeatureInfo&layers=secured&styles=&srs=EPSG:3857" +
                              "&bbox=0,0,512,512&width=256&height=256&x=10&y=10&featureCount=1&INFO_FORMAT=application/json";
            using var deniedInfo = await client.GetAsync(featureInfo + "&z-tk=" + DenyToken);
            var deniedInfoBody = await deniedInfo.Content.ReadAsStringAsync();
            Assert.Contains("LayerNotDefined", deniedInfoBody);
            Assert.DoesNotContain("secured", deniedInfoBody);

            using var unsupportedInfo = await client.GetAsync(
                featureInfo.Replace("INFO_FORMAT=application/json", "INFO_FORMAT=text/html") + "&z-tk=" + AllowToken);
            var unsupportedInfoBody = await unsupportedInfo.Content.ReadAsStringAsync();
            Assert.Contains("InvalidFormat", unsupportedInfoBody);
            Assert.DoesNotContain("\"features\"", unsupportedInfoBody);
            Assert.False(string.IsNullOrWhiteSpace(unsupportedInfoBody));

            using var tooManyFeatures = await client.GetAsync(
                featureInfo.Replace("featureCount=1", "featureCount=1001") + "&z-tk=" + AllowToken);
            Assert.Contains("InvalidFeatureCount", await tooManyFeatures.Content.ReadAsStringAsync());

            using var capabilities = await client.GetAsync("/wms?request=GetCapabilities&z-tk=" + AllowToken);
            Assert.Equal("application/vnd.ogc.wms_xml", capabilities.Content.Headers.ContentType?.MediaType);
            var capabilitiesXml = System.Xml.Linq.XDocument.Parse(await capabilities.Content.ReadAsStringAsync());
            Assert.Contains("secured", capabilitiesXml.ToString());
            Assert.Contains("secured-default", capabilitiesXml.ToString());

            using var deniedCapabilities = await client.GetAsync("/wms?request=GetCapabilities&z-tk=" + DenyToken);
            var deniedCapabilitiesXml = await deniedCapabilities.Content.ReadAsStringAsync();
            Assert.DoesNotContain("secured", deniedCapabilitiesXml);

            using var wmtsCapabilities = await client.GetAsync("/wmts?request=GetCapabilities&z-tk=" + AllowToken);
            Assert.Equal("application/xml", wmtsCapabilities.Content.Headers.ContentType?.MediaType);
            var wmtsXml = System.Xml.Linq.XDocument.Parse(await wmtsCapabilities.Content.ReadAsStringAsync());
            Assert.Contains("secured", wmtsXml.ToString());

            using var deniedWmtsCapabilities = await client.GetAsync("/wmts?request=GetCapabilities&z-tk=" + DenyToken);
            Assert.DoesNotContain("secured", await deniedWmtsCapabilities.Content.ReadAsStringAsync());

            Assert.NotEmpty(handler.AuthorizationHeaders);
            Assert.All(handler.AuthorizationHeaders, header =>
                Assert.True(header.EndsWith(AllowToken) || header.EndsWith(DenyToken)));
        }
        finally
        {
            Environment.SetEnvironmentVariable("ZSERVER_EnableAuthorization", allowPrevious);
            Environment.SetEnvironmentVariable("ZSERVER_permissionApi", permissionPrevious);
            Environment.SetEnvironmentVariable("ZSERVER_tokens__0", allowTokenPrevious);
            Environment.SetEnvironmentVariable("ZSERVER_tokens__1", denyTokenPrevious);
            Directory.Delete(directory, true);
        }
    }

    private sealed class AuthorizationFactory(PermissionHandler handler) : WebApplicationFactory<Program>
    {
        public RecordingAccessor Accessor => (RecordingAccessor)Services.GetRequiredService<ICallerIdentityAccessor>();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IJsonStoreProvider>();
                services.AddSingleton<IJsonStoreProvider>(new EmptyConfiguration());
                services.RemoveAll<ISldStore>();
                services.AddScoped<ISldStore>(_ => new SldStore("sld-unconfigured-for-auth-tests"));
                services.RemoveAll<ConfigurationSnapshots>();
                services.AddSingleton(provider => new ConfigurationSnapshots(provider,
                    () => new GridSetStore(), () => new SldStore("sld-unconfigured-for-auth-tests"),
                    (_, _) => Task.CompletedTask));
                services.RemoveAll<IHttpClientFactory>();
                services.AddSingleton<IHttpClientFactory>(new Factory(handler));
                services.RemoveAll<ICallerIdentityAccessor>();
                services.AddSingleton<ICallerIdentityAccessor>(provider => new RecordingAccessor(
                    new ZServer.API.Permission.AspNetCallerIdentityAccessor(
                        provider.GetRequiredService<Microsoft.AspNetCore.Http.IHttpContextAccessor>())));
            });
        }
    }

    private sealed class EmptyConfiguration : IJsonStoreProvider
    {
        public Task<List<JObject>> GetConfigurationAsync()
            => Task.FromResult(new List<JObject> { JObject.Parse("{}") });

        public void Check()
        {
        }
    }

    private sealed class RecordingAccessor(ICallerIdentityAccessor inner) : ICallerIdentityAccessor
    {
        private readonly object _gate = new();

        public List<CallerIdentity> Seen { get; } = [];

        public void Clear()
        {
            lock (_gate)
            {
                Seen.Clear();
            }
        }

        public async ValueTask<CallerIdentity> GetAsync()
        {
            var identity = await inner.GetAsync();
            lock (_gate)
            {
                Seen.Add(identity);
            }

            return identity;
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, false);
    }

    private sealed class PermissionHandler(string allowToken) : HttpMessageHandler
    {
        private readonly object _gate = new();

        public List<string> AuthorizationHeaders { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var authorization = request.Headers.TryGetValues("Authorization", out var values)
                ? string.Join(",", values)
                : "";
            lock (_gate)
            {
                AuthorizationHeaders.Add(authorization);
            }

            await Task.CompletedTask;
            var allowed = authorization.EndsWith(allowToken, StringComparison.Ordinal);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(allowed ? "[true]" : "[false]", Encoding.UTF8, "application/json")
            };
        }
    }
}
