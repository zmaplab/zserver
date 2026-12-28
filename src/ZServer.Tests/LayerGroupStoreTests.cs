using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using ZMap.DynamicCompiler;
using ZMap.Engine.Runtime;
using ZMap.Infrastructure;
using ZMap.Source.ShapeFile;
using ZMap.Configuration;
using ZServer.Secrets;
using ZServer.Store;
using ZServer.Tests.Shared;

namespace ZServer.Tests;

/// <summary>验证旧图层组配置在 V2 运行时中的成员、资源组和并发读取。</summary>
public class LayerGroupStoreTests
{
    /// <summary>大量并发读取同一运行时组时，成员绑定保持稳定且没有额外固定过滤。</summary>
    /// <returns>并发验证任务。</returns>
    [Fact]
    public async Task ParallelTest()
    {
        using var snapshot = await BuildSnapshotAsync();
        await Parallel.ForEachAsync(Enumerable.Range(0, 10000), (index, cancellationToken) =>
        {
            var group = snapshot.Groups["berlin_group"];
            var layer = group.Layers.Single(item => item.Name == "berlin_db");
            Assert.Equal("berlin_db", layer.DataBinding.SourceId);
        Assert.True(string.IsNullOrEmpty(layer.DataBinding.FixedFilter));
            return ValueTask.CompletedTask;
        });
    }

    /// <summary>图层组保留启用状态、成员顺序及资源组描述。</summary>
    /// <returns>配置验证任务。</returns>
    [Fact]
    public async Task FindByName()
    {
        using var snapshot = await BuildSnapshotAsync();
        var group = snapshot.Groups["berlin_group"];
        Assert.Equal("berlin_group", group.Name);
        Assert.True(group.Enabled);
        Assert.Equal(new[] { "berlin_shp", "berlin_db" }, group.Layers.Select(layer => layer.Name));
        Assert.Equal("resourceGroup1", group.ResourceGroup.Name);
        Assert.Contains("This is my first resource group", group.ResourceGroup.Description);
    }

    /// <summary>两个图层组分别关联配置中的资源组。</summary>
    /// <returns>配置验证任务。</returns>
    [Fact]
    public async Task GetAll()
    {
        using var snapshot = await BuildSnapshotAsync();
        Assert.Equal(2, snapshot.Groups.Count);
        var first = snapshot.Groups["berlin_group"];
        var second = snapshot.Groups["berlin_group2"];
        Assert.Equal("resourceGroup1", first.ResourceGroup.Name);
        Assert.Contains("This is my first resource group", first.ResourceGroup.Description);
        Assert.Equal("resourceGroup2", second.ResourceGroup.Name);
        Assert.Contains("This is my second resource group", second.ResourceGroup.Description);
    }

    /// <summary>从本地 ShapeFile 夹具构建旧配置对应的运行时快照。</summary>
    /// <returns>调用方负责释放的运行时快照。</returns>
    internal static async Task<RuntimeSnapshot> BuildSnapshotAsync()
    {
        CSharpDynamicCompiler.Load<NatashaDynamicCompiler>();
        var files = new FileJsonStoreProvider("layers.json", NullLogger<FileJsonStoreProvider>.Instance);
        var configurations = await new TestConfigurationProvider(files).GetConfigurationAsync();
        var store = new ConfigurationModelStore([new ShapeFileSourceProvider()], new EnvironmentSecretResolver());
        var model = await store.BuildAsync(configurations);
        return new RuntimeSnapshotBuilder().Build(model, 1);
    }
}
