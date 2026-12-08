using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using ZServer.Store;
using Xunit;
using ZMap.Source.Postgre;

namespace ZServer.Tests;

/// <summary>验证图层组配置加载、查询及并发读取。</summary>
public class LayerGroupStoreTests : BaseTests, IAsyncLifetime
{
    /// <summary>在每个测试开始前加载图层组测试配置。</summary>
    /// <returns>配置刷新任务。</returns>
    public Task InitializeAsync()
    {
        return RefreshAsync();
    }

    /// <summary>完成测试清理。</summary>
    /// <returns>已完成的任务。</returns>
    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    private Task RefreshAsync()
    {
        var provider = new FileJsonStoreProvider("layers.json", NullLogger<FileJsonStoreProvider>.Instance);
        return GetService<RefreshConfigService>().RefreshAsync(provider, NullLogger.Instance);
    }

    [Fact]
    public async Task ParallelTest()
    {
        var list = Enumerable.Range(0, 10000).ToList();

        await Parallel.ForEachAsync(list, async (i, token) =>
        {
            var store = GetScopedService<ILayerGroupStore>();
            var layerGroup = await store.FindAsync("resourceGroup1", "berlin_group");
            var layer = layerGroup.Layers.First(x => x.Name == "berlin_db");

            var source = layer.Source as PostgreSource;
            Assert.NotNull(source);
            Assert.True(string.IsNullOrEmpty(source.Where));
        });
    }

    [Fact]
    public async Task FindByName()
    {
        var store = GetScopedService<ILayerGroupStore>();
        var layerGroup = await store.FindAsync("berlin_group");
        Assert.NotNull(layerGroup);
        Assert.Equal("berlin_group", layerGroup.Name);
        Assert.True(layerGroup.Enabled);

        var shpLayer = layerGroup.Layers[0];
        var pgLayer = layerGroup.Layers[1];
        Assert.Equal("berlin_shp", shpLayer.Name);
        Assert.Equal("berlin_db", pgLayer.Name);
        Assert.Equal("resourceGroup1", layerGroup.ResourceGroup.Name);
        Assert.Contains("This is my first resource group", layerGroup.ResourceGroup.Description);
    }

    [Fact]
    public async Task GetAll()
    {
        var store = GetScopedService<ILayerGroupStore>();

        var layerGroups = await store.GetAllAsync();
        Assert.NotNull(layerGroups);
        Assert.Equal(2, layerGroups.Count);
        var berlinGroup = layerGroups.First(x => x.Name == "berlin_group");
        var berlinGroup2 = layerGroups.First(x => x.Name == "berlin_group2");

        Assert.Equal("resourceGroup1", berlinGroup.ResourceGroup.Name);
        Assert.Contains("This is my first resource group", berlinGroup.ResourceGroup.Description);
        Assert.Equal("resourceGroup2", berlinGroup2.ResourceGroup.Name);
        Assert.Contains("This is my second resource group", berlinGroup2.ResourceGroup.Description);
    }
}
