using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json.Linq;
using ZMap;
using ZMap.Infrastructure;

namespace ZServer.Store;

public class LayerGroupStore(
    IResourceGroupStore resourceGroupStore,
    ILayerStore layerStore)
    : ILayerGroupStore, IDisposable
{
    private Dictionary<string, LayerGroup> _cache = new();
    private static readonly Lazy<ILogger> Logger = new(Log.CreateLogger<LayerGroupStore>());

    public async Task RefreshAsync(List<JObject> configurations)
    {
        var dict = new Dictionary<string, LayerGroup>();

        try
        {
            foreach (var configuration in configurations)
            {
                var sections = configuration.SelectToken("layerGroups");
                if (sections == null)
                {
                    continue;
                }
                if (sections is not JObject)
                    throw new ArgumentException("layerGroups must be an object.");

                foreach (var section in sections.Children<JProperty>())
                {
                    var name = section.Name;
                    var obj = section.Value as JObject;
                    if (string.IsNullOrWhiteSpace(name) || obj == null)
                        throw new ArgumentException($"Invalid layer group '{name}'.");

                    var resourceGroupName = obj["resourceGroup"]?.ToObject<string>();

                    var resourceGroup = string.IsNullOrWhiteSpace(resourceGroupName)
                        ? null
                        : await resourceGroupStore.FindAsync(resourceGroupName);
                    if (!string.IsNullOrWhiteSpace(resourceGroupName) && resourceGroup == null)
                        throw new ArgumentException($"Layer group '{name}' references missing resource group '{resourceGroupName}'.");
                    var servicesToken = obj["services"];
                    var services = servicesToken == null
                        ? new HashSet<ServiceType>()
                        : servicesToken.ToObject<HashSet<ServiceType>>();

                    var layerGroup = Activator.CreateInstance<LayerGroup>();
                    layerGroup.Services = services;
                    layerGroup.Enabled = obj["enabled"]?.ToObject<bool>() ?? true;
                    layerGroup.Name = name;
                    layerGroup.ResourceGroup = resourceGroup;
                    layerGroup.Layers = new List<Layer>();
                    dict.Add(name, layerGroup);
                    await RestoreAsync(layerGroup, obj);
                }
            }
        }
        catch
        {
            foreach (var group in dict.Values)
                foreach (var layer in group.Layers)
                    ResourceDisposal.DisposeSafely(layer.Source);
            throw;
        }

        _cache = dict;
    }

    // public async Task Refresh(IEnumerable<IConfiguration> configurations)
    // {
    //     var existKeys = Cache.Keys.ToList();
    //     var keys = new List<string>();
    //
    //     foreach (var configuration in configurations)
    //     {
    //         var sections = configuration.GetSection("layerGroups");
    //         foreach (var section in sections.GetChildren())
    //         {
    //             var resourceGroupName = section.GetValue<string>("resourceGroup");
    //
    //             var resourceGroup = string.IsNullOrWhiteSpace(resourceGroupName)
    //                 ? null
    //                 : await resourceGroupStore.FindAsync(resourceGroupName);
    //
    //             var layerGroup = Activator.CreateInstance<LayerGroup>();
    //             layerGroup.Services = section.GetSection("ogcWebServices").Get<HashSet<ServiceType>>();
    //             layerGroup.Name = section.Key;
    //             layerGroup.ResourceGroup = resourceGroup;
    //             layerGroup.Layers = new List<Layer>();
    //             await RestoreAsync(layerGroup, section);
    //
    //             keys.Add(layerGroup.Name);
    //             Cache.AddOrUpdate(layerGroup.Name, layerGroup, (_, _) => layerGroup);
    //         }
    //     }
    //
    //     var removedKeys = existKeys.Except(keys);
    //     foreach (var removedKey in removedKeys)
    //     {
    //         Cache.TryRemove(removedKey, out _);
    //     }
    // }

    public async ValueTask<LayerGroup> FindAsync(string resourceGroupName, string layerGroupName)
    {
        if (string.IsNullOrEmpty(resourceGroupName))
        {
            return null;
        }

        var layerGroup = await FindAsync(layerGroupName);

        if (layerGroup == null || layerGroup.ResourceGroup?.Name != resourceGroupName)
        {
            if (layerGroup != null)
                foreach (var layer in layerGroup.Layers)
                    ResourceDisposal.DisposeSafely(layer.Source);
            return null;
        }

        return layerGroup;
    }

    public ValueTask<LayerGroup> FindAsync(string layerGroupName)
    {
        return _cache.TryGetValue(layerGroupName, out var item)
            ? new ValueTask<LayerGroup>(item.Clone())
            : new ValueTask<LayerGroup>();
    }

    public ValueTask<List<LayerGroup>> GetAllAsync()
    {
        var items = new List<LayerGroup>();
        try
        {
            foreach (var group in _cache.Values)
                items.Add(group.Clone());
            return new ValueTask<List<LayerGroup>>(items);
        }
        catch
        {
            foreach (var group in items)
                foreach (var layer in group.Layers)
                    ResourceDisposal.DisposeSafely(layer.Source);
            throw;
        }
    }

    public ValueTask<List<LayerGroup>> GetListAsync(string resourceGroup)
    {
        var result = new List<LayerGroup>();
        if (string.IsNullOrEmpty(resourceGroup))
        {
            return new ValueTask<List<LayerGroup>>(result);
        }

        try
        {
            foreach (var value in _cache.Values)
            {
                if (value.ResourceGroup?.Name == resourceGroup)
                    result.Add(value.Clone());
            }
            return new ValueTask<List<LayerGroup>>(result);
        }
        catch
        {
            foreach (var group in result)
                foreach (var layer in group.Layers)
                    ResourceDisposal.DisposeSafely(layer.Source);
            throw;
        }
    }

    private async Task RestoreAsync(LayerGroup layerGroup, JObject section)
    {
        // List<string> 才能保持绘制顺序
        var layerNames = section["layers"]?.ToObject<List<string>>();
        if (layerNames != null)
        {
            foreach (var layerName in layerNames)
            {
                var parts = layerName.Split(':');
                Layer layer = null;
                switch (parts.Length)
                {
                    case 1:
                        layer = await layerStore.FindAsync(layerName);
                        break;
                    case 2:
                        layer = await layerStore.FindAsync(parts[0], parts[1]);
                        break;
                    default:
                        Logger.Value.LogError("图层组 {LayerGroupName} 中的图层 {LayerName} 不存在", layerGroup.Name, layerName);
                        break;
                }

                if (layer == null)
                    throw new ArgumentException($"Layer group '{layerGroup.Name}' references missing layer '{layerName}'.");
                layerGroup.Layers.Add(layer);
            }
        }
    }

    /// <summary>释放图层组中的配置图层数据源。</summary>
    public void Dispose()
    {
        foreach (var group in _cache.Values)
            foreach (var layer in group.Layers)
                ResourceDisposal.DisposeSafely(layer.Source);
        _cache.Clear();
    }

    // private async Task RestoreAsync(LayerGroup layerGroup, IConfigurationSection section)
    // {
    //     var layerNames = section.GetSection("layers").Get<HashSet<string>>();
    //     if (layerNames != null)
    //     {
    //         foreach (var layerName in layerNames)
    //         {
    //             var parts = layerName.Split(':');
    //             Layer layer = null;
    //             switch (parts.Length)
    //             {
    //                 case 1:
    //                     layer = await layerStore.FindAsync(null, layerName);
    //                     break;
    //                 case 2:
    //                     layer = await layerStore.FindAsync(parts[0], parts[1]);
    //                     break;
    //                 default:
    //                     Logger.LogError("图层组 {LayerGroupName} 中的图层 {LayerName} 不存在", layerGroup.Name, layerName);
    //                     break;
    //             }
    //
    //             if (layer != null)
    //             {
    //                 layerGroup.Layers.Add(layer);
    //             }
    //         }
    //     }
    // }
}
