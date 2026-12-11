namespace ZMap;

public partial class Layer
{
    /// <summary>在请求级上下文中读取并合成瓦片；取消会中止后续瓦片读取且不返回残缺结果。</summary>
    /// <param name="context">请求独占的目标、视口、缩放和取消信号。</param>
    /// <param name="tiledSource">瓦片数据源。</param>
    /// <param name="viewportExtent">输出视口范围。</param>
    /// <param name="viewportSrid">输出坐标系 EPSG 编号。</param>
    /// <param name="dataSourceExtent">转换到数据源坐标系后的读取范围。</param>
    private async Task RenderAsync(RenderContext context,
        ITiledSource tiledSource, Envelope viewportExtent, int viewportSrid,
        Envelope dataSourceExtent)
    {
        var graphicsService = context.GraphicsService;
        var zoom = context.Zoom;
        var cancellationToken = context.CancellationToken;
        cancellationToken.ThrowIfCancellationRequested();

        // TODO: 若数据源 tile 的分辨率远小于当前图层最小分辨率，则应该把当前图层最小层级的瓦片渲染出来
        var nearestGrid = tiledSource.GridSet.GetNearestLevel(zoom.Value);
        // var nearestGrid = tiledSource.GridSet.GridLevels.First().Value;
        var gridArea = tiledSource.GridSet.GetGridArea(dataSourceExtent, nearestGrid);
        if (gridArea.IsEmpty)
        {
            return;
        }

        var expressionContext = new ExpressionContext(
            zoom: zoom.Units == ZoomUnits.Matrix ? zoom.Value : null,
            scale: zoom.Units == ZoomUnits.Scale ? zoom.Value : null);
        var hasConfiguredStyles = _configuredStyles != null || StyleGroups is { Count: > 0 };
        IEnumerable<StyleRule> rules = hasConfiguredStyles
            ? DefaultStyleSheet.MatchRules(expressionContext, zoom)
            : [];
        var level = gridArea.Level;
        for (var x = gridArea.MinX; x <= gridArea.MaxX; x++)
        {
            if (x < 0)
            {
                continue;
            }

            for (var y = gridArea.MinY; y <= gridArea.MaxY; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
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
                            if (!style.IsVisible(zoom) || style is not RasterStyle)
                            {
                                continue;
                            }
                            var rasterStyle = (RasterStyle)style;
                            if (!rasterStyle.Matches(expressionContext))
                            {
                                continue;
                            }

                            image ??= await tiledSource.GetImageAsync(level, x, y, cancellationToken);
                            if (image != null)
                            {
                                graphicsService.Render(viewportExtent, area, image, rasterStyle, expressionContext,
                                    cancellationToken);
                            }
                        }
                    }
                }
                else
                {
                    image = await tiledSource.GetImageAsync(level, x, y, cancellationToken);

                    // await File.WriteAllBytesAsync($"images/t_{x:D3}_{y:D3}_{level}.png", image);
                    // Logger.LogInformation("Combine render image: {level}, {y}, {x}", level, y, x);

                    // var stopwatch = Stopwatch.StartNew();
                    // stopwatch.Start();
                    graphicsService.Render(viewportExtent, area, image, new RasterStyle(), expressionContext,
                        cancellationToken);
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
