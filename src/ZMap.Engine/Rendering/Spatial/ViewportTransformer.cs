using System;
using NetTopologySuite.Geometries;
using ProjNet.CoordinateSystems;
using ZMap.Infrastructure;
using ZMap.Model;
using ZMap.Source;

namespace ZMap.Engine.Rendering.Spatial;

/// <summary>渲染视口、图层范围与源坐标系之间的空间转换。</summary>
internal static class ViewportTransformer
{
    /// <summary>计算源数据读取使用的视口范围；瓦片源保持输出视口以在读取前按源网格定位。</summary>
    /// <param name="request">渲染请求。</param>
    /// <param name="dataKind">数据源读取形态。</param>
    /// <param name="info">数据源发现信息。</param>
    /// <returns>源坐标系下的读取范围。</returns>
    public static Envelope GetSourceViewport(RenderRequest request, SourceDataKind dataKind, SourceInfo info)
    {
        var viewport = request.Viewport.Extent;
        if (dataKind != SourceDataKind.Tile && info.Srid is { } sourceSrid && sourceSrid != request.Srid)
        {
            viewport = viewport.Transform(request.Srid, sourceSrid);
        }

        return viewport;
    }

    /// <summary>取得输出视口的坐标系。</summary>
    /// <param name="srid">输出坐标系标识。</param>
    /// <returns>输出坐标系。</returns>
    /// <exception cref="NotSupportedException">坐标系不受支持。</exception>
    public static CoordinateSystem GetViewportCoordinateSystem(int srid)
    {
        return CoordinateReferenceSystem.Get(srid)
               ?? throw new NotSupportedException("Viewport coordinate reference system is unsupported.");
    }

    /// <summary>取得瓦片数据源的坐标系。</summary>
    /// <param name="declared">数据源声明的坐标系；可为空。</param>
    /// <param name="srid">数据源配置的 EPSG 标识。</param>
    /// <returns>数据源坐标系。</returns>
    /// <exception cref="NotSupportedException">坐标系不受支持。</exception>
    public static CoordinateSystem GetTileSourceCoordinateSystem(
        CoordinateSystem declared, int srid)
    {
        return declared ?? CoordinateReferenceSystem.Get(srid)
            ?? throw new NotSupportedException("Tile source coordinate reference system is unsupported.");
    }

    /// <summary>将输出视口转换到源坐标系。</summary>
    public static Envelope TransformToSource(Envelope viewport,
        CoordinateSystem viewportCrs,
        CoordinateSystem sourceCrs)
    {
        return viewport.Transform(viewportCrs, sourceCrs);
    }

    /// <summary>将源范围转换到输出视口坐标系。</summary>
    public static Envelope TransformToViewport(Envelope sourceExtent,
        CoordinateSystem sourceCrs,
        CoordinateSystem viewportCrs)
    {
        return sourceExtent.Transform(sourceCrs, viewportCrs);
    }

    /// <summary>将矢量要素转换到输出坐标系。</summary>
    /// <param name="feature">待转换要素。</param>
    /// <param name="sourceSrid">源坐标系标识。</param>
    /// <param name="targetSrid">输出坐标系标识。</param>
    /// <exception cref="NotSupportedException">坐标系转换不可用。</exception>
    public static void TransformFeatureToViewport(Feature feature, int sourceSrid, int targetSrid)
    {
        var transformation = CoordinateReferenceSystem.CreateTransformation(sourceSrid, targetSrid)
                             ?? throw new NotSupportedException("Vector coordinate transformation is unavailable.");
        feature.Transform(transformation);
    }

    /// <summary>判断两个范围是否相交。</summary>
    public static bool Intersects(ModelExtent left, ModelExtent right)
    {
        return left.MinX < right.MaxX && right.MinX < left.MaxX &&
               left.MinY < right.MaxY && right.MinY < left.MaxY;
    }

    /// <summary>检查栅格重投影是否属于首版支持的坐标系组合。</summary>
    /// <param name="sourceSrid">源坐标系标识。</param>
    /// <param name="targetSrid">输出坐标系标识。</param>
    /// <exception cref="NotSupportedException">坐标系组合不受支持。</exception>
    public static void EnsureRasterReprojectionSupported(int sourceSrid, int targetSrid)
    {
        // 四角包络只对首版支持的经纬度与 Web Mercator 组合可靠；其他投影须等待边界加密和验证。
        if ((sourceSrid != 4326 && sourceSrid != 3857) ||
            (targetSrid != 4326 && targetSrid != 3857))
        {
            throw new NotSupportedException("Raster reprojection currently supports EPSG:4326 and EPSG:3857.");
        }
    }
}
