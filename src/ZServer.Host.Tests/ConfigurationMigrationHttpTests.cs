using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Encodings.Web;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Newtonsoft.Json.Linq;
using Xunit;
using ZServer.API.Controllers;

namespace ZServer.Host.Tests;

/// <summary>验证认证开启时匿名迁移接口的 HTTP 契约。</summary>
public class ConfigurationMigrationHttpTests
{
    private const string Route = "/api/v1.0/tools/migrate-config";
    private const string Input = """
        {"sources":{"db":{"provider":"postgis","connectionString":"Host=db;Password=secret"}},
         "styleGroups":{"base":{"styles":[{"type":"fill","color":"#ff0000"}]}},
         "layers":{"roads":{"source":"db","sourceTable":"roads","styleGroups":["base"]}}}
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnonymousRawAndUploadedJsonReturnPlainText(bool upload)
    {
        await using var app = await CreateServerAsync();
        using var client = app.GetTestClient();
        using var protectedResponse = await client.GetAsync("/protected");
        Assert.Equal(HttpStatusCode.Unauthorized, protectedResponse.StatusCode);

        using HttpContent content = upload
            ? new MultipartFormDataContent { { new StringContent(Input, Encoding.UTF8, "application/json"), "file", "old.json" } }
            : new StringContent(Input, Encoding.UTF8, "application/json");
        using var response = await client.PostAsync(Route, content);
        var responseText = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, responseText);
        var output = JObject.Parse(responseText);
        Assert.Equal("text/plain", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("roads__source", (string)output["layers"]["roads"]["source"]);
        Assert.Equal("Host=db;Password=secret", (string)output["sources"]["roads__source"]["connectionString"]);
    }

    [Fact]
    public async Task InvalidConfigurationReturnsSafePlainText()
    {
        await using var app = await CreateServerAsync();
        using var client = app.GetTestClient();
        using var content = new StringContent(
            """{"sources":{"s":{"connectionString":"Password=secret"}},"layers":{"roads":{"source":"missing"}}}""",
            Encoding.UTF8, "application/json");
        using var response = await client.PostAsync(Route, content);
        var error = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("text/plain", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("layers.roads.source", error);
        Assert.DoesNotContain("secret", error);
    }

    [Fact]
    public async Task OversizedJsonIsRejectedAsPlainText()
    {
        await using var app = await CreateServerAsync();
        using var client = app.GetTestClient();
        using var content = new StringContent(new string('x', 4 * 1024 * 1024 + 1),
            Encoding.UTF8, "application/json");
        using var response = await client.PostAsync(Route, content);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal("text/plain", response.Content.Headers.ContentType?.MediaType);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("""{"sources":{},"sources":{}}""")]
    public async Task InvalidJsonReturnsPlainText(string json)
    {
        await using var app = await CreateServerAsync();
        using var client = app.GetTestClient();
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await client.PostAsync(Route, content);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("text/plain", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("JSON", await response.Content.ReadAsStringAsync());
    }

    private static async Task<WebApplication> CreateServerAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddControllers().AddApplicationPart(typeof(ConfigurationMigrationController).Assembly);
        builder.Services.AddAuthentication("test")
            .AddScheme<AuthenticationSchemeOptions, NoIdentityHandler>("test", _ => { });
        builder.Services.AddAuthorization(options =>
            options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
        var app = builder.Build();
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        app.MapGet("/protected", () => "protected").RequireAuthorization();
        await app.StartAsync();
        return app;
    }

    private sealed class NoIdentityHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() =>
            Task.FromResult(AuthenticateResult.NoResult());
    }
}
