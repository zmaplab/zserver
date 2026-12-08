using System.Net.Http;

namespace ZMap.Ogc.Wmts;

public class WmtsService(
    IGraphicsServiceProvider graphicsServiceProvider,
    ILayerQueryService layerQueryService,
    IPermissionService permissionService,
    IHttpClientFactory httpClientFactory,
    IGridSetStore gridSetStore)
{
    private static readonly Lazy<ILogger> Logger = new(Log.CreateLogger<WmtsService>());

    public async ValueTask<MapResult> GetTileAsync(string layers, string styles,
        string format,
        string tileMatrixSet, string tileMatrix, int tileRow,
        int tileCol, string zFilter, IDictionary<string, object> arguments)
    {
        var traceIdentifier = arguments.GetTraceIdentifier();
        string displayUrl = null;
        List<Layer> layerList = null;

        try
        {
            if (string.IsNullOrEmpty(layers))
            {
                displayUrl = GetTileDisplayUrl(traceIdentifier, layers, styles, format, tileMatrixSet, tileMatrix,
                    tileRow, tileCol, zFilter);
                Logger.Value.LogError("{Url}, no layers have been requested", displayUrl);
                return new MapResult(Stream.Null, "LayerNotDefined", "No layers have been requested");
            }

            if (string.IsNullOrEmpty(tileMatrixSet))
            {
                displayUrl = GetTileDisplayUrl(traceIdentifier, layers, styles, format, tileMatrixSet, tileMatrix,
                    tileRow, tileCol, zFilter);
                Logger.Value.LogError("{Url}, no tile matrix set requested", displayUrl);
                return new MapResult(Stream.Null, "InvalidTileMatrixSet", "No tile matrix set requested");
            }

            var gridSet = await gridSetStore.FindAsync(tileMatrixSet);

            if (gridSet == null)
            {
                displayUrl = GetTileDisplayUrl(traceIdentifier, layers, styles, format, tileMatrixSet, tileMatrix,
                    tileRow, tileCol, zFilter);
                Logger.Value.LogError("{Url}, could not find tile matrix set", displayUrl);
                return new MapResult(Stream.Null, "TileMatrixSetNotDefined",
                    $"Could not find tile matrix set {tileMatrixSet}");
            }

            var bordered = arguments.TryGetValue("Bordered", out var b) && (bool)b;
            var version = arguments.TryGetValue("ConfigurationVersion", out var v) ? v as string : null;
            var tuple = Utility.GetWmtsPath(layers, zFilter, format, tileMatrixSet, tileMatrix, tileRow, tileCol,
                bordered, styles, version);
            if (string.IsNullOrEmpty(tuple.FullPath))
            {
                displayUrl = GetTileDisplayUrl(traceIdentifier, layers, styles, format, tileMatrixSet, tileMatrix,
                    tileRow, tileCol, zFilter);
                Logger.Value.LogError("{Url}, wmts key is empty", displayUrl);
                return new MapResult(Stream.Null, "WMTSKeyIsEmpty",
                    "wmts key is empty");
            }

            var folder = Path.GetDirectoryName(tuple.FullPath);
            // TODO: 优化减小磁盘 IO
            if (folder != null && !Directory.Exists(folder))
            {
                Directory.CreateDirectory(folder);
            }

            var gridSetEnvelope = gridSet.GetEnvelope(tileMatrix, tileCol, tileRow);
            if (gridSetEnvelope == null)
            {
                displayUrl = GetTileDisplayUrl(traceIdentifier, layers, styles, format, tileMatrixSet, tileMatrix,
                    tileRow, tileCol, zFilter);
                Logger.Value.LogError("{Url}, could not get envelope from grid set", displayUrl);
                return new MapResult(Stream.Null, null, null);
            }

            var layerNames = layers.Split(',', StringSplitOptions.RemoveEmptyEntries);
            // 如果有多个图层过滤条件
            var filterList = string.IsNullOrEmpty(zFilter)
                ? []
                : zFilter.Split(';', StringSplitOptions.RemoveEmptyEntries);
            if (filterList.Length > 0 && filterList.Length != layerNames.Length)
            {
                return new MapResult(Stream.Null, "FilterDefinedError", "filter count not match layer count");
            }

            var styleList = string.IsNullOrEmpty(styles)
                ? []
                : styles.Split(';', StringSplitOptions.RemoveEmptyEntries);
            if (styleList.Length > 0 && styleList.Length != layerNames.Length)
            {
                return new MapResult(Stream.Null, "StyleDefinedError", "style count not match layer count");
            }

            var layerQueries = new List<LayerQuery>();

            for (var i = 0; i < layerNames.Length; i++)
            {
                var layerName = layerNames[i];
                var parts = layerName.Split(':', StringSplitOptions.RemoveEmptyEntries);
                switch (parts.Length)
                {
                    case 2:
                        layerQueries.Add(new LayerQuery(parts[0], parts[1], styleList.ElementAtOrDefault(i)));
                        break;
                    case 1:
                        layerQueries.Add(new LayerQuery(null, parts[0], styleList.ElementAtOrDefault(i)));
                        break;
                    default:
                    {
                        displayUrl = GetTileDisplayUrl(traceIdentifier, layers, styles, format, tileMatrixSet,
                            tileMatrix,
                            tileRow, tileCol, zFilter);
                        Logger.Value.LogError("{Url}, layer format is incorrect {Layer}", displayUrl, layerName);
                        return new MapResult(Stream.Null, "LayerFormatIncorrect",
                            $"layer format is incorrect {layerName}");
                    }
                }
            }

            var queryResult = await layerQueryService.GetLayersAsync(layerQueries, traceIdentifier);
            layerList = queryResult.Layers;
            if (queryResult.FetchCount == 0 || layerList.Count == 0 || layerList.Count != queryResult.FetchCount)
            {
                Logger.Value.LogWarning("[{TraceIdentifier}] 图层 {Layer} 中存在缺失图层", traceIdentifier, layers);
                return new MapResult(Stream.Null, "QueryLayerError", null);
            }

            for (var i = 0; i < layerList.Count; ++i)
            {
                var layer = layerList[i];
                layer.HttpClientFactory = httpClientFactory;
                layer.Filter = filterList.ElementAtOrDefault(queryResult.LayerQueryIndices[i]);

                var permission =
                    await permissionService.EnforceAsync("read", layer.ResourceId, PolicyEffect.Allow);
                if (permission)
                {
                    continue;
                }

                return new MapResult(Stream.Null, "403", "Forbidden");
            }

#if !DEBUG
            // 每次请求都必须完成全部图层授权后才能读取共享缓存。
            if (File.Exists(tuple.FullPath))
                return new MapResult(File.OpenRead(tuple.FullPath), null, null);
#endif

            var scale = gridSetEnvelope.ScaleDenominator;

            var viewport = new Viewport
            {
                Tile = new Tile(tileMatrix, tileCol, tileRow),
                Extent = gridSetEnvelope.Extent,
                Width = gridSet.TileWidth,
                Height = gridSet.TileHeight,
                Transparent = true,
                Bordered = bordered
            };

            var map = new Map();
            await map.SetId(traceIdentifier)
                .SetSrid(gridSet.SRID)
                .SetZoom(new Zoom(scale, ZoomUnits.Scale))
                .SetGraphicsContextFactory(graphicsServiceProvider)
                .AddLayers(layerList);
            var image = await map.GetImageAsync(viewport, format);
            try
            {
                await WriteCacheAsync(tuple.FullPath, image);
                image.Seek(0, SeekOrigin.Begin);
                return new MapResult(image, null, null);
            }
            catch
            {
                await image.DisposeAsync();
                throw;
            }
        }
        catch (Exception e)
        {
            displayUrl ??= GetTileDisplayUrl(traceIdentifier, layers, styles, format, tileMatrixSet, tileMatrix,
                tileRow, tileCol, zFilter);
            Logger.Value.LogError(e, "请求 {Url} 失败", displayUrl);
            return new MapResult(Stream.Null, "InternalError", e.Message);
        }
        finally
        {
            if (layerList != null)
                foreach (var layer in layerList)
                    ResourceDisposal.DisposeSafely(layer.Source);
        }
    }

    // 使用同目录临时文件，使读取者只观察到完整文件；失败时清理临时文件。
    internal static async Task WriteCacheAsync(string path, Stream image)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await image.CopyToAsync(output);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    private string GetTileDisplayUrl(string traceIdentifier, string layers, string styles, string format,
        string tileMatrixSet, string tileMatrix, int tileRow, int tileCol, string filter)
    {
        return
            $"[{traceIdentifier}] LAYERS={layers}&STYLES={styles}&FORMAT={format}&TILEMATRIXSET={tileMatrixSet}&TILEMATRIX={tileMatrix}&TILEROW={tileRow}&TILECOL={tileCol}&CQL_FILTER={filter}";
    }
}
