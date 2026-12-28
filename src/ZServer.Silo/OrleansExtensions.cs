using System;
using System.Data;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using Dapper;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Orleans.Configuration;
using Orleans.Dashboard;
using Orleans.Hosting;
using ZMap.Infrastructure;
using ZServer.Grains.Configuration;

namespace ZServer.Silo;

public static class OrleansExtensions
{
    public static IHostBuilder ConfigureSilo(this IHostBuilder hostBuilder)
    {
        hostBuilder.UseOrleans(ConfigureSilo);
        return hostBuilder;
    }

    private static void ConfigureSilo(HostBuilderContext context, ISiloBuilder siloBuilder)
    {
        var enableDashboard =
            EnvironmentVariables.GetValue(context.Configuration, "ClusterDashboard", "Orleans:Dashboard");

        siloBuilder.AddMemoryGrainStorageAsDefault();
        siloBuilder.ConfigureServices(services =>
        {
            services.TryAddSingleton<IConfigurationCoordinator, OrleansConfigurationCoordinator>();
        });
        var logger = Log.CreateLogger("OrleansExtensions");

        if ("true".Equals(enableDashboard, StringComparison.OrdinalIgnoreCase))
        {
            siloBuilder.AddDashboard();
        }

        if ("true".Equals(context.Configuration["standalone"], StringComparison.OrdinalIgnoreCase))
        {
            siloBuilder.UseLocalhostClustering(59910, 59911, null, "zserver", "zserver");
            siloBuilder.UseInMemoryReminderService();
            siloBuilder.AddMemoryGrainStorage("ConfigurationStorage",
                new Action<MemoryGrainStorageOptions>(_ => { }));

            logger.LogInformation(
                $"Standalone: true, API: {EnvironmentVariables.Port}, Dashboard: {enableDashboard}");
            return;
        }

        var connectString = EnvironmentVariables.GetValue(context.Configuration, "ClusterConnectionString",
            "Orleans:ConnectionString");
        var invariant = EnvironmentVariables.GetValue(context.Configuration, "ClusterInvariant", "Orleans:Invariant");
        var siloName = EnvironmentVariables.GetValue(context.Configuration, "ClusterSiloName", "Orleans:SiloName");
        var clusterId = EnvironmentVariables.GetValue(context.Configuration, "ClusterId", "Orleans:ClusterId");
        var serviceId = EnvironmentVariables.GetValue(context.Configuration, "ClusterServiceId", "Orleans:ServiceId");
        var siloPort =
            int.Parse(EnvironmentVariables.GetValue(context.Configuration, "ClusterSiloPort", "Orleans:SiloPort"));
        var gatewayPort =
            int.Parse(EnvironmentVariables.GetValue(context.Configuration, "ClusterGatewayPort",
                "Orleans:GatewayPort"));

        logger.LogInformation(
            $"Standalone: false, Invariant: {invariant}, SiloName: {siloName}, ClusterId: {clusterId}, ServiceId: {serviceId}, SiloPort: {siloPort}, GatewayPort: {gatewayPort}, API: {EnvironmentVariables.Port}, Dashboard: {enableDashboard}");
        var assembly = Assembly.Load($"{invariant}");

        var scriptPath = $"{invariant}.sql";
        if (!File.Exists(scriptPath))
        {
            throw new FileNotFoundException("Invariant sql is missing");
        }

        var sql = File.ReadAllText(scriptPath);

        var connectionType =
            assembly.GetTypes().FirstOrDefault(x => x.IsAssignableTo(typeof(IDbConnection)));
        if (connectionType == null)
        {
            throw new ArgumentException("Invariant driver's connection type is missing");
        }

        using var conn =
            Activator.CreateInstance(connectionType, connectString) as IDbConnection;
        if (conn == null)
        {
            throw new ArgumentException("无法创建数据库连接");
        }

        conn.Execute(sql);

        siloBuilder.UseAdoNetClustering(options =>
        {
            options.ConnectionString = connectString;
            options.Invariant = invariant;
        });
        siloBuilder.UseAdoNetReminderService(options =>
        {
            options.ConnectionString = connectString;
            options.Invariant = invariant;
        });
        // 仅 ConfigurationGrain 持久化配置版本、内容与管理权租约；瓦片等其它 Grain 继续无状态运行。
        siloBuilder.AddAdoNetGrainStorage("ConfigurationStorage",
            new Action<AdoNetGrainStorageOptions>(options =>
            {
                options.ConnectionString = connectString;
                options.Invariant = invariant;
            }));
        siloBuilder.Configure<SiloOptions>(options => options.SiloName = siloName)
            .Configure<ClusterOptions>(options =>
            {
                options.ClusterId = clusterId;
                options.ServiceId = serviceId;
            })
            .Configure<EndpointOptions>(options =>
            {
                options.SiloPort = siloPort;
                options.GatewayPort = gatewayPort;

                var hostIp = EnvironmentVariables.OrleansHostIP;
                IPAddress ipAddress;
                if (string.IsNullOrWhiteSpace(hostIp))
                {
                    var ips = Dns.GetHostAddresses(Dns.GetHostName());
                    ipAddress = ips.FirstOrDefault(x =>
                        x.AddressFamily == AddressFamily.InterNetwork
                        && !Equals(x, IPAddress.Loopback)
                        && !Equals(x, IPAddress.Any)
                        && !Equals(x, IPAddress.Broadcast)
                        && !Equals(x, IPAddress.None));
                }
                else
                {
                    ipAddress = IPAddress.Parse(hostIp);
                }

                options.AdvertisedIPAddress = ipAddress;
                options.SiloListeningEndpoint = new IPEndPoint(IPAddress.Any, options.SiloPort);
                options.GatewayListeningEndpoint = new IPEndPoint(IPAddress.Any, options.GatewayPort);
            });

    }
}