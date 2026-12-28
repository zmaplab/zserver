using System;
using System.Linq;
using NetTopologySuite.Geometries;
using ProjNet.CoordinateSystems;
using ZMap.Model;
using ZMap.Runtime;
using ZMap.Source;
using ZMap.TileGrid;

namespace ZMap.Engine.Rendering.Spatial;

/// <summary>瓦片图层读取所需的源网格、范围和坐标系解析结果。</summary>
internal sealed record TileCoverage(
    GridSet GridSet,
    Grid Grid,
    GridArea Area,
    Envelope SourceViewport,
    CoordinateSystem SourceCrs,
    CoordinateSystem ViewportCrs);

/// <summary>将输出视口解析为瓦片数据源需要读取的网格与瓦片范围。</summary>
internal static class TileCoverageResolver
{
    /// <summary>解析瓦片覆盖范围；图层范围不相交或没有有效瓦片时返回 null。</summary>
    /// <param name="request">渲染请求。</param>
    /// <param name="layer">目标图层。</param>
    /// <param name="info">数据源发现信息。</param>
    /// <param name="tileReader">瓦片 Reader。</param>
    /// <param name="zoom">输出缩放。</param>
    /// <returns>覆盖范围；无交集时返回 null。</returns>
    public static TileCoverage Resolve(RenderRequest request, RuntimeLayer layer, SourceInfo info,
        ITileReader tileReader, Zoom zoom)
    {
        if (tileReader is not ISpatialTileReader spatial || spatial.GridSet == null || info.Srid == null)
        {
            throw new NotSupportedException(
                "Tile source must expose its source grid and coordinate reference system.");
        }

        var gridSet = spatial.GridSet;
        var sourceCrs = ViewportTransformer.GetTileSourceCoordinateSystem(spatial.CoordinateSystem,
            info.Srid.Value);
        var viewportCrs = ViewportTransformer.GetViewportCoordinateSystem(request.Srid);
        var sourceViewport = ViewportTransformer.TransformToSource(request.Viewport.Extent, viewportCrs, sourceCrs);
        if (layer.Envelope is { } layerBounds &&
            !ViewportTransformer.Intersects(layerBounds, sourceViewport.ToModelExtent()))
        {
            return null;
        }

        // 矩阵级别属于输出网格，不能作为源网格的比例尺分母或矩阵编号。
        var grid = (zoom.Units == ZoomUnits.Scale
                       ? gridSet.GetNearestLevel(zoom.Value)
                       : gridSet.GridLevels.Values
                           .Where(level => double.IsFinite(level.Resolution) && level.Resolution > 0)
                           .MinBy(level => Math.Abs(level.Resolution -
                                                    sourceViewport.Width / request.Viewport.Width)))
                   ?? throw new InvalidOperationException("Tile source has no usable grid level.");
        var area = gridSet.GetIntersectingGridArea(sourceViewport, grid);
        return area.IsEmpty
            ? null
            : new TileCoverage(gridSet, grid, area, sourceViewport, sourceCrs, viewportCrs);
    }
}
