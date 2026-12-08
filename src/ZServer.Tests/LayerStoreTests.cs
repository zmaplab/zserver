using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using ZServer.Store;
using Xunit;
using ZMap.Source;
using ZMap.Style;
using ZMap.Source.ShapeFile;
using System.Linq;
using Microsoft.Extensions.Logging.Abstractions;
using NetTopologySuite.Geometries;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ZMap;
using ZMap.Source.Postgre;

namespace ZServer.Tests;

public class LayerStoreTests : BaseTests, IAsyncLifetime
{
    public Task InitializeAsync()
    {
        var provider = new FileJsonStoreProvider("layers.json", NullLogger<FileJsonStoreProvider>.Instance);
        return GetService<RefreshConfigService>().RefreshAsync(provider, NullLogger.Instance);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task LoadFromJson()
    {
        var json = JsonConvert.DeserializeObject(await File.ReadAllTextAsync("layers.json")) as JObject;
        var styleGroupStore = new StyleGroupStore();
        await styleGroupStore.RefreshAsync(new List<JObject> { json });
        var resourceGroupStore = new ResourceGroupStore();
        await resourceGroupStore.RefreshAsync(new List<JObject> { json });
        var sourceStore = new SourceStore();
        await sourceStore.RefreshAsync(new List<JObject> { json });
        var sldStore = new SldStore("sld-unconfigured-for-layer-tests");
        await sldStore.RefreshAsync(new List<JObject> { json });

        var store = new LayerStore(styleGroupStore, resourceGroupStore, sourceStore, sldStore);
        await store.RefreshAsync(new List<JObject> { json });

        var layer = await store.FindAsync("resourceGroup1", "berlin_db");
        var source = layer.Source as PostgreSource;
        Assert.NotNull(source);
        Assert.True(string.IsNullOrEmpty(source.Where));

        await Test1(store);
        await Test2(store);
        await Test3(store);
    }

    [Fact]
    public async Task ParallelTest()
    {
        var syncService = GetService<RefreshConfigService>();
        var configurationProvider = new FileJsonStoreProvider(
            "layers.json", NullLogger<FileJsonStoreProvider>.Instance);
        await syncService.RefreshAsync(configurationProvider, NullLogger.Instance);

        var list = Enumerable.Range(0, 10000).ToList();

        await Parallel.ForEachAsync(list, async (i, token) =>
        {
            var store = GetScopedService<ILayerStore>();
            await store.FindAsync("resourceGroup1", "berlin_db2");
            var layer = await store.FindAsync("resourceGroup1", "berlin_db");
            Assert.NotNull(layer);
            var source = layer.Source as PostgreSource;
            Assert.NotNull(source);
            Assert.True(string.IsNullOrEmpty(source.Where));
        });
    }

    [Fact]
    public async Task GetPgLayer()
    {
        var store = GetScopedService<ILayerStore>();
        await Test1(store);
    }

    private async Task Test1(ILayerStore store)
    {
        var layer = await store.FindAsync("resourceGroup1", "berlin_db");
        Assert.NotNull(layer);
        Assert.Equal("berlin_db", layer.Name);
        Assert.NotNull(layer.Envelope);
        Assert.Equal(112.8, layer.Envelope.MinX);
        Assert.Equal(120.1, layer.Envelope.MaxX);
        Assert.Equal(21.4, layer.Envelope.MinY);
        Assert.Equal(23.2, layer.Envelope.MaxY);

        Assert.Single(layer.Buffers);
        Assert.Equal(32, layer.Buffers[0].Size);

        Assert.NotNull(layer.Source);
        Assert.True(layer.Source is SpatialDatabaseSource);
        var source = (SpatialDatabaseSource)layer.Source;
        Assert.Equal("geom", source.Geometry);
        Assert.Equal("osmbuildings", source.Table);
        Assert.Equal("berlin_db", source.Name);
        Assert.Equal("User ID=postgres;Password=1qazZAQ!;Host=localhost;Port=5432;Database=berlin;Pooling=true;",
            source.ConnectionString);
        Assert.Equal(4326, source.Srid);

        Assert.NotNull(layer.StyleGroups);
        Assert.Single(layer.StyleGroups);
        Assert.Equal("style1", layer.StyleGroups.ElementAt(0).Name);
        Assert.Equal(500, layer.StyleGroups.ElementAt(0).MinZoom);
        Assert.Equal(128000, layer.StyleGroups.ElementAt(0).MaxZoom);
        Assert.Equal(ZoomUnits.Scale, layer.StyleGroups.ElementAt(0).ZoomUnit);

        Assert.Equal(3, layer.StyleGroups.ElementAt(0).Styles.Count);
        Assert.True(layer.StyleGroups.ElementAt(0).Styles.ElementAt(0) is FillStyle);
        Assert.True(layer.StyleGroups.ElementAt(0).Styles[1] is LineStyle);
        Assert.True(layer.StyleGroups.ElementAt(0).Styles[2] is TextStyle);
        var fillStyle = (FillStyle)layer.StyleGroups.ElementAt(0).Styles.ElementAt(0);
        var lineStyle = (LineStyle)layer.StyleGroups.ElementAt(0).Styles[1];
        var textStyle = (TextStyle)layer.StyleGroups.ElementAt(0).Styles[2];
        
        var feature = new Feature(new Point(0, 0), new Dictionary<string, dynamic>());

        Assert.True(fillStyle.Antialias);
        Assert.Equal(1, fillStyle.Opacity.Evaluate(feature));
        Assert.Equal("#3ed53e", fillStyle.Color.Evaluate(feature));

        Assert.Equal(1, lineStyle.Opacity.Evaluate(feature));
        Assert.Equal("#DC143C", lineStyle.Color.Evaluate(feature));

        Assert.Equal("city", textStyle.Label.Evaluate(feature));
        Assert.Equal("#008000", textStyle.Color.Evaluate(feature));
        Assert.Equal(2, textStyle.Font.Evaluate(feature).Count);
        Assert.Equal("Open Sans Regular", textStyle.Font.Evaluate(feature).ElementAt(0));
        Assert.Equal("Arial Unicode MS Regular", textStyle.Font.Evaluate(feature)[1]);
        Assert.Equal(16, textStyle.Size.Evaluate(feature));
    }

    [Fact]
    public async Task GetShapeFileLayer()
    {
        var store = GetScopedService<ILayerStore>();
        await Test2(store);
    }

    private async Task Test2(ILayerStore store)
    {
        var layer = await store.FindAsync("berlin_shp");
        Assert.NotNull(layer);
        Assert.Equal("berlin_shp", layer.Name);

        Assert.Equal(2, layer.Services.Count);
        Assert.Equal(ServiceType.WMS, layer.Services.ElementAt(0));
        Assert.Equal(ServiceType.WMTS, layer.Services.ElementAt(1));

        Assert.NotNull(layer.Source);
        Assert.True(layer.Source is ShapeFileSource);
        var source = (ShapeFileSource)layer.Source;
        Assert.Equal(4326, source.Srid);
        Assert.EndsWith("osmbuildings.shp", source.File);

        Assert.NotNull(layer.StyleGroups);
        Assert.Single(layer.StyleGroups);
        Assert.Equal("style1", layer.StyleGroups.ElementAt(0).Name);
        Assert.Equal(500, layer.StyleGroups.ElementAt(0).MinZoom);
        Assert.Equal(128000, layer.StyleGroups.ElementAt(0).MaxZoom);
        Assert.Equal(ZoomUnits.Scale, layer.StyleGroups.ElementAt(0).ZoomUnit);

        Assert.Equal(3, layer.StyleGroups.ElementAt(0).Styles.Count);
        Assert.True(layer.StyleGroups.ElementAt(0).Styles.ElementAt(0) is FillStyle);
        Assert.True(layer.StyleGroups.ElementAt(0).Styles[1] is LineStyle);
        Assert.True(layer.StyleGroups.ElementAt(0).Styles[2] is TextStyle);
        var fillStyle = (FillStyle)layer.StyleGroups.ElementAt(0).Styles.ElementAt(0);
        var lineStyle = (LineStyle)layer.StyleGroups.ElementAt(0).Styles[1];
        var textStyle = (TextStyle)layer.StyleGroups.ElementAt(0).Styles[2];
        var feature = new Feature(new Point(0, 0), new Dictionary<string, dynamic>());
        
        Assert.True(fillStyle.Antialias);
        Assert.Equal(1, fillStyle.Opacity.Evaluate(feature));
        Assert.Equal("#3ed53e", fillStyle.Color.Evaluate(feature));

        Assert.Equal(1, lineStyle.Opacity.Evaluate(feature));
        Assert.Equal("#DC143C", lineStyle.Color.Evaluate(feature));

        Assert.Equal("city", textStyle.Label.Evaluate(feature));
        Assert.Equal("#008000", textStyle.Color.Evaluate(feature));
        Assert.Equal(2, textStyle.Font.Evaluate(feature).Count);
        Assert.Equal("Open Sans Regular", textStyle.Font.Evaluate(feature).ElementAt(0));
        Assert.Equal("Arial Unicode MS Regular", textStyle.Font.Evaluate(feature)[1]);
        Assert.Equal(16, textStyle.Size.Evaluate(feature));
    }

    [Fact]
    public async Task GetAllLayer()
    {
        var store = GetScopedService<ILayerStore>();
        await Test3(store);
    }

    private async Task Test3(ILayerStore store)
    {
        var layers = await store.GetAllAsync();
        Assert.NotNull(layers);
        Assert.Equal(2, layers.Count);

        var pgLayer = layers.First(x => x.Name == "berlin_db");
        var shpLayer = layers.First(x => x.Name == "berlin_shp");
        Assert.Equal("berlin_db", pgLayer.Name);
        Assert.Equal("berlin_shp", shpLayer.Name);

        Assert.NotNull(pgLayer.Source);
        Assert.True(pgLayer.Source is SpatialDatabaseSource);
        var pgSource = (SpatialDatabaseSource)pgLayer.Source;
        Assert.Equal("geom", pgSource.Geometry);
        Assert.Equal("osmbuildings", pgSource.Table);
        Assert.Equal("User ID=postgres;Password=1qazZAQ!;Host=localhost;Port=5432;Database=berlin;Pooling=true;",
            pgSource.ConnectionString);
        Assert.Equal(4326, pgSource.Srid);

        Assert.NotNull(pgLayer.StyleGroups);
        Assert.Single(pgLayer.StyleGroups);
        Assert.Equal("style1", pgLayer.StyleGroups.ElementAt(0).Name);
        Assert.Equal(500, pgLayer.StyleGroups.ElementAt(0).MinZoom);
        Assert.Equal(128000, pgLayer.StyleGroups.ElementAt(0).MaxZoom);
        Assert.Equal(ZoomUnits.Scale, pgLayer.StyleGroups.ElementAt(0).ZoomUnit);

        Assert.Equal(3, pgLayer.StyleGroups.ElementAt(0).Styles.Count);
        Assert.True(pgLayer.StyleGroups.ElementAt(0).Styles.ElementAt(0) is FillStyle);
        Assert.True(pgLayer.StyleGroups.ElementAt(0).Styles[1] is LineStyle);
        Assert.True(pgLayer.StyleGroups.ElementAt(0).Styles[2] is TextStyle);
        var pgFillStyle = (FillStyle)pgLayer.StyleGroups.ElementAt(0).Styles.ElementAt(0);
        var pgLineStyle = (LineStyle)pgLayer.StyleGroups.ElementAt(0).Styles[1];
        var pgTextStyle = (TextStyle)pgLayer.StyleGroups.ElementAt(0).Styles[2];
        var pgFeature = new Feature(new Point(0, 0), new Dictionary<string, dynamic>());
        
        Assert.True(pgFillStyle.Antialias);
        Assert.Equal(1, pgFillStyle.Opacity.Evaluate(pgFeature));
        Assert.Equal("#3ed53e", pgFillStyle.Color.Evaluate(pgFeature));

        Assert.Equal(1, pgLineStyle.Opacity.Evaluate(pgFeature));
        Assert.Equal("#DC143C", pgLineStyle.Color.Evaluate(pgFeature));

        Assert.Equal("city", pgTextStyle.Label.Evaluate(pgFeature));
        Assert.Equal("#008000", pgTextStyle.Color.Evaluate(pgFeature));
        Assert.Equal(2, pgTextStyle.Font.Evaluate(pgFeature).Count);
        Assert.Equal("Open Sans Regular", pgTextStyle.Font.Evaluate(pgFeature).ElementAt(0));
        Assert.Equal("Arial Unicode MS Regular", pgTextStyle.Font.Evaluate(pgFeature)[1]);
        Assert.Equal(16, pgTextStyle.Size.Evaluate(pgFeature));

        Assert.Equal(2, shpLayer.Services.Count);
        Assert.Equal(ServiceType.WMS, shpLayer.Services.ElementAt(0));
        Assert.Equal(ServiceType.WMTS, shpLayer.Services.ElementAt(1));

        Assert.NotNull(shpLayer.Source);
        Assert.True(shpLayer.Source is ShapeFileSource);
        var source = (ShapeFileSource)shpLayer.Source;
        Assert.Equal(4326, source.Srid);
        Assert.EndsWith("osmbuildings.shp", source.File);

        Assert.NotNull(shpLayer.StyleGroups);
        Assert.Single(shpLayer.StyleGroups);
        Assert.Equal("style1", shpLayer.StyleGroups.ElementAt(0).Name);
        Assert.Equal(500, shpLayer.StyleGroups.ElementAt(0).MinZoom);
        Assert.Equal(128000, shpLayer.StyleGroups.ElementAt(0).MaxZoom);
        Assert.Equal(ZoomUnits.Scale, shpLayer.StyleGroups.ElementAt(0).ZoomUnit);

        Assert.Equal(3, shpLayer.StyleGroups.ElementAt(0).Styles.Count);
        Assert.True(shpLayer.StyleGroups.ElementAt(0).Styles.ElementAt(0) is FillStyle);
        Assert.True(shpLayer.StyleGroups.ElementAt(0).Styles[1] is LineStyle);
        Assert.True(shpLayer.StyleGroups.ElementAt(0).Styles[2] is TextStyle);
        var shpFillStyle = (FillStyle)shpLayer.StyleGroups.ElementAt(0).Styles.ElementAt(0);
        var shpLineStyle = (LineStyle)shpLayer.StyleGroups.ElementAt(0).Styles[1];
        var shpTextStyle = (TextStyle)shpLayer.StyleGroups.ElementAt(0).Styles[2];
        var shpFeature = new Feature(new Point(0, 0), new Dictionary<string, dynamic>());
        
        Assert.True(shpFillStyle.Antialias);
        Assert.Equal(1, shpFillStyle.Opacity.Evaluate(shpFeature));
        Assert.Equal("#3ed53e", shpFillStyle.Color.Evaluate(shpFeature));

        Assert.Equal(1, shpLineStyle.Opacity.Evaluate(shpFeature));
        Assert.Equal("#DC143C", shpLineStyle.Color.Evaluate(shpFeature));

        Assert.Equal("city", shpTextStyle.Label.Evaluate(shpFeature));
        Assert.Equal("#008000", shpTextStyle.Color.Evaluate(shpFeature));
        Assert.Equal(2, shpTextStyle.Font.Evaluate(shpFeature).Count);
        Assert.Equal("Open Sans Regular", shpTextStyle.Font.Evaluate(shpFeature).ElementAt(0));
        Assert.Equal("Arial Unicode MS Regular", shpTextStyle.Font.Evaluate(shpFeature)[1]);
        Assert.Equal(16, shpTextStyle.Size.Evaluate(shpFeature));
    }
}
