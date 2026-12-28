using System;
using System.Linq;
using System.Threading.Tasks;
using ZMap.Engine.Rendering.Spatial;
using ZMap.Engine.Rendering.Styles;
using ZMap.Extensions;
using ZMap.Source;
using ZMap.Style;

namespace ZMap.Engine.Rendering.Layers;

/// <summary>解析源瓦片覆盖范围、读取瓦片并按样式规则绘制或重投影。</summary>
internal sealed class TileLayerRenderer
{
    /// <summary>渲染瓦片图层。</summary>
    /// <param name="state">图层共享渲染状态。</param>
    /// <param name="reader">已打开的瓦片 Reader。</param>
    public async Task RenderAsync(LayerRenderState state, ITileReader reader)
    {
        var selection = state.Selection;
        var request = state.Request;
        var info = state.SourceInfo;
        var zoom = state.Zoom;
        var cancellationToken = state.CancellationToken;

        var coverage = TileCoverageResolver.Resolve(request, state.Layer, info, reader, zoom);
        if (coverage == null)
        {
            return;
        }

        var expression = new ExpressionContext(
            zoom: zoom.Units == ZoomUnits.Matrix ? zoom.Value : null,
            scale: zoom.Units == ZoomUnits.Scale ? zoom.Value : null);
        // 输出视口范围属于输出网格；读取时必须按源网格重新定位并逐瓦片合成。
        for (var x = Math.Max(0, coverage.Area.MinX);
             x <= Math.Min(coverage.Area.MaxX, coverage.Grid.NumTilesWidth - 1);
             x++)
        {
            for (var y = Math.Max(0, coverage.Area.MinY);
                 y <= Math.Min(coverage.Area.MaxY, coverage.Grid.NumTilesHeight - 1);
                 y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var image = await reader.ReadAsync(new TileReadRequest(coverage.GridSet.Name,
                    coverage.Area.Level, x, y, Format: request.Format), cancellationToken);
                if (image == null)
                {
                    continue;
                }

                var sourceTileExtent = coverage.GridSet.GetEnvelope(coverage.Area.Level, x, y).Extent;
                foreach (var rule in StyleRuleEvaluator.MatchRules(selection.StyleSheet, expression, zoom, request))
                {
                    foreach (var symbolizer in StyleRuleEvaluator.GetSymbolizers(rule).OfType<RasterSymbolizer>())
                    {
                        if (!symbolizer.IsVisible(zoom) ||
                            !StyleRuleEvaluator.Matches(symbolizer, expression, selection.StyleSheet, rule, request))
                        {
                            continue;
                        }

                        if (info.Srid.Value != request.Srid)
                        {
                            ViewportTransformer.EnsureRasterReprojectionSupported(info.Srid.Value, request.Srid);
                            SymbolizerEvaluator.DrawEvaluated(() => state.Target.DrawProjectedRaster(
                                    sourceTileExtent, coverage.SourceCrs, coverage.ViewportCrs, image,
                                    SymbolizerEvaluator.EvaluateRaster(symbolizer, expression, request,
                                        selection.StyleSheet, rule), cancellationToken),
                                request, selection.StyleSheet, rule, symbolizer);
                        }
                        else
                        {
                            SymbolizerEvaluator.DrawEvaluated(() => state.Target.DrawRaster(
                                    request.Viewport.Extent,
                                    ViewportTransformer.TransformToViewport(sourceTileExtent,
                                        coverage.SourceCrs, coverage.ViewportCrs),
                                    image,
                                    SymbolizerEvaluator.EvaluateRaster(symbolizer, expression, request,
                                        selection.StyleSheet, rule), cancellationToken),
                                request, selection.StyleSheet, rule, symbolizer);
                        }
                    }
                }
            }
        }
    }
}
