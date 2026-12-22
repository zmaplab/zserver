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
using ZMap.Source.CloudOptimizedGeoTIFF;
using ZMap.Source.Postgre;
using ZMap.Source.Providers;
using ZMap.Source.ShapeFile;
using ZMap.Store;
using ZServer.Model;
using ZServer.Runtime;
using ZServer.Secrets;
using ZServer.Store;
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
        serviceCollection.AddSingleton<IHttpClientFactory, FixtureHttpClientFactory>();
        serviceCollection.AddSingleton<IGridSetStore, GridSetStore>();
        serviceCollection.AddSingleton(provider => new RuntimeSnapshots(
            async (configurations, version, sldFiles, cancellationToken) =>
            {
                var modelStore = new ConfigurationModelStore(
                    [new PostgreSourceProvider(), new ShapeFileSourceProvider(),
                        new CogSourceProvider(), new WmtsSourceProvider()],
                    new EnvironmentSecretResolver(), provider.GetRequiredService<IHttpClientFactory>());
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
        serviceCollection.TryAddSingleton(configuration);
        serviceCollection.Replace(ServiceDescriptor.Singleton(provider =>
            new RefreshConfigService(provider, "sld-unconfigured-for-layer-tests")));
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
        return Service.GetService<T>();
    }

    public void Dispose() { }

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
                        // V2 候选会发现所有数据源；把历史 PostGIS 测试源映射到随测试发布的本地 ShapeFile，
                        // 避免测试依赖外部 PostgreSQL，同时保留生产 PostGIS 的真实发现校验。
                        var shapePath = Path.Combine(AppContext.BaseDirectory, "shapes", "osmbuildings.shp");
                        database["provider"] = "ZMap.Source.ShapeFile.ShapeFileSource, ZMap.Source.ShapeFile";
                        database["file"] = shapePath;
                        database["uri"] = shapePath;
                        database["format"] = "shapefile";
                        foreach (var key in new[] { "connectionString", "profile", "connectionProfileId", "table",
                                                   "tableOrView", "schema", "geometry", "geometryColumn", "id", "idColumn",
                                                   "properties", "sourceSrid", "srid" })
                            database.Remove(key);
                    }
                    if (source.Value is JObject remote &&
                        remote.Value<string>("provider")?.Contains("RemoteWmtsSource", StringComparison.Ordinal) == true)
                    {
                        // 将历史远端 WMTS 配置转换成测试能力文档中实际声明的固定数据集。
                        // 生产 Provider 仍严格要求这些字段，测试夹具不能用不完整占位 URL 绕过校验。
                        remote.Remove("endpointProfileId");
                        remote.Remove("profile");
                        remote.Remove("connectionProfileId");
                        remote["protocol"] = "wmts";
                        remote["layer"] = "vec";
                        remote["style"] = "default";
                        remote["matrixSet"] = "w";
                        remote["format"] = "tiles";
                        remote["url"] =
                            "http://127.0.0.1:1/wmts?service=GetTile&TILEMATRIXSET=w&LAYER=vec&STYLE=default&FORMAT=tiles&TileMatrix={0}&TileRow={1}&TileCol={2}";
                    }
                    if (source.Value is not JObject definition)
                        continue;
                    var fileToken = definition["file"] ?? definition["uri"];
                    if (fileToken?.Type != JTokenType.String) continue;
                    var extension = Path.GetExtension(fileToken.Value<string>());
                    if (extension.Equals(".shp", StringComparison.OrdinalIgnoreCase))
                    {
                        var path = Path.Combine(AppContext.BaseDirectory, "shapes", "osmbuildings.shp");
                        definition["file"] = path;
                        definition["uri"] = path;
                    }
                    else if (extension.Equals(".tif", StringComparison.OrdinalIgnoreCase) ||
                             extension.Equals(".tiff", StringComparison.OrdinalIgnoreCase))
                    {
                        var path = Path.Combine(AppContext.BaseDirectory, "fixtures", "tiny-cog.tif");
                        definition["file"] = path;
                        definition["uri"] = path;
                        definition["provider"] = "ZMap.Source.CloudOptimizedGeoTIFF.COGGeoTiffSource, ZMap.Source.CloudOptimizedGeoTIFF";
                    }
                }
                if (configuration["layers"] is JObject layers)
                {
                    foreach (var layer in layers.Properties())
                    {
                        if (layer.Value is not JObject definition) continue;
                        if (definition["extent"] is JToken extent &&
                            (extent is not JArray array || array.Count != 4 ||
                             array.Any(value => value.Type is not (JTokenType.Integer or JTokenType.Float))))
                            definition.Remove("extent");
                        var sourceName = definition.Value<string>("source");
                        if (sourceName != null &&
                            sources[sourceName]?["provider"]?.Value<string>()?.Contains("ShapeFileSource", StringComparison.Ordinal) == true)
                        {
                            foreach (var key in new[] { "sourceTable", "sourceGeometry", "sourceId", "sourceWhere",
                                                       "sourceSRID", "sourceProperties" })
                                definition.Remove(key);
                        }
                    }
                }
            }
            return configurations;
        }
    }
}
