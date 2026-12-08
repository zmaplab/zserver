using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using ZMap;
using ZMap.Infrastructure;
using ZMap.Ogc;

namespace ZServer.Store;

public class LayerQueryService(
    ILayerGroupStore layerGroupStore,
    ILayerStore layerStore,
    IStyleGroupStore styleStore)
    : ILayerQueryService
{
    private static readonly Lazy<ILogger> Logger = new(Log.CreateLogger<LayerQueryService>());

    /// <summary>
    /// 传入错误图层名称时，返回的图层列表为空
    /// </summary>
    /// <param name="queryLayerRequests"></param>
    /// <param name="traceIdentifier"></param>
    /// <returns></returns>
    public async Task<LayerQueryResult> GetLayersAsync(
        List<LayerQuery> queryLayerRequests, string traceIdentifier)
    {
        var list = new List<Layer>();
        var queryIndices = new List<int>();
        var hashSet = new HashSet<string>();
        var owned = new HashSet<Layer>(ReferenceEqualityComparer.Instance);

        var count = 0;
        try
        {
        for (var i = 0; i < queryLayerRequests.Count; ++i)
        {
            var layerQuery = queryLayerRequests[i];
            if (layerQuery.ResourceGroup == null)
            {
                var layer = await layerStore.FindAsync(layerQuery.Layer);
                if (layer != null)
                {
                    owned.Add(layer);
                    await SetStyle(layer, layerQuery.Style);
                    if (TryAdd(hashSet, list, layer))
                    {
                        count++;
                        continue;
                    }

                    queryIndices.Add(i);
                    count++;
                    continue;
                }

                Logger.Value.LogError("[{TraceIdentifier}] 图层 {Layer} 不存在", traceIdentifier, layerQuery.Layer);
                break;
            }

            // 先查图层组
            var layerGroup = await layerGroupStore.FindAsync(layerQuery.ResourceGroup, layerQuery.Layer);
            if (layerGroup != null)
            {
                foreach (var layer in layerGroup.Layers)
                    owned.Add(layer);
                foreach (var layer in layerGroup.Layers)
                {
                    await SetStyle(layer, layerQuery.Style);
                    if (TryAdd(hashSet, list, layer))
                    {
                        count++;
                        continue;
                    }

                    queryIndices.Add(i);
                    count++;
                }
            }
            else
            {
                var layer = await layerStore.FindAsync(layerQuery.ResourceGroup, layerQuery.Layer);
                if (layer != null)
                {
                    owned.Add(layer);
                    await SetStyle(layer, layerQuery.Style);
                    if (TryAdd(hashSet, list, layer))
                    {
                        count++;
                        continue;
                    }

                    queryIndices.Add(i);
                    count++;
                }
                else
                {
                    Logger.Value.LogError("[{TraceIdentifier}] 图层 {ResourceGroup}:{Layer} 不存在", traceIdentifier,
                        layerQuery.ResourceGroup, layerQuery.Layer);
                    break;
                }
            }
        }

        var result = new LayerQueryResult(list, count, queryIndices);
        foreach (var layer in list)
            owned.Remove(layer);
        return result;
        }
        finally
        {
            foreach (var layer in owned)
                ResourceDisposal.DisposeSafely(layer.Source);
        }
    }

    private async Task SetStyle(Layer layer, string styleName)
    {
        if (!string.IsNullOrEmpty(styleName))
        {
            var style = await styleStore.FindAsync(styleName);
            if (style != null)
            {
                layer.SetStyle(style);
            }
        }
    }

    private bool TryAdd(ISet<string> hashSet, ICollection<Layer> list, Layer layer)
    {
        if (!hashSet.Add(layer.Name))
        {
            return true;
        }

        list.Add(layer);
        return false;

        // if (layer.Source is not IVectorSource vectorSource)
        // {
        //     return;
        // }
        //
        // if (layerQuery.Arguments == null || !layerQuery.Arguments.ContainsKey(
        //                                      Defaults.AdditionalFilter)
        //                                  || layerQuery.Arguments[Defaults.AdditionalFilter] == null)
        // {
        //     return;
        // }

        // var filter = layerQuery.Arguments[Defaults.AdditionalFilter].ToString();
        // vectorSource.Filter = filter;
    }
}
