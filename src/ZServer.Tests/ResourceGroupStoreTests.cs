using System.IO;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;
using ZMap.Source.Providers;
using ZServer.Model;
using ZServer.Secrets;

namespace ZServer.Tests;

/// <summary>验证旧 JSON 资源组经 V2 配置模型加载后的标识和描述。</summary>
public class ResourceGroupStoreTests
{
    /// <summary>资源组保留配置中的标识、名称及两条描述。</summary>
    /// <returns>异步配置验证任务。</returns>
    [Fact]
    public async Task LoadFromJson()
    {
        var model = await BuildModelAsync();
        using var sources = model.Sources;
        Assert.Equal(3, model.ResourceGroups.Count);
        Assert.Equal("default", model.ResourceGroups["default"].Name);
        Assert.Equal("resourceGroup1", model.ResourceGroups["resourceGroup1"].Name);
        Assert.Contains("This is my first resource group", model.ResourceGroups["resourceGroup1"].Description);
        Assert.Equal("resourceGroup2", model.ResourceGroups["resourceGroup2"].Name);
        Assert.Contains("This is my second resource group", model.ResourceGroups["resourceGroup2"].Description);
    }

    /// <summary>资源组按配置标识查找，未知标识不存在。</summary>
    /// <returns>异步配置验证任务。</returns>
    [Fact]
    public async Task FindByName()
    {
        var model = await BuildModelAsync();
        using var sources = model.Sources;
        Assert.True(model.ResourceGroups.TryGetValue("resourceGroup1", out var group));
        Assert.Equal("resourceGroup1", group.Id);
        Assert.Contains("This is my first resource group", group.Description);
        Assert.False(model.ResourceGroups.ContainsKey("missing"));
    }

    /// <summary>资源组集合包含配置文件中的全部标识。</summary>
    /// <returns>异步配置验证任务。</returns>
    [Fact]
    public async Task GetAll()
    {
        var model = await BuildModelAsync();
        using var sources = model.Sources;
        Assert.Equal(3, model.ResourceGroups.Count);
        Assert.Contains("default", model.ResourceGroups.Keys);
        Assert.Contains("resourceGroup1", model.ResourceGroups.Keys);
        Assert.Contains("resourceGroup2", model.ResourceGroups.Keys);
    }

    private static async Task<ConfigurationModel> BuildModelAsync()
    {
        var configuration = JObject.Parse(await File.ReadAllTextAsync("layers.json"));
        var groups = new JObject { ["resourceGroups"] = configuration["resourceGroups"]?.DeepClone() };
        var store = new ConfigurationModelStore([new WmtsSourceProvider()], new EnvironmentSecretResolver());
        return await store.BuildAsync([groups]);
    }
}
