using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Xml.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetTopologySuite.Features;
using NetTopologySuite.Geometries;
using NetTopologySuite.IO;
using Newtonsoft.Json.Linq;
using ZMap.DynamicCompiler;
using ZMap.Infrastructure;
using ZServer.Store;
using Feature = ZMap.Feature;

namespace ZServer.Tests;

public abstract class BaseTests : IDisposable
{
    protected readonly Envelope Extent = new(-160.9, 105, -75, 103);
    private static readonly IServiceProvider Service;
    private ConfigurationSnapshots.SnapshotLease _configurationLease;
    private readonly object _leaseGate = new();

    static BaseTests()
    {
        CSharpDynamicCompiler.Load<NatashaDynamicCompiler>();
        var serviceCollection = new ServiceCollection();
        var configuration = GetConfiguration();
        serviceCollection.AddMemoryCache();
        serviceCollection.AddLogging(x => x.AddConsole());
        serviceCollection.AddZServer(configuration);
        serviceCollection.AddSingleton<IHttpClientFactory, FixtureHttpClientFactory>();
        serviceCollection.AddScoped<ISldStore>(_ => new SldStore("sld-unconfigured-for-layer-tests"));
        serviceCollection.Replace(ServiceDescriptor.Singleton(provider => new ConfigurationSnapshots(
            provider, () => new GridSetStore(), () => new SldStore("sld-unconfigured-for-layer-tests"),
            (_, _) => Task.CompletedTask)));
        serviceCollection.TryAddSingleton(configuration);
        serviceCollection.TryAddSingleton<RefreshConfigService>();
        Service = serviceCollection.BuildServiceProvider();
        var syncService = Service.GetRequiredService<RefreshConfigService>();
        var configurationProvider = Service.GetRequiredService<IJsonStoreProvider>();

        syncService.RefreshAsync(new TestFileConfigurationProvider(configurationProvider), NullLogger.Instance).GetAwaiter().GetResult();
    }

    internal sealed class FixtureHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new FixtureHttpHandler());
    }

    private sealed class FixtureHttpHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var xml = XDocument.Parse(WmtsTests.CapabilitiesXml);
            foreach (var element in xml.Descendants().Where(element => !element.HasElements))
                element.Value = element.Value.Trim();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(xml.ToString(SaveOptions.DisableFormatting))
            });
        }
    }

    // protected IRendererFactory GetRendererFactory()
    // {
    //     return GetScopedService<IRendererFactory>();
    // }

    private Feature ToDictionary(IFeature feature)
    {
        var dict = new Dictionary<string, object>();
        foreach (var name in feature.Attributes.GetNames())
        {
            dict.Add(name, feature.Attributes[name]);
        }

        return new Feature(feature.Geometry, dict);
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
        lock (_leaseGate)
        {
            _configurationLease ??= Service.GetRequiredService<ConfigurationSnapshots>().Acquire();
            var service = _configurationLease.Services.GetService<T>();
            return service is null ? Service.GetService<T>() : service;
        }
    }

    public void Dispose() => _configurationLease?.Dispose();

    protected T GetService<T>()
    {
        return Service.GetService<T>();
    }

    // 测试配置中的历史机器路径只在内存中映射到随测试发布的本地数据。
    internal sealed class TestFileConfigurationProvider(IJsonStoreProvider inner) : IJsonStoreProvider
    {
        public void Check() => inner.Check();

        public async Task<List<JObject>> GetConfigurationAsync()
        {
            var configurations = await inner.GetConfigurationAsync();
            if (configurations == null) return null;
            foreach (var configuration in configurations)
            {
                configuration["sourceSecurity"] = new JObject
                {
                    ["allowedFileRoots"] = new JArray(AppContext.BaseDirectory),
                    ["allowedRemoteEndpoints"] = new JArray("http://127.0.0.1:1/")
                };
                if (configuration["connectionProfiles"] is JObject profiles)
                {
                    foreach (var profile in profiles.Properties())
                    {
                        if (profile.Value is not JObject definition) continue;
                        definition["host"] = "127.0.0.1";
                        definition["database"] = "fixture";
                        definition["username"] = "fixture";
                        definition.Remove("passwordSecretRef");
                    }
                }
                if (configuration["sources"] is not JObject sources) continue;
                foreach (var source in sources.Properties())
                {
                    if (source.Value is JObject database &&
                        database.Value<string>("provider")?.Contains("PostgreSource", StringComparison.Ordinal) == true &&
                        database["connectionString"] != null)
                    {
                        database["connectionString"] = "Host=127.0.0.1;Database=fixture;Username=fixture;Timeout=1";
                    }
                    if (source.Value is JObject remote &&
                        remote.Value<string>("provider")?.Contains("RemoteWmtsSource", StringComparison.Ordinal) == true)
                    {
                        remote["url"] = "http://127.0.0.1:1/{0}/{1}/{2}";
                    }
                    if (source.Value is not JObject definition || definition["file"]?.Type != JTokenType.String)
                        continue;
                    var extension = Path.GetExtension(definition.Value<string>("file"));
                    if (extension.Equals(".shp", StringComparison.OrdinalIgnoreCase))
                    {
                        definition["file"] = Path.Combine(AppContext.BaseDirectory, "shapes", "osmbuildings.shp");
                    }
                    else if (extension.Equals(".tif", StringComparison.OrdinalIgnoreCase) ||
                             extension.Equals(".tiff", StringComparison.OrdinalIgnoreCase))
                    {
                        definition["file"] = Path.Combine(AppContext.BaseDirectory, "fixtures", "tiny-cog.tif");
                        definition["provider"] = "ZMap.Source.CloudOptimizedGeoTIFF.COGGeoTiffSource, ZMap.Source.CloudOptimizedGeoTIFF";
                    }
                }
                if (configuration["layers"] is JObject layers)
                {
                    foreach (var layer in layers.Properties())
                    {
                        if (layer.Value is not JObject definition) continue;
                        var sourceName = definition.Value<string>("source");
                        if (sourceName != null &&
                            sources[sourceName]?["provider"]?.Value<string>()?.Contains("ShapeFileSource", StringComparison.Ordinal) == true)
                        {
                            foreach (var key in new[] { "sourceTable", "sourceGeometry", "sourceId", "sourceWhere" })
                                definition.Remove(key);
                        }
                    }
                }
            }
            return configurations;
        }
    }
}
