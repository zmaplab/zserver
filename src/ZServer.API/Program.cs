using System;
using System.IO;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetTopologySuite.IO.Converters;
using Orleans.Configuration;
using Orleans.Dashboard;
using Serilog;
using ZMap.Infrastructure;
using ZMap.Permission;
using ZServer.API.Authentication;
using ZServer.API.Execution;
using ZServer.API.Features;
using ZServer.API.Filters;
using ZServer.API.Handlers;
using ZServer.API.Middlewares;
using ZServer.API.Permission;
using ZServer.Hosting;
using ZServer.Permission;
using ZServer.Silo;

namespace ZServer.API;

/// <summary>
/// 
/// </summary>
public class Program
{
    private static readonly string CrosPolicy = "___my_cors";

    /// <summary>
    /// 
    /// </summary>
    /// <param name="args"></param>
    public static async Task Main(string[] args)
    {
        ZServerHostingExtensions.InitializeRuntime();
        Utility.PrintInfo();

        // FixOrleansPublishSingleFileIssue();

        var app = CreateApp(args);

        ZServerHostingExtensions.InitializeLogging(
            app.Services.GetRequiredService<ILoggerFactory>());

        app.UseHealthChecks("/healthz", new HealthCheckOptions { Predicate = _ => false });
        app.UseHealthChecks("/readyz", new HealthCheckOptions
        {
            Predicate = registration => registration.Tags.Contains("configuration")
        });
        // app.UseResponseCompression();
        app.UseResponseCaching();

        app.UseRouting();
        app.UseCors(CrosPolicy);

        var healthCheckPath = Environment.GetEnvironmentVariable("HEALTH_CHECK_PATH") ?? "/healthz";
        app.UseHealthChecks(healthCheckPath, HealthCheckUtils.CreateHealthCheckOptions());

// 先认证
        app.UseAuthentication();
// 后授权
        app.UseAuthorization();
        app.UseCloudEvents();
        app.MapSubscribeHandler();
        app.MapControllers()
            .RequireCors(CrosPolicy);
        app.MapOrleansDashboard(routePrefix: "/dashboard")
            .AllowAnonymous();
        await app.RunAsync();
    }

    private static WebApplication CreateApp(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        if (File.Exists("conf/appsettings.json"))
        {
            builder.Configuration.AddJsonFile("conf/appsettings.json", optional: true, reloadOnChange: true);
        }

        builder.Configuration.AddEnvironmentVariables("ZSERVER_");
        builder.AddSubstitution();

        builder.WebHost.ConfigureKestrel((_, options) =>
        {
            // Handle requests up to 500 MB
            options.Limits.MaxRequestBodySize = 1024288000;
            options.Limits.KeepAliveTimeout = TimeSpan.FromMinutes(10);
            options.Limits.RequestHeadersTimeout = TimeSpan.FromMinutes(20);
        });


        EnvironmentVariables.OrleansHostIP =
            EnvironmentVariables.GetValue(builder.Configuration, "HOST_IP", "HostIP");

        builder.AddSerilog();
        builder.Host.UseSerilog();
        builder.Host.ConfigureSilo();

        // Add services to the container.
        // Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
        if (builder.Environment.IsDevelopment())
        {
            builder.Services.AddOpenApi();
        }

        var services = builder.Services;
        // 可选：启用OpenTelemetry追踪（如需可视化/导出TraceId）
        // 替换默认的 IHttpContextFactory, 创建后立即修改 启用OpenTelemetry 相关 Header 才能启作用
        services.AddSingleton<IHttpContextFactory, HttpContextFactory>();

        // 替换默认的 IHttpRequestIdentifierFeature
        services.AddTransient<IHttpRequestIdentifierFeature>(sp =>
        {
            // 获取原始 Feature（框架默认实现）
            var originalFeature = sp.GetRequiredService<HttpRequestIdentifierFeature>();
            // 注入依赖项
            var httpContextAccessor = sp.GetRequiredService<IHttpContextAccessor>();
            // 返回自定义 Feature
            return new TraceIdentifierFeature(originalFeature, httpContextAccessor);
        });

        services.AddControllers(x => { x.Filters.Add<GlobalExceptionFilter>(); })
            .AddJsonOptions(options => { options.JsonSerializerOptions.Converters.Add(new GeoJsonConverterFactory()); })
            .AddDapr();
        services.AddResponseCaching();
        services.AddRouting(x => { x.LowercaseUrls = true; });
        services.AddZServerRuntime(builder.Configuration);
        services.AddScoped<LocalMapRequestExecutor>();
        services.AddScoped<OrleansMapRequestExecutor>();
        services.AddScoped<IMapRequestExecutor>(provider =>
            provider.GetRequiredService<IOptions<ServerOptions>>().Value.WmsCluster
                ? provider.GetRequiredService<OrleansMapRequestExecutor>()
                : provider.GetRequiredService<LocalMapRequestExecutor>());
        services.AddScoped<WmsRequestHandler>();
        services.AddScoped<WmtsRequestHandler>();
        services.AddScoped<TileDispatcher>();
        services.Configure<ConsoleLifetimeOptions>(options => { options.SuppressStatusMessages = true; });
        services.Configure<ServerOptions>(builder.Configuration);
        services.Configure<ClusterOptions>("Orleans", builder.Configuration);
        services.AddCors(option =>
        {
            option.AddPolicy(CrosPolicy, policy =>
                policy.AllowAnyMethod()
                    .SetIsOriginAllowed(_ => true)
                    .AllowAnyHeader()
                    .WithExposedHeaders("x-suggested-filename")
                    .AllowCredentials().SetPreflightMaxAge(TimeSpan.FromDays(30))
            );
        });
        services.AddHttpContextAccessor();
        services.AddHttpClient();
        services.AddHealthChecks().AddCheck<ConfigurationHealthCheck>("configuration",
            tags: ["configuration"]);
        services.Configure<PermissionOptions>(builder.Configuration);
        services.TryAddSingleton<ICallerIdentityAccessor, AspNetCallerIdentityAccessor>();
        services.TryAddSingleton<IPermissionService, PermissionService>();

        var apiName = builder.Configuration["ApiName"];
        if (string.IsNullOrWhiteSpace(apiName))
        {
            apiName = "zserver-api";
        }

        builder.AddOtel(apiName);
        builder.AddApiAuthentication(apiName);

        return builder.Build();
    }
}