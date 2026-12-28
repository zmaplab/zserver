using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using ZMap.Engine.Rendering.Spatial;
using ZMap.Engine.Rendering.Styles;
using ZMap.Extensions;
using ZMap.Infrastructure;
using ZMap.Source;
using ZMap.Style;

namespace ZMap.Engine.Rendering.Layers;

/// <summary>读取栅格影像并按样式规则绘制或重投影。</summary>
internal sealed class RasterLayerRenderer
{
    /// <summary>渲染栅格图层。</summary>
    /// <param name="state">图层共享渲染状态。</param>
    /// <param name="reader">已打开的栅格 Reader。</param>
    public async Task RenderAsync(LayerRenderState state, IRasterReader reader)
    {
        var selection = state.Selection;
        var request = state.Request;
        var info = state.SourceInfo;
        var zoom = state.Zoom;
        var sourceViewport = state.SourceViewport;
        var cancellationToken = state.CancellationToken;

        var image = await reader.ReadAsync(new RasterReadRequest(
            sourceViewport.ToModelExtent(),
            request.Viewport.Width,
            request.Viewport.Height,
            ImmutableArray<int>.Empty,
            null), cancellationToken);
        if (image == null)
        {
            return;
        }

        var expression = new ExpressionContext(
            zoom: zoom.Units == ZoomUnits.Matrix ? zoom.Value : null,
            scale: zoom.Units == ZoomUnits.Scale ? zoom.Value : null);
        foreach (var rule in StyleRuleEvaluator.MatchRules(selection.StyleSheet, expression, zoom, request))
        {
            foreach (var symbolizer in StyleRuleEvaluator.GetSymbolizers(rule).OfType<RasterSymbolizer>())
            {
                if (!symbolizer.IsVisible(zoom) ||
                    !StyleRuleEvaluator.Matches(symbolizer, expression, selection.StyleSheet, rule, request))
                {
                    continue;
                }

                if (info.Srid is { } rasterSrid && rasterSrid != request.Srid)
                {
                    ViewportTransformer.EnsureRasterReprojectionSupported(rasterSrid, request.Srid);
                    SymbolizerEvaluator.DrawEvaluated(() => state.Target.DrawProjectedRaster(
                            image.Extent ?? sourceViewport,
                            CoordinateReferenceSystem.Get(rasterSrid),
                            CoordinateReferenceSystem.Get(request.Srid),
                            image,
                            SymbolizerEvaluator.EvaluateRaster(symbolizer, expression, request,
                                selection.StyleSheet, rule), cancellationToken),
                        request, selection.StyleSheet, rule, symbolizer);
                }
                else
                {
                    SymbolizerEvaluator.DrawEvaluated(() => state.Target.DrawRaster(
                            request.Viewport.Extent,
                            image.Extent ?? sourceViewport,
                            image,
                            SymbolizerEvaluator.EvaluateRaster(symbolizer, expression, request,
                                selection.StyleSheet, rule), cancellationToken),
                        request, selection.StyleSheet, rule, symbolizer);
                }
            }
        }
    }
}
