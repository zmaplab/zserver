using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ZMap;
using ZMap.Extensions;
using ZMap.Infrastructure;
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
        var target = _backend.CreateTarget(descriptor)
            ?? throw new InvalidOperationException("Render backend returned no target.");
        await using var context = new RenderContext(request, target);
        // 协议请求中的首个图层位于最上方，与旧 Map 的倒序绘制保持一致。
        for (var index = request.Selections.Length - 1; index >= 0; index--)
        {
            request.CancellationToken.ThrowIfCancellationRequested();
            await RenderLayerAsync(request.Selections[index], context);
        }

        var stream = target.Encode(format, request.Viewport.Bordered, request.CancellationToken);
        if (stream == null || !stream.CanRead || stream.CanSeek && stream.Length == 0)
        {
            if (stream != null) await stream.DisposeAsync();
            throw new InvalidOperationException("Render backend returned an invalid output stream.");
        }
        if (request.CancellationToken.IsCancellationRequested)
        {
            await stream.DisposeAsync();
            request.CancellationToken.ThrowIfCancellationRequested();
        }

        return stream;
    }

    private async Task RenderLayerAsync(RuntimeLayerSelection selection, RenderContext context)
    {
        var layer = selection.Layer;
        if (!layer.Enabled) return;
        var zoom = context.Request.Zoom ?? new Zoom(0, ZoomUnits.Matrix);
        if (!IsVisible(layer.VisibleLimit, zoom) || !IsVisible(selection.GroupVisibleLimit, zoom))
            return;
        var provider = layer.SourceProvider;
        var info = layer.SourceInfo;
        if (!info.Srid.HasValue)
            throw new NotSupportedException("The source coordinate reference system is unavailable.");
        var sourceViewport = context.Request.Viewport.Extent;
        if (provider.DataKind != SourceDataKind.Tile && info.Srid is { } sourceSrid &&
            sourceSrid != context.Request.Srid)
            sourceViewport = sourceViewport.Transform(context.Request.Srid, sourceSrid);
        if (provider.DataKind != SourceDataKind.Tile && layer.Envelope is { } extent &&
            !Intersects(extent, sourceViewport.ToModelExtent()))
        {
            return;
        }

        var reader = await provider.OpenAsync(layer.SourceDefinition, info,
            layer.SourceOpenContext, context.CancellationToken);
        context.Track(reader);

        if (reader is IVectorReader vectorReader)
        {
            var readEnvelope = sourceViewport.Copy();
            var buffer = layer.DataBinding.Buffers.FirstOrDefault(rule =>
                (rule.VisibleLimit.Units == VisibleLimitUnits.Scale && zoom.Units == ZoomUnits.Scale ||
                 rule.VisibleLimit.Units == VisibleLimitUnits.Matrix && zoom.Units == ZoomUnits.Matrix) &&
                rule.VisibleLimit.IsVisible(zoom.Value));
            if (buffer != null && buffer.Size > 0)
                readEnvelope.ExpandBy(sourceViewport.Width / context.Request.Viewport.Width * buffer.Size,
                    sourceViewport.Height / context.Request.Viewport.Height * buffer.Size);
            await foreach (var feature in vectorReader.QueryAsync(
                               new VectorReadRequest(
                                    readEnvelope.ToModelExtent(),
                                    RuntimeFilters.Merge(layer.DataBinding.DefinitionFilter, selection.RequestFilter),
                                    ImmutableArray<string>.Empty,
                                    layer.DataBinding.QueryOptions.MaxFeatures,
                                    layer.DataBinding.QueryOptions.OrderBy,
                                    layer.DataBinding.QueryOptions.Timeout,
                                    layer.DataBinding.LegacyFixedFilter),
                               context.CancellationToken))
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                using var featureScope = feature;
                if (feature == null || feature.IsEmpty)
                {
                    continue;
                }

                if (info.Srid is { } vectorSrid && vectorSrid != context.Request.Srid)
                {
                    var transformation = CoordinateReferenceSystem.CreateTransformation(vectorSrid, context.Request.Srid)
                        ?? throw new NotSupportedException("Vector coordinate transformation is unavailable.");
                    feature.Transform(transformation);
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
                sourceViewport.ToModelExtent(),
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
                        if (info.Srid is { } rasterSrid && rasterSrid != context.Request.Srid)
                        {
                            EnsureSupportedRasterReprojection(rasterSrid, context.Request.Srid);
                            if (context.Target is not IProjectedRasterTarget projectedTarget)
                                throw new NotSupportedException("The image backend cannot reproject raster data.");
                            projectedTarget.DrawProjectedRaster(image.Extent ?? sourceViewport,
                                CoordinateReferenceSystem.Get(rasterSrid), CoordinateReferenceSystem.Get(context.Request.Srid),
                                image, symbolizer, expression, context.CancellationToken);
                        }
                        else
                            context.Target.DrawRaster(context.Request.Viewport.Extent, image.Extent ?? sourceViewport,
                                image, symbolizer, expression, context.CancellationToken);
                    }
                }
            }
        }
        else if (reader is ITileReader tileReader)
        {
            if (tileReader is not ISpatialTileReader spatial || spatial.GridSet == null || info.Srid == null)
                throw new NotSupportedException("Tile source must expose its source grid and coordinate reference system.");
            var gridSet = spatial.GridSet;
            var sourceCrs = spatial.CoordinateSystem ?? CoordinateReferenceSystem.Get(info.Srid.Value)
                ?? throw new NotSupportedException("Tile source coordinate reference system is unsupported.");
            var viewportCrs = CoordinateReferenceSystem.Get(context.Request.Srid)
                ?? throw new NotSupportedException("Viewport coordinate reference system is unsupported.");
            sourceViewport = sourceViewport.Transform(viewportCrs, sourceCrs);
            if (layer.Envelope is { } layerBounds && !Intersects(layerBounds, sourceViewport.ToModelExtent()))
                return;
            // 矩阵级别属于输出网格，不能作为源网格的比例尺分母或矩阵编号。
            var grid = (zoom.Units == ZoomUnits.Scale
                    ? gridSet.GetNearestLevel(zoom.Value)
                    : gridSet.GridLevels.Values
                        .Where(level => double.IsFinite(level.Resolution) && level.Resolution > 0)
                        .MinBy(level => Math.Abs(level.Resolution -
                            sourceViewport.Width / context.Request.Viewport.Width)))
                ?? throw new InvalidOperationException("Tile source has no usable grid level.");
            var area = gridSet.GetIntersectingGridArea(sourceViewport, grid);
            if (area.IsEmpty) return;
            var expression = new ExpressionContext(
                zoom: zoom.Units == ZoomUnits.Matrix ? zoom.Value : null,
                scale: zoom.Units == ZoomUnits.Scale ? zoom.Value : null);
            // 输出瓦片地址属于输出网格；读取时必须按源网格重新定位并逐瓦片合成。
            for (var x = Math.Max(0, area.MinX); x <= Math.Min(area.MaxX, grid.NumTilesWidth - 1); x++)
            {
                for (var y = Math.Max(0, area.MinY); y <= Math.Min(area.MaxY, grid.NumTilesHeight - 1); y++)
                {
                    context.CancellationToken.ThrowIfCancellationRequested();
                    var image = await tileReader.ReadAsync(new TileReadRequest(gridSet.Name, area.Level,
                        x, y, Format: context.Request.Format), context.CancellationToken);
                    if (image == null) continue;
                    var sourceTileExtent = gridSet.GetEnvelope(area.Level, x, y).Extent;
                    foreach (var rule in selection.StyleSheet.MatchRules(expression, zoom))
                    {
                        foreach (var symbolizer in GetSymbolizers(rule).OfType<RasterSymbolizer>())
                        {
                            if (!symbolizer.IsVisible(zoom) || !symbolizer.Matches(expression)) continue;
                            if (info.Srid.Value != context.Request.Srid)
                            {
                                EnsureSupportedRasterReprojection(info.Srid.Value, context.Request.Srid);
                                if (context.Target is not IProjectedRasterTarget projectedTarget)
                                    throw new NotSupportedException("The image backend cannot reproject tile data.");
                                projectedTarget.DrawProjectedRaster(sourceTileExtent, sourceCrs, viewportCrs, image,
                                    symbolizer, expression, context.CancellationToken);
                            }
                            else
                                context.Target.DrawRaster(context.Request.Viewport.Extent,
                                    sourceTileExtent.Transform(sourceCrs, viewportCrs), image,
                                    symbolizer, expression, context.CancellationToken);
                        }
                    }
                }
            }
        }
    }

    private static IEnumerable<Symbolizer> GetSymbolizers(StyleRule rule)
    {
        return rule.Symbolizers.IsDefault
            ? throw new InvalidOperationException("Style rule symbolizers are not initialized.")
            : rule.Symbolizers;
    }

    private static bool Intersects(ModelExtent left, ModelExtent right)
    {
        return left.MinX < right.MaxX && right.MinX < left.MaxX &&
               left.MinY < right.MaxY && right.MinY < left.MaxY;
    }

    private static bool IsVisible(VisibleLimit? visible, Zoom zoom)
    {
        if (!visible.HasValue || (!visible.Value.MinValue.HasValue && !visible.Value.MaxValue.HasValue)) return true;
        return (visible.Value.Units == VisibleLimitUnits.Scale && zoom.Units == ZoomUnits.Scale ||
                visible.Value.Units == VisibleLimitUnits.Matrix && zoom.Units == ZoomUnits.Matrix) &&
               visible.Value.IsVisible(zoom.Value);
    }

    // 四角包络只对首版支持的经纬度与 Web Mercator 组合可靠；其他投影须等待边界加密和验证。
    private static void EnsureSupportedRasterReprojection(int sourceSrid, int targetSrid)
    {
        if ((sourceSrid != 4326 && sourceSrid != 3857) ||
            (targetSrid != 4326 && targetSrid != 3857))
            throw new NotSupportedException("Raster reprojection currently supports EPSG:4326 and EPSG:3857.");
    }
}
