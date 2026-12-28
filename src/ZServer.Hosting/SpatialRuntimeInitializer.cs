using System;
using NetTopologySuite;
using NetTopologySuite.Geometries;
using NetTopologySuite.Geometries.Implementation;

namespace ZServer.Hosting;

/// <summary>API、SiloHost 共享的空间运行时初始化。</summary>
public static class SpatialRuntimeInitializer
{
    /// <summary>默认空间参考系统，与 WMS/WMTS 的默认 EPSG:4326 语义保持一致。</summary>
    public const int DefaultSrid = 4326;

    /// <summary>初始化 NTS 全局几何工厂服务。</summary>
    /// <param name="defaultSrid">默认几何 SRID；必须大于 0。</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="defaultSrid"/> 不是正数。</exception>
    public static void Initialize(int defaultSrid = DefaultSrid)
    {
        if (defaultSrid <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(defaultSrid), "Default SRID must be positive.");
        }

        NtsGeometryServices.Instance = new NtsGeometryServices(
            CoordinateArraySequenceFactory.Instance,
            PrecisionModel.Floating.Value,
            defaultSrid,
            GeometryOverlay.Legacy,
            new CoordinateEqualityComparer());
    }
}
