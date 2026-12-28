using System;
using NetTopologySuite.Geometries;
using ZMap.Infrastructure;

namespace ZMap.Engine.Query;

/// <summary>通用空间查询的像素范围、容差与坐标系转换计算。</summary>
public static class SpatialQuery
{
    /// <summary>默认点击查询容差（像素）。</summary>
    public const double DefaultPixelTolerance = 10;

    /// <summary>按地图视口和点击像素构建带容差的查询范围。</summary>
    /// <param name="extent">当前视口范围；不得为 null。</param>
    /// <param name="width">视口像素宽度；必须大于 0。</param>
    /// <param name="height">视口像素高度；必须大于 0。</param>
    /// <param name="pixelX">点击像素横坐标。</param>
    /// <param name="pixelY">点击像素纵坐标，左上角为原点。</param>
    /// <param name="tolerancePixels">容差像素半径；默认 10，必须为非负有限数。</param>
    /// <returns>像素点击对应的空间查询范围。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="extent"/> 为 null。</exception>
    /// <exception cref="ArgumentOutOfRangeException">宽度、高度、坐标或容差非法。</exception>
    public static Envelope CreatePixelEnvelope(Envelope extent, int width, int height,
        double pixelX, double pixelY, double tolerancePixels = DefaultPixelTolerance)
    {
        ArgumentNullException.ThrowIfNull(extent);
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
        if (!double.IsFinite(pixelX)) throw new ArgumentOutOfRangeException(nameof(pixelX));
        if (!double.IsFinite(pixelY)) throw new ArgumentOutOfRangeException(nameof(pixelY));
        if (!double.IsFinite(tolerancePixels) || tolerancePixels < 0)
            throw new ArgumentOutOfRangeException(nameof(tolerancePixels));

        var pixelWidth = extent.Width / width;
        var pixelHeight = extent.Height / height;
        var queryX = extent.MinX + pixelX * pixelWidth;
        var queryY = extent.MaxY - pixelY * pixelHeight;
        return new Envelope(
            queryX - tolerancePixels * pixelWidth,
            queryX + tolerancePixels * pixelWidth,
            queryY - tolerancePixels * pixelHeight,
            queryY + tolerancePixels * pixelHeight);
    }

    /// <summary>将查询范围从请求坐标系转换到数据源坐标系；坐标一致时直接复用范围。</summary>
    /// <param name="envelope">待转换范围；不得为 null。</param>
    /// <param name="sourceSrid">当前范围的空间参考标识。</param>
    /// <param name="targetSrid">目标数据源的空间参考标识。</param>
    /// <returns>位于目标坐标系中的查询范围。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="envelope"/> 为 null。</exception>
    public static Envelope TransformEnvelope(Envelope envelope, int sourceSrid, int targetSrid)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return sourceSrid == targetSrid ? envelope : envelope.Transform(sourceSrid, targetSrid);
    }
}
