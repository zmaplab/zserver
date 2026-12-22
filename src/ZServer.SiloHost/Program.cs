using System.IO;
using System.Net.Http;
using Microsoft.Extensions.Hosting;
using System.Text;
using System.Threading.Tasks;
using System.Runtime.CompilerServices;
using Dapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NetTopologySuite;
using NetTopologySuite.Geometries;
using NetTopologySuite.Geometries.Implementation;
using RemoteConfiguration.Json.Aliyun;
using Serilog;
using ZMap;
using ZMap.DynamicCompiler;
using ZMap.Infrastructure;
using ZMap.Permission;
using ZMap.Source;
using ZMap.Source.CloudOptimizedGeoTIFF;
using ZMap.Source.Postgre;
using ZMap.Source.ShapeFile;
using ZMap.Source.Providers;
using ZMap.Renderer.SkiaSharp.Utilities;
using ZServer.Grains.Permission;
using ZServer.Permission;
using ZServer.Silo;
using ZServer.Model;
using ZServer.Runtime;
using ZServer.Secrets;
using ZServer.Store;
using Log = Serilog.Log;

[assembly: InternalsVisibleTo("ZServer.Tests")]

namespace ZServer.SiloHost;

public static class Program
{
    private static IConfiguration _configuration;

    public static Task Main(string[] args)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        NtsGeometryServices.Instance = new NtsGeometryServices(
            CoordinateArraySequenceFactory.Instance,
            PrecisionModel.Floating.Value,
            4490, GeometryOverlay.Legacy, new CoordinateEqualityComparer());
        FontUtility.Load();
        CSharpDynamicCompiler.Load<NatashaDynamicCompiler>();
        DefaultTypeMap.MatchNamesWithUnderscores = true;

        if (!Directory.Exists("cache"))
        {
            Directory.CreateDirectory("cache");
        }

        return CreateHostBuilder(args).RunConsoleAsync();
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
                services.AddZServer(context.Configuration);
                services.AddHttpClient();
                services.AddSingleton<ISecretResolver, EnvironmentSecretResolver>();
                services.AddSingleton<RuntimeSnapshots>(provider =>
                    new RuntimeSnapshots(async (configurations, version, sldFiles, cancellationToken) =>
                    {
                        var modelStore = new ConfigurationModelStore(
                            [new PostgreSourceProvider(), new ShapeFileSourceProvider(),
                                new CogSourceProvider(), new WmtsSourceProvider()],
                            provider.GetRequiredService<ISecretResolver>(),
                            provider.GetRequiredService<IHttpClientFactory>());
                        var model = await modelStore.BuildAsync(configurations, cancellationToken, sldFiles);
                        try
                        {
                            var gridSets = new GridSetStore();
                            await gridSets.RefreshAsync(configurations);
                            return new RuntimeSnapshotBuilder().Build(model, version, gridSets);
                        }
                        catch
                        {
                            ResourceDisposal.DisposeSafely(model.Sources);
                            throw;
                        }
                    }));
                services.Configure<PermissionOptions>(context.Configuration);
                services.AddSingleton<ICallerIdentityAccessor, OrleansCallerIdentityAccessor>();
                services.AddSingleton<IPermissionService, PermissionService>();
            })
            .ConfigureSilo()
            .UseSerilog();
    }
}
