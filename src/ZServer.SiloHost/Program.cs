using System.IO;
using Microsoft.Extensions.Hosting;
using System.Threading.Tasks;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RemoteConfiguration.Json.Aliyun;
using Serilog;
using ZMap.Permission;
using ZServer.Grains.Permission;
using ZServer.Hosting;
using ZServer.Permission;
using ZServer.Silo;
using Log = Serilog.Log;

[assembly: InternalsVisibleTo("ZServer.Tests")]
[assembly: InternalsVisibleTo("ZServer.Host.Tests")]

namespace ZServer.SiloHost;

public static class Program
{
    private static IConfiguration _configuration;

    public static async Task Main(string[] args)
    {
        ZServerHostingExtensions.InitializeRuntime();
        using var host = CreateHostBuilder(args).UseConsoleLifetime().Build();
        ZServerHostingExtensions.InitializeLogging(
            host.Services.GetRequiredService<ILoggerFactory>());
        await host.RunAsync();
    }

    /// <summary>构建独立 silo 主机，加载配置并注册快照和协议服务。</summary>
    /// <param name="args">主机命令行参数。</param>
    /// <returns>尚未启动的主机构建器。</returns>
    internal static IHostBuilder CreateHostBuilder(string[] args)
    {
        return new HostBuilder()
            .ConfigureHostConfiguration(x =>
            {
                x.AddEnvironmentVariables();
                x.AddCommandLine(args);
            })
            .ConfigureAppConfiguration(builder =>
            {
                builder.AddEnvironmentVariables();

                if (File.Exists("conf/serilog.json"))
                {
                    builder.AddJsonFile("conf/serilog.json",
                        optional: true, reloadOnChange: true);
                }

                if (File.Exists("conf/appsettings.json"))
                {
                    builder.AddJsonFile("conf/appsettings.json",
                        optional: true, reloadOnChange: true);
                }

                var configuration = builder.Build();
                // 加载 remote configuration 配置
                if (!string.IsNullOrWhiteSpace(configuration["RemoteConfiguration:Endpoint"]))
                {
                    builder.AddAliyunJsonFile(source =>
                    {
                        source.Endpoint = configuration["RemoteConfiguration:Endpoint"];
                        source.BucketName = configuration["RemoteConfiguration:BucketName"];
                        source.AccessKeyId = configuration["RemoteConfiguration:AccessKeyId"];
                        source.AccessKeySecret = configuration["RemoteConfiguration:AccessKeySecret"];
                        source.Key = configuration["RemoteConfiguration:Key"];
                    });
                }

                builder.AddCommandLine(args);
                builder.AddEnvironmentVariables("ZSERVER_");

                _configuration = builder.Build();

                EnvironmentVariables.OrleansHostIP = EnvironmentVariables.GetValue(_configuration, "ORLEANS_HOST_IP");
                Log.Logger = new LoggerConfiguration().ReadFrom.Configuration(builder.Build()).CreateLogger();
            })
            .ConfigureServices((context, services) =>
            {
                services.AddZServerRuntime(context.Configuration);
                services.AddHttpClient();
                services.Configure<PermissionOptions>(context.Configuration);
                services.AddSingleton<ICallerIdentityAccessor, OrleansCallerIdentityAccessor>();
                services.AddSingleton<IPermissionService, PermissionService>();
            })
            .ConfigureSilo()
            .UseSerilog();
    }
}
