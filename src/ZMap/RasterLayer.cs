namespace ZMap;

public partial class Layer
{
    /// <summary>在请求级上下文中读取并绘制栅格影像；取消会中止读取且不返回残缺结果。</summary>
    /// <param name="context">请求独占的目标、视口、缩放和取消信号。</param>
    /// <param name="rasterSource">栅格数据源。</param>
    /// <param name="dataSourceExtent">转换到数据源坐标系后的读取范围。</param>
    private async Task RenderAsync(RenderContext context,
        IRasterSource rasterSource,
        Envelope dataSourceExtent)
    {
        var cancellationToken = context.CancellationToken;
        cancellationToken.ThrowIfCancellationRequested();
        var image = await rasterSource.GetImageAsync(dataSourceExtent, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        var zoom = context.Zoom;
        var expressionContext = new ExpressionContext(
            zoom: zoom.Units == ZoomUnits.Matrix ? zoom.Value : null,
            scale: zoom.Units == ZoomUnits.Scale ? zoom.Value : null);
        foreach (var styleGroup in DefaultStyleSheet.MatchRules(expressionContext, zoom))
        {
            foreach (var style in styleGroup.Styles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!style.IsVisible(zoom) || style is not RasterStyle rasterStyle || !style.Matches(expressionContext))
                {
                    continue;
                }

                context.GraphicsService.Render(dataSourceExtent, dataSourceExtent, image, rasterStyle,
                    expressionContext, cancellationToken);
            }
        }
    }
}
