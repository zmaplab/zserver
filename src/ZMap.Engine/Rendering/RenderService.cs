using System;
using System.IO;
using System.Threading.Tasks;
using ZMap.Engine.Rendering.Layers;
using ZMap.Engine.Rendering.Spatial;
using ZMap.Engine.Runtime;
using ZMap.Model;
using ZMap.Rendering;
using ZMap.Source;

namespace ZMap.Engine.Rendering;

/// <summary>
/// V2 渲染编排服务：组织请求校验、图层渲染、后端绘制和输出编码。
/// </summary>
public sealed class RenderService
{
    private readonly IImageRenderBackend _backend;
    private readonly VectorLayerRenderer _vectorLayerRenderer = new();
    private readonly RasterLayerRenderer _rasterLayerRenderer = new();
    private readonly TileLayerRenderer _tileLayerRenderer = new();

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
    /// <returns>调用方拥有并负责释放的编码流；流可能不可定位，调用方应先判断 <see cref="Stream.CanSeek"/>。</returns>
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
            request.Transparent,
            request.BackgroundColor)
        {
            ResourcePolicy = request.ResourcePolicy,
            SnapshotVersion = request.SnapshotVersion
        };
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
        var source = layer.SourceBinding;
        var provider = source.Provider;
        var info = source.Info;
        if (!info.Srid.HasValue)
            throw new NotSupportedException("The source coordinate reference system is unavailable.");
        var sourceViewport = ViewportTransformer.GetSourceViewport(context.Request, source.DataKind, info);
        if (source.DataKind != SourceDataKind.Tile && layer.Envelope is { } extent &&
            !ViewportTransformer.Intersects(extent, sourceViewport.ToModelExtent()))
        {
            return;
        }

        var reader = await provider.OpenAsync(source.Definition, info,
            source.OpenContext, context.CancellationToken);
        context.Track(reader);
        var state = new LayerRenderState(selection, context, zoom, sourceViewport, info);
        if (reader is IVectorReader vectorReader)
        {
            await _vectorLayerRenderer.RenderAsync(state, vectorReader);
        }
        else if (reader is IRasterReader rasterReader)
        {
            await _rasterLayerRenderer.RenderAsync(state, rasterReader);
        }
        else if (reader is ITileReader tileReader)
        {
            await _tileLayerRenderer.RenderAsync(state, tileReader);
        }
    }

    private static bool IsVisible(VisibleLimit? visible, Zoom zoom)
    {
        if (!visible.HasValue || (!visible.Value.MinValue.HasValue && !visible.Value.MaxValue.HasValue)) return true;
        if ((int)visible.Value.Units != (int)zoom.Units)
            throw new InvalidOperationException("The visible limit units do not match the request zoom units.");
        return visible.Value.IsVisible(zoom.Value);
    }
}
