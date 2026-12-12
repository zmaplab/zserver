using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ZMap;
using ZMap.Extensions;
using ZMap.Model;
using ZMap.Rendering;
using ZMap.Runtime;
using ZMap.Source;
using ZMap.Style;
using ZServer.Runtime;

namespace ZServer.Rendering;

/// <summary>
/// V2 渲染编排服务：组织 Reader、规则匹配、后端绘制和输出编码。
/// </summary>
public sealed class RenderService
{
    private readonly IImageRenderBackend _backend;

    /// <summary>创建渲染服务。</summary>
    /// <param name="backend">图片渲染后端。</param>
    public RenderService(IImageRenderBackend backend)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
    }

    /// <summary>当前渲染后端声明的输出能力。</summary>
    public ImageBackendCapabilities Capabilities => _backend.Capabilities;

    /// <summary>执行一次请求级渲染。</summary>
    /// <param name="request">不可变渲染请求。</param>
    /// <returns>调用方拥有并负责释放的编码流。</returns>
    public async Task<Stream> RenderAsync(RenderRequest request)
    {
        RenderRequestValidator.Validate(request);
        if (!ImageFormats.TryNormalize(request.Format, out var format) ||
            !_backend.CanEncode(format, request.Transparent))
        {
            throw new NotSupportedException($"Render format '{request.Format}' is not supported.");
        }

        var descriptor = new RenderTargetDescriptor(
            request.Viewport.Width,
            request.Viewport.Height,
            request.Viewport.Extent.ToModelExtent(),
            request.Srid,
            format,
            request.Transparent,
            request.BackgroundColor,
            request.PixelRatio);
        var target = _backend.CreateTarget(descriptor);
        await using var context = new RenderContext(request, target);
        foreach (var selection in request.Selections)
        {
            request.CancellationToken.ThrowIfCancellationRequested();
            await RenderLayerAsync(selection, context);
        }

        var stream = target.Encode(format, request.Viewport.Bordered, request.CancellationToken);
        if (stream == null || !stream.CanRead)
        {
            throw new InvalidOperationException("Render backend returned an invalid output stream.");
        }

        return stream;
    }

    private async Task RenderLayerAsync(RuntimeLayerSelection selection, RenderContext context)
    {
        var layer = selection.Layer;
        if (!layer.Enabled || layer.Envelope is { } extent &&
            !Intersects(extent, context.Request.Viewport.Extent.ToModelExtent()))
        {
            return;
        }

        var provider = layer.SourceProvider;
        var info = layer.SourceInfo;
        var reader = await provider.OpenAsync(layer.SourceDefinition, info,
            layer.SourceOpenContext, context.CancellationToken);
        context.Track(reader);

        var zoom = context.Request.Zoom ?? new Zoom(0, ZoomUnits.Matrix);
        if (reader is IVectorReader vectorReader)
        {
            await foreach (var feature in vectorReader.QueryAsync(
                               VectorReadRequest.Create(
                                   info.Extent ?? context.Request.Viewport.Extent.ToModelExtent(),
                                   MergeFilters(layer.DataBinding.DefinitionFilter, selection.RequestFilter),
                                   layer.DataBinding.QueryOptions.MaxFeatures,
                                   layer.DataBinding.QueryOptions.Timeout),
                               context.CancellationToken))
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                if (feature == null || feature.IsEmpty)
                {
                    continue;
                }

                var expression = new ExpressionContext(feature,
                    zoom: zoom.Units == ZoomUnits.Matrix ? zoom.Value : null,
                    scale: zoom.Units == ZoomUnits.Scale ? zoom.Value : null);
                foreach (var rule in selection.StyleSheet.MatchRules(expression, zoom))
                {
                    foreach (var symbolizer in GetSymbolizers(rule))
                    {
                        if (symbolizer.IsVisible(zoom) && symbolizer.Matches(expression))
                        {
                            context.Target.Draw(feature.Geometry, symbolizer, expression,
                                context.CancellationToken);
                        }
                    }
                }
            }
        }
        else if (reader is IRasterReader rasterReader)
        {
            var image = await rasterReader.ReadAsync(new RasterReadRequest(
                context.Request.Viewport.Extent.ToModelExtent(),
                context.Request.Viewport.Width,
                context.Request.Viewport.Height,
                ImmutableArray<int>.Empty,
                null), context.CancellationToken);
            if (image == null)
            {
                return;
            }

            var expression = new ExpressionContext(
                zoom: zoom.Units == ZoomUnits.Matrix ? zoom.Value : null,
                scale: zoom.Units == ZoomUnits.Scale ? zoom.Value : null);
            foreach (var rule in selection.StyleSheet.MatchRules(expression, zoom))
            {
                foreach (var symbolizer in GetSymbolizers(rule).OfType<RasterSymbolizer>())
                {
                    if (symbolizer.IsVisible(zoom) && symbolizer.Matches(expression))
                    {
                        context.Target.DrawRaster(
                            context.Request.Viewport.Extent,
                            context.Request.Viewport.Extent,
                            image,
                            symbolizer,
                            expression,
                            context.CancellationToken);
                    }
                }
            }
        }
        else if (reader is ITileReader tileReader)
        {
            var tile = context.Request.Tile ?? new TileRenderAddress(
                info.GridSet,
                zoom.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
                0,
                0);
            var image = await tileReader.ReadAsync(new TileReadRequest(
                tile.TileMatrixSet,
                tile.TileMatrix,
                tile.TileCol,
                tile.TileRow,
                Format: context.Request.Format), context.CancellationToken);
            if (image == null)
            {
                return;
            }

            var expression = new ExpressionContext(
                zoom: zoom.Units == ZoomUnits.Matrix ? zoom.Value : null,
                scale: zoom.Units == ZoomUnits.Scale ? zoom.Value : null);
            foreach (var rule in selection.StyleSheet.MatchRules(expression, zoom))
            {
                foreach (var symbolizer in GetSymbolizers(rule).OfType<RasterSymbolizer>())
                {
                    if (symbolizer.IsVisible(zoom) && symbolizer.Matches(expression))
                    {
                        context.Target.DrawRaster(
                            context.Request.Viewport.Extent,
                            context.Request.Viewport.Extent,
                            image,
                            symbolizer,
                            expression,
                            context.CancellationToken);
                    }
                }
            }
        }
    }

    private static IEnumerable<Symbolizer> GetSymbolizers(StyleRule rule)
    {
        return rule.Symbolizers.IsDefaultOrEmpty
            ? rule.Styles.Cast<Symbolizer>()
            : rule.Symbolizers;
    }

    private static string MergeFilters(string definitionFilter, string requestFilter)
    {
        if (string.IsNullOrWhiteSpace(definitionFilter))
        {
            return requestFilter;
        }

        if (string.IsNullOrWhiteSpace(requestFilter))
        {
            return definitionFilter;
        }

        return $"({definitionFilter}) AND ({requestFilter})";
    }

    private static bool Intersects(ModelExtent left, ModelExtent right)
    {
        return left.MinX < right.MaxX && right.MinX < left.MaxX &&
               left.MinY < right.MaxY && right.MinY < left.MaxY;
    }
}
