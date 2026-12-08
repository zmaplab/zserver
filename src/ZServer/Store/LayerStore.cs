using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using NetTopologySuite.Geometries;
using Newtonsoft.Json.Linq;
using ZMap;
using ZMap.Infrastructure;
using ZMap.Source;
using ZMap.Style;

namespace ZServer.Store;

public class LayerStore(
    IStyleGroupStore styleStore,
    IResourceGroupStore resourceGroupStore,
    ISourceStore sourceStore,
    ISldStore sldStore)
    : ILayerStore, IDisposable
{
    private static readonly ConcurrentDictionary<Type, List<PropertyInfo>> PropertyCache =
        new();

    private static readonly Lazy<ILogger> Logger = new(Log.CreateLogger<LayerStore>());

    private ConcurrentDictionary<string, Layer> _cache = new();

    public async Task RefreshAsync(List<JObject> configurations)
    {
        var sheetDefinitions = new Dictionary<string, JObject>(StringComparer.Ordinal);
        foreach (var configuration in configurations)
        {
            if (configuration["styleSheets"] is not { } sheets)
                continue;
            if (sheets is not JObject sheetObject)
                throw new ArgumentException("styleSheets must be an object.");
            foreach (var property in sheetObject.Properties())
            {
                if (string.IsNullOrWhiteSpace(property.Name) || property.Value is not JObject definition ||
                    !sheetDefinitions.TryAdd(property.Name, definition))
                    throw new ArgumentException($"Invalid or duplicate style sheet '{property.Name}'.");
            }
        }
        var next = new ConcurrentDictionary<string, Layer>();

        try
        {
            foreach (var configuration in configurations)
            {
                var sections = configuration.SelectToken("layers");
                if (sections == null)
                {
                    continue;
                }
                if (sections is not JObject)
                    throw new ArgumentException("layers must be an object.");

                foreach (var section in sections.Children<JProperty>())
                {
                    var name = section.Name;
                    if (string.IsNullOrWhiteSpace(name) || section.Value is not JObject)
                        throw new ArgumentException($"Invalid layer '{name}'.");
                    var resourceGroupName = section.Value["resourceGroup"]?.ToObject<string>();

                    var resourceGroup = string.IsNullOrWhiteSpace(resourceGroupName)
                        ? null
                        : await resourceGroupStore.FindAsync(resourceGroupName);
                    if (!string.IsNullOrWhiteSpace(resourceGroupName) && resourceGroup == null)
                        throw new ArgumentException($"Layer '{name}' references missing resource group '{resourceGroupName}'.");

                    var layer = await BindLayerAsync(name, section.Value as JObject, resourceGroup, sheetDefinitions);
                    if (layer == null)
                    {
                        continue;
                    }

                    if (!next.TryAdd(name, layer))
                    {
                        ResourceDisposal.DisposeSafely(layer.Source);
                        throw new ArgumentException($"Duplicate layer '{name}'.");
                    }
                }
            }
        }
        catch
        {
            foreach (var layer in next.Values)
                ResourceDisposal.DisposeSafely(layer.Source);
            throw;
        }

        Volatile.Write(ref _cache, next);
    }

    /// <summary>释放配置图层持有的数据源。</summary>
    public void Dispose()
    {
        foreach (var layer in _cache.Values)
            ResourceDisposal.DisposeSafely(layer.Source);
        _cache.Clear();
    }

    // public async Task Refresh(IEnumerable<IConfiguration> configurations)
    // {
    //     var existKeys = Cache.Keys.ToList();
    //     var keys = new List<string>();
    //
    //     foreach (var configuration in configurations)
    //     {
    //         var sections = configuration.GetSection("layers");
    //         foreach (var section in sections.GetChildren())
    //         {
    //             var resourceGroupName = section.GetValue<string>("resourceGroup");
    //
    //             var resourceGroup = string.IsNullOrWhiteSpace(resourceGroupName)
    //                 ? null
    //                 : await resourceGroupStore.FindAsync(resourceGroupName);
    //
    //             var layer = await BindLayerAsync(section, resourceGroup);
    //             if (layer == null)
    //             {
    //                 continue;
    //             }
    //
    //             keys.Add(layer.Name);
    //             Cache.AddOrUpdate(layer.Name, layer, (_, _) => layer);
    //         }
    //     }
    //
    //     var removedKeys = existKeys.Except(keys);
    //     foreach (var removedKey in removedKeys)
    //     {
    //         Cache.TryRemove(removedKey, out _);
    //     }
    // }

    public ValueTask<Layer> FindAsync(string layerName)
    {
        return Volatile.Read(ref _cache).TryGetValue(layerName, out var item)
            ? new ValueTask<Layer>(item.Clone())
            : new ValueTask<Layer>();
    }

    public async ValueTask<Layer> FindAsync(string resourceGroupName, string layerName)
    {
        if (string.IsNullOrEmpty(resourceGroupName))
        {
            return null;
        }

        var layer = await FindAsync(layerName);
        if (layer == null || layer.ResourceGroup?.Name != resourceGroupName)
        {
            ResourceDisposal.DisposeSafely(layer?.Source);
            return null;
        }

        return layer;
    }

    public ValueTask<List<Layer>> GetAllAsync()
    {
        var items = new List<Layer>();
        try
        {
            foreach (var layer in Volatile.Read(ref _cache).Values)
                items.Add(layer.Clone());
            return new ValueTask<List<Layer>>(items);
        }
        catch
        {
            foreach (var layer in items)
                ResourceDisposal.DisposeSafely(layer.Source);
            throw;
        }
    }

    public ValueTask<List<Layer>> GetListAsync(string resourceGroup)
    {
        var result = new List<Layer>();
        if (string.IsNullOrEmpty(resourceGroup))
        {
            return new ValueTask<List<Layer>>(result);
        }

        try
        {
            foreach (var value in Volatile.Read(ref _cache).Values)
            {
                if (value.ResourceGroup?.Name == resourceGroup)
                    result.Add(value.Clone());
            }
            return new ValueTask<List<Layer>>(result);
        }
        catch
        {
            foreach (var layer in result)
                ResourceDisposal.DisposeSafely(layer.Source);
            throw;
        }
    }

    // private async Task<Layer> BindLayerAsync(IConfigurationSection section,
    //     ResourceGroup resourceGroup)
    // {
    //     var services = section.GetSection("services").Get<HashSet<ServiceType>>();
    //     var sourceOrigin = await RestoreSourceAsync(resourceGroup?.Name, section.Key, section);
    //     if (sourceOrigin == null)
    //     {
    //         return null;
    //     }
    //
    //     var source = sourceOrigin.Clone();
    //     var styleGroups = await RestoreStyleGroupsAsync(section);
    //     var extent = section.GetSection("extent").Get<double[]>();
    //     Envelope envelope = null;
    //     if (extent is { Length: 4 })
    //     {
    //         envelope = new Envelope(extent[0], extent[1], extent[2], extent[3]);
    //     }
    //
    //     var layer = new Layer(resourceGroup, services, section.Key, source, styleGroups, envelope);
    //     section.Bind(layer);
    //     return layer;
    // }

    private async Task<Layer> BindLayerAsync(string name, JObject section,
        ResourceGroup resourceGroup, Dictionary<string, JObject> sheetDefinitions)
    {
        if (section == null)
        {
            return null;
        }

        var servicesToken = section["services"];
        var services = servicesToken == null
            ? new HashSet<ServiceType>()
            : servicesToken.ToObject<HashSet<ServiceType>>();
        var sourceOrigin = await RestoreSourceAsync(resourceGroup?.Name, name, section);
        if (sourceOrigin == null)
        {
            return null;
        }

        var source = sourceOrigin;
        try
        {
        var styleGroups = await RestoreStyleGroupsAsync(section, name);
        var extent = section["extent"]?.ToObject<double[]>();
        Envelope envelope = null;
        if (extent is { Length: 4 })
        {
            envelope = new Envelope(extent[0], extent[1], extent[2], extent[3]);
        }

        var layer = new Layer(resourceGroup, services, name, source, styleGroups, envelope)
        {
            Buffers = section["buffers"]?.ToObject<List<GridBuffer>>() ?? new List<GridBuffer>(),
            Enabled = section["enabled"]?.ToObject<bool>() ?? true
        };
        if (section["availableStyles"] is { } availableToken)
        {
            if (section["styleGroups"] is JArray { Count: > 0 })
                throw new ArgumentException($"Layer '{name}' cannot combine legacy styleGroups with availableStyles.");
            if (availableToken is not JArray available || available.Count == 0 ||
                available.Any(x => x.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)x)))
                throw new ArgumentException($"Layer '{name}' availableStyles must be a non-empty array of IDs.");
            var defaultId = section["defaultStyle"]?.Value<string>();
            var sheets = new List<StyleSheet>();
            foreach (var idToken in available)
            {
                var id = (string)idToken;
                if (!sheetDefinitions.TryGetValue(id, out var definition))
                    throw new ArgumentException($"Layer '{name}' references missing style sheet '{id}'.");
                if (definition["rules"] is not JArray rules ||
                    rules.Any(x => x.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)x)))
                    throw new ArgumentException($"Style sheet '{id}' rules must be an array of style group IDs.");
                var ruleSection = new JObject { ["styleGroups"] = rules.DeepClone() };
                sheets.Add(new StyleSheet(await RestoreStyleGroupsAsync(ruleSection, name),
                    id, definition["name"]?.Value<string>(), definition["description"]?.Value<string>()));
            }
            layer.ConfigureStyles(sheets, defaultId);
        }
        else if (section["defaultStyle"] != null)
            throw new ArgumentException($"Layer '{name}' specifies defaultStyle without availableStyles.");
        return layer;
        }
        catch
        {
            ResourceDisposal.DisposeSafely(source);
            throw;
        }
    }

    // private async Task<List<StyleGroup>> RestoreStyleGroupsAsync(IConfigurationSection section)
    // {
    //     var group = new List<StyleGroup>();
    //
    //     var styleNames = section.GetSection("styleGroups").Get<string[]>();
    //
    //     if (styleNames is { Length: > 0 })
    //     {
    //         foreach (var name in styleNames)
    //         {
    //             var styleGroup = await styleStore.FindAsync(name);
    //             if (styleGroup != null)
    //             {
    //                 group.Add(styleGroup.Clone());
    //             }
    //
    //             var sldStyleGroups = await sldStore.FindAsync(name);
    //             if (sldStyleGroups != null)
    //             {
    //                 group.AddRange(sldStyleGroups);
    //             }
    //         }
    //     }
    //
    //     return group;
    // }

    private async Task<List<StyleGroup>> RestoreStyleGroupsAsync(JObject section, string layerName)
    {
        var group = new List<StyleGroup>();

        var styleNames = section["styleGroups"]?.ToObject<string[]>();

        if (styleNames is not { Length: > 0 })
        {
            return group;
        }

        foreach (var name in styleNames)
        {
            var styleGroup = await styleStore.FindAsync(name);
            if (styleGroup != null)
            {
                group.Add(styleGroup.Clone());
            }

            var sldStyleGroups = await sldStore.FindAsync(name);
            if (styleGroup == null && sldStyleGroups == null)
                throw new InvalidOperationException($"Style reference '{name}' was not found.");
            if (styleGroup != null && sldStyleGroups != null)
                throw new InvalidOperationException($"Style reference '{name}' is ambiguous.");
            if (sldStyleGroups != null)
            {
                if (sldStyleGroups is SldStyleGroups { LayerName: { } target } &&
                    !string.Equals(target, layerName, StringComparison.Ordinal))
                    throw new InvalidOperationException($"SLD '{name}' targets layer '{target}', not '{layerName}'.");
                if (sldStyleGroups.Any(x => x.SldLayerName != null &&
                    !string.Equals(x.SldLayerName, layerName, StringComparison.Ordinal)))
                    throw new InvalidOperationException($"SLD '{name}' does not target layer '{layerName}'.");
                group.AddRange(sldStyleGroups.Select(x => x.Clone()));
            }
        }

        return group;
    }

    // private async Task<ISource> RestoreSourceAsync(string resourceGroup, string name, IConfigurationSection section)
    // {
    //     var sourceName = section.GetValue<string>("source");
    //     if (string.IsNullOrWhiteSpace(sourceName))
    //     {
    //         Logger.LogError("图层 {ResourceGroup}:{Name} 未配置数据源", resourceGroup, name);
    //         return null;
    //     }
    //
    //     var source = await sourceStore.FindAsync(sourceName);
    //     if (source == null)
    //     {
    //         Logger.LogError("图层 {ResourceGroup}:{Name} 的数据源 {SourceName} 不存在", resourceGroup, name, sourceName);
    //         return null;
    //     }
    //
    //     var properties = PropertyCache.GetOrAdd(source.GetType(), t =>
    //     {
    //         return t.GetProperties().Where(z => z.CanWrite)
    //             .ToList();
    //     });
    //
    //     foreach (var child in section.GetChildren())
    //     {
    //         if (!child.Key.StartsWith("source") || child.Key == "source")
    //         {
    //             continue;
    //         }
    //
    //         var propertyName = child.Key.Replace("source", string.Empty);
    //         var property = properties
    //             .FirstOrDefault(x => x.Name.Equals(propertyName, StringComparison.OrdinalIgnoreCase));
    //         if (property == null)
    //         {
    //             continue;
    //         }
    //
    //         var value = child.Get(property.PropertyType);
    //         if (value != null)
    //         {
    //             property.SetValue(source, value);
    //         }
    //     }
    //
    //     return source;
    // }

    private async Task<ISource> RestoreSourceAsync(string resourceGroup, string name, JObject section)
    {
        var sourceName = section["source"]?.ToObject<string>();
        if (string.IsNullOrEmpty(sourceName))
        {
            throw new ArgumentException($"layers.{name}.source: source is required.");
        }

        var source = await sourceStore.FindAsync(sourceName);
        if (source == null)
        {
            throw new ArgumentException($"layers.{name}.source: referenced source does not exist.");
        }

        try
        {
        source.Key = name;
        var properties = PropertyCache.GetOrAdd(source.GetType(), t =>
        {
            return t.GetProperties().Where(z => z.CanWrite)
                .ToList();
        });

        foreach (var child in section.Children<JProperty>())
        {
            if (!child.Name.StartsWith("source") || child.Name == "source")
            {
                continue;
            }

            var propertyName = child.Name.Replace("source", string.Empty);
            if (propertyName.Equals("ProfileId", StringComparison.OrdinalIgnoreCase) ||
                propertyName.Equals("FilePolicy", StringComparison.OrdinalIgnoreCase) ||
                propertyName.Equals("AllowedEndpoints", StringComparison.OrdinalIgnoreCase) ||
                propertyName.Equals("HttpClientFactory", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"layers.{name}.{child.Name}: physical resource policy cannot be overridden by a layer.");
            var property = properties
                .FirstOrDefault(x => x.Name.Equals(propertyName, StringComparison.OrdinalIgnoreCase));
            if (property == null)
            {
                throw new ArgumentException($"layers.{name}.{child.Name}: unsupported source override; migrate this field manually.");
            }

            var value = child.Value.ToObject(property.PropertyType);
            if (value != null)
            {
                property.SetValue(source, value);
            }
        }

        if (section.TryGetValue("definitionFilter", StringComparison.OrdinalIgnoreCase, out var definitionFilter))
        {
            if (source is not SpatialDatabaseSource database || source is not IValidatedSource validator ||
                definitionFilter.Type != JTokenType.String || string.IsNullOrWhiteSpace(definitionFilter.Value<string>()))
                throw new ArgumentException($"layers.{name}.definitionFilter: this source requires a supported fixed filter string.");

            var existingFilter = database.Where;
            database.Where = definitionFilter.Value<string>();
            try
            {
                validator.ValidateDefinition(true);
            }
            catch (ArgumentException exception)
            {
                throw new ArgumentException($"layers.{name}.definitionFilter: invalid or unsupported fixed filter.", exception);
            }
            database.Where = string.IsNullOrWhiteSpace(existingFilter)
                ? database.Where
                : existingFilter + " AND " + database.Where;
        }

        if (source is IValidatedSource validated)
        {
            try
            {
                validated.ValidateDefinition(true);
            }
            catch (ArgumentException exception)
            {
                var overrideName = "source" + exception.ParamName;
                var field = section.Properties().FirstOrDefault(p =>
                    p.Name.Equals(overrideName, StringComparison.OrdinalIgnoreCase))?.Name;
                var location = field == null ? $"sources.{sourceName}.{exception.ParamName?.ToLowerInvariant()}" :
                    $"layers.{name}.{field}";
                throw new ArgumentException($"{location}: invalid or unsupported dataset definition.", exception);
            }
        }
        return source;
        }
        catch
        {
            ResourceDisposal.DisposeSafely(source);
            throw;
        }
    }
}
