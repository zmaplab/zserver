using System.Linq;
using System.Threading.Tasks;
using ZMap.Engine.Query;
using ZMap.Engine.Rendering.Spatial;
using ZMap.Engine.Rendering.Styles;
using ZMap.Extensions;
using ZMap.Model;
using ZMap.Source;
using ZMap.Style;

namespace ZMap.Engine.Rendering.Layers;

/// <summary>读取矢量要素、转换坐标并按样式规则绘制。</summary>
internal sealed class VectorLayerRenderer
{
    /// <summary>渲染矢量图层。</summary>
    /// <param name="state">图层共享渲染状态。</param>
    /// <param name="reader">已打开的矢量 Reader。</param>
    public async Task RenderAsync(LayerRenderState state, IVectorReader reader)
    {
        var selection = state.Selection;
        var request = state.Request;
        var layer = state.Layer;
        var zoom = state.Zoom;
        var sourceViewport = state.SourceViewport;
        var info = state.SourceInfo;
        var cancellationToken = state.CancellationToken;

        var readEnvelope = sourceViewport.Copy();
        var buffer = layer.DataBinding.Buffers.FirstOrDefault(rule =>
            (rule.VisibleLimit.Units == VisibleLimitUnits.Scale && zoom.Units == ZoomUnits.Scale ||
             rule.VisibleLimit.Units == VisibleLimitUnits.Matrix && zoom.Units == ZoomUnits.Matrix) &&
            rule.VisibleLimit.IsVisible(zoom.Value));
        if (buffer != null && buffer.Size > 0)
        {
            readEnvelope.ExpandBy(sourceViewport.Width / request.Viewport.Width * buffer.Size,
                sourceViewport.Height / request.Viewport.Height * buffer.Size);
        }

        await foreach (var feature in reader.QueryAsync(
                           VectorReadRequestFactory.ForRender(readEnvelope.ToModelExtent(), selection),
                           cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var featureScope = feature;
            if (feature == null || feature.IsEmpty)
            {
                continue;
            }

            if (info.Srid is { } vectorSrid && vectorSrid != request.Srid)
            {
                ViewportTransformer.TransformFeatureToViewport(feature, vectorSrid, request.Srid);
            }

            var expression = new ExpressionContext(feature,
                zoom: zoom.Units == ZoomUnits.Matrix ? zoom.Value : null,
                scale: zoom.Units == ZoomUnits.Scale ? zoom.Value : null);
            foreach (var rule in StyleRuleEvaluator.MatchRules(selection.StyleSheet, expression, zoom, request))
            {
                foreach (var symbolizer in StyleRuleEvaluator.GetSymbolizers(rule))
                {
                    if (symbolizer.IsVisible(zoom) &&
                        StyleRuleEvaluator.Matches(symbolizer, expression, selection.StyleSheet, rule, request) &&
                        symbolizer.AppliesTo(feature.Geometry))
                    {
                        SymbolizerEvaluator.DrawEvaluated(() => state.Target.Draw(feature.Geometry,
                                SymbolizerEvaluator.Evaluate(symbolizer, expression, request,
                                    selection.StyleSheet, rule), cancellationToken),
                            request, selection.StyleSheet, rule, symbolizer);
                    }
                }
            }
        }
    }
}
