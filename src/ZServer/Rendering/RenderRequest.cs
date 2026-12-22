using System;
using System.Collections.Immutable;
using System.Threading;
using ZMap;
using ZMap.Model;
using ZServer.Runtime;

namespace ZServer.Rendering;

/// <summary>一次渲染请求的不可变输入。</summary>
public sealed record RenderRequest(
    ImmutableArray<RuntimeLayerSelection> Selections,
    long SnapshotVersion,
    Viewport Viewport,
    int Srid,
    Zoom? Zoom,
    string Format,
    bool Transparent,
    string BackgroundColor,
    double PixelRatio,
    ImmutableDictionary<string, object> Environment,
    CancellationToken CancellationToken)
{
    /// <summary>可选瓦片地址；非瓦片渲染请求为 null。</summary>
    public TileRenderAddress Tile { get; init; }
}

/// <summary>瓦片请求地址，供 TileReader 按矩阵和行列读取正确瓦片。</summary>
public sealed record TileRenderAddress(
    string TileMatrixSet,
    string TileMatrix,
    int TileRow,
    int TileCol);

/// <summary>渲染请求验证器。</summary>
public static class RenderRequestValidator
{
    /// <summary>验证渲染请求的尺寸、范围、格式和缩放输入。</summary>
    /// <param name="request">待验证请求。</param>
    public static void Validate(RenderRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Viewport);
        if (!RenderLimits.IsValidSize(request.Viewport.Width, request.Viewport.Height))
        {
            throw new ArgumentOutOfRangeException(nameof(request.Viewport), "Render size is outside limits.");
        }

        var extent = request.Viewport.Extent;
        if (extent == null || extent.IsNull ||
            !double.IsFinite(extent.MinX) || !double.IsFinite(extent.MinY) ||
            !double.IsFinite(extent.MaxX) || !double.IsFinite(extent.MaxY) ||
            !double.IsFinite(extent.Width) || !double.IsFinite(extent.Height) ||
            extent.Width <= 0 || extent.Height <= 0)
        {
            throw new ArgumentException("Render extent must be finite and non-empty.", nameof(request.Viewport));
        }

        if (!double.IsFinite(request.PixelRatio) || request.PixelRatio <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request.PixelRatio));
        }

        if (request.Srid <= 0 || !ImageFormats.TryNormalize(request.Format, out _))
        {
            throw new ArgumentException("Render CRS or format is invalid.", nameof(request));
        }

        if (request.Zoom is { } zoom && (!double.IsFinite(zoom.Value) || !Enum.IsDefined(zoom.Units)))
        {
            throw new ArgumentException("Render zoom is invalid.", nameof(request));
        }

        request.CancellationToken.ThrowIfCancellationRequested();
    }
}
