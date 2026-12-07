namespace ZMap;

public partial class Layer
{
    private async Task RenderAsync(IGraphicsService service,
        IRasterSource rasterSource,
        Zoom zoom, Envelope dataSourceExtent)
    {
        var image = await rasterSource.GetImageAsync(dataSourceExtent);

        var context = new ExpressionContext(
            zoom: zoom.Units == ZoomUnits.Matrix ? zoom.Value : null,
            scale: zoom.Units == ZoomUnits.Scale ? zoom.Value : null);
        foreach (var styleGroup in DefaultStyleSheet.MatchRules(context, zoom))
        {
            foreach (var style in styleGroup.Styles)
            {
                if (!style.IsVisible(zoom) || style is not RasterStyle rasterStyle || !style.Matches(context))
                {
                    continue;
                }

                service.Render(dataSourceExtent, dataSourceExtent, image, rasterStyle, context);
            }
        }
    }
}
