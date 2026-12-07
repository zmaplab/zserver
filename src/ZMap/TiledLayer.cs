namespace ZMap;

public partial class Layer
{
    private async Task RenderAsync(IGraphicsService graphicsService,
        ITiledSource tiledSource, Envelope viewportExtent, int viewportSrid,
        Zoom zoom, Envelope dataSourceExtent)
    {
        // TODO: 若数据源 tile 的分辨率远小于当前图层最小分辨率，则应该把当前图层最小层级的瓦片渲染出来
        var nearestGrid = tiledSource.GridSet.GetNearestLevel(zoom.Value);
        // var nearestGrid = tiledSource.GridSet.GridLevels.First().Value;
        var gridArea = tiledSource.GridSet.GetGridArea(dataSourceExtent, nearestGrid);
        if (gridArea.IsEmpty)
        {
            return;
        }

        var context = new ExpressionContext(
            zoom: zoom.Units == ZoomUnits.Matrix ? zoom.Value : null,
            scale: zoom.Units == ZoomUnits.Scale ? zoom.Value : null);
        var hasConfiguredStyles = _configuredStyles != null || StyleGroups is { Count: > 0 };
        var rules = hasConfiguredStyles
            ? DefaultStyleSheet.MatchRules(context, zoom) : null;
        var level = gridArea.Level;
        for (var x = gridArea.MinX; x <= gridArea.MaxX; x++)
        {
            if (x < 0)
            {
                continue;
            }

            for (var y = gridArea.MinY; y <= gridArea.MaxY; y++)
            {
                if (y < 0)
                {
                    continue;
                }

                ImageData image = null;
                var tileEnvelope = tiledSource.GridSet.GetEnvelope(level, x, y);
                var area = tileEnvelope.Extent.Transform(tiledSource.CoordinateSystem,
                    CoordinateReferenceSystem.Get(viewportSrid));
                if (hasConfiguredStyles)
                {
                    foreach (var styleGroup in rules)
                    {
                        foreach (var style in styleGroup.Styles)
                        {
                            if (!style.IsVisible(zoom) || style is not RasterStyle rasterStyle || !style.Matches(context))
                            {
                                continue;
                            }

                            image ??= await tiledSource.GetImageAsync(level, x, y);
                            if (image != null)
                            {
                                graphicsService.Render(viewportExtent, area, image, rasterStyle, context);
                            }
                        }
                    }
                }
                else
                {
                    image = await tiledSource.GetImageAsync(level, x, y);

                    // await File.WriteAllBytesAsync($"images/t_{x:D3}_{y:D3}_{level}.png", image);
                    // Logger.LogInformation("Combine render image: {level}, {y}, {x}", level, y, x);

                    // var stopwatch = Stopwatch.StartNew();
                    // stopwatch.Start();
                    graphicsService.Render(viewportExtent, area, image, new RasterStyle(), context);
                    // stopwatch.Stop();
                    // Logger.LogDebug(
                    //     "Render tile {TileRow} {TileCol} {TileMatrix}: {ElapsedMilliseconds}ms", x,
                    //     y,
                    //     level, stopwatch.ElapsedMilliseconds);
                }
            }
        }
    }
}
