using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetTopologySuite.Features;
using NetTopologySuite.Geometries;
using NetTopologySuite.IO;
using ZMap.DynamicCompiler;
using ZMap.Engine.Runtime;
using ZMap.Infrastructure;
using ZMap.Source.CloudOptimizedGeoTIFF;
using ZMap.Source.Postgre;
using ZMap.Source.Wmts;
using ZMap.Source.ShapeFile;
using ZMap.Configuration;
using ZServer.Secrets;
using ZServer.Store;
using ZServer.Tests.Shared;
using Feature = ZMap.Feature;

namespace ZServer.Tests;

public abstract class BaseTests : IDisposable
{
    protected readonly Envelope Extent = new(-160.9, 105, -75, 103);
    private static readonly IServiceProvider Service;

    static BaseTests()
    {
        CSharpDynamicCompiler.Load<NatashaDynamicCompiler>();
        var serviceCollection = new ServiceCollection();
        var configuration = GetConfiguration();
        serviceCollection.AddMemoryCache();
        serviceCollection.AddLogging(x => x.AddConsole());
        serviceCollection.AddZServer(configuration);
        var httpClientFactory = new FixtureHttpClientFactory();
        serviceCollection.AddSingleton<IHttpClientFactory>(httpClientFactory);
        var snapshots = new TestRuntimeSnapshots(async (configurations, version, sldFiles, cancellationToken) =>
        {
            var modelStore = new ConfigurationModelStore(
                [
                    new PostgreSourceProvider(), new ShapeFileSourceProvider(),
                    new CogSourceProvider(), new WmtsSourceProvider()
                ],
                new EnvironmentSecretResolver(),
                new SourceRemoteClient(httpClientFactory));
            var model = await modelStore.BuildAsync(configurations, cancellationToken, sldFiles);
            try
            {
                return new RuntimeSnapshotBuilder().Build(model, version);
            }
            catch
            {
                ResourceDisposal.DisposeSafely(model.Sources);
                throw;
            }
        });
        serviceCollection.AddSingleton<IRuntimeSnapshotManager>(snapshots);
        serviceCollection.AddSingleton<IRuntimeSnapshotFactory>(snapshots);
        serviceCollection.TryAddSingleton(configuration);
        serviceCollection.Replace(ServiceDescriptor.Singleton(provider =>
            new RefreshConfigService(provider, "sld-unconfigured-for-layer-tests")));
        Service = serviceCollection.BuildServiceProvider();
        var syncService = Service.GetRequiredService<RefreshConfigService>();
        var configurationProvider = Service.GetRequiredService<IJsonStoreProvider>();

        syncService.RefreshAsync(new TestConfigurationProvider(configurationProvider), NullLogger.Instance).GetAwaiter()
            .GetResult();
    }

    protected List<Feature> GetFeatures()
    {
        var c = GetGeometries("polygons.json");
        return c.Select(ToDictionary).ToList();
    }

    protected List<Feature> GetFeatures(string path)
    {
        var c = GetGeometries(path);
        return c.Select(ToDictionary).ToList();
    }

    protected BaseTests()
    {
        if (!Directory.Exists("images"))
        {
            Directory.CreateDirectory("images");
        }
    }

    private FeatureCollection GetGeometries(string path)
    {
        var json = File.ReadAllText(path);
        var reader = new GeoJsonReader();
        var collection = reader.Read<FeatureCollection>(json);
        return collection;
    }

    private FeatureCollection GetMultiLine()
    {
        var json = File.ReadAllText("polygons.json");
        var reader = new GeoJsonReader();
        var collection = reader.Read<FeatureCollection>(json);
        return collection;
    }

    private static IConfiguration GetConfiguration()
    {
        var builder = new ConfigurationBuilder();
        builder.AddJsonFile("appsettings.json");
        return builder.Build();
    }

    protected T GetScopedService<T>()
    {
        return Service.GetService<T>();
    }

    public void Dispose()
    {
    }

    protected T GetService<T>()
    {
        return Service.GetService<T>();
    }

    private Feature ToDictionary(IFeature feature)
    {
        var dict = new Dictionary<string, object>();
        foreach (var name in feature.Attributes.GetNames())
        {
            dict.Add(name, feature.Attributes[name]);
        }

        return new Feature(feature.Geometry, dict);
    }
}