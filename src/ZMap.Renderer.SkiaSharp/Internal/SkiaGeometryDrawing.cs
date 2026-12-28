using System;
using NetTopologySuite.Geometries;
using SkiaSharp;
using ZMap.Renderer.SkiaSharp.Utilities;

namespace ZMap.Renderer.SkiaSharp.Internal;

/// <summary>
/// 将 NTS 几何投影到 SKCanvas 的共享绘制路径。旧样式渲染器与已求值渲染路径共用，
/// 避免几何类型分派和路径构建逻辑出现两份实现。
/// </summary>
internal static class SkiaGeometryDrawing
{
    /// <summary>按输出范围把几何绘制到画布。</summary>
    public static void Draw(SKCanvas canvas, SKPaint paint, Geometry geometry, Envelope extent,
        int width, int height)
    {
        using var buffer = new SkiaGeometryBuffer();
        Draw(canvas, paint, geometry, extent, width, height, buffer);
    }

    /// <summary>使用可复用路径和点位缓冲按输出范围绘制几何。</summary>
    public static void Draw(SKCanvas canvas, SKPaint paint, Geometry geometry, Envelope extent,
        int width, int height, SkiaGeometryBuffer buffer)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(paint);
        ArgumentNullException.ThrowIfNull(geometry);
        ArgumentNullException.ThrowIfNull(buffer);

        switch (geometry.OgcGeometryType)
        {
            case OgcGeometryType.MultiPolygon:
            case OgcGeometryType.MultiLineString:
            case OgcGeometryType.GeometryCollection:
            case OgcGeometryType.MultiPoint:
            case OgcGeometryType.MultiCurve:
            case OgcGeometryType.MultiSurface:
            {
                var geometries = (GeometryCollection)geometry;
                foreach (var child in geometries)
                {
                    Draw(canvas, paint, child, extent, width, height, buffer);
                }

                break;
            }
            case OgcGeometryType.Point:
            {
                DrawPoint(canvas, paint, (Point)geometry, extent, width, height);
                break;
            }
            case OgcGeometryType.LineString:
            {
                DrawLineString(canvas, paint, (LineString)geometry, extent, width, height, buffer);
                break;
            }
            case OgcGeometryType.Polygon:
            {
                DrawPolygon(canvas, paint, (Polygon)geometry, extent, width, height, buffer);
                break;
            }
            case OgcGeometryType.CircularString:
            case OgcGeometryType.CompoundCurve:
            case OgcGeometryType.CurvePolygon:
            case OgcGeometryType.Curve:
            case OgcGeometryType.Surface:
            case OgcGeometryType.PolyhedralSurface:
            case OgcGeometryType.TIN:
                throw new NotSupportedException("The geometry type is not supported by the Skia renderer.");
            default:
                throw new ArgumentOutOfRangeException();
        }
    }

    private static void DrawPoint(SKCanvas canvas, SKPaint paint, Point point, Envelope extent,
        int width, int height)
    {
        if (point.IsEmpty)
        {
            return;
        }

        var targetPoint = CoordinateTransformUtility.WordToExtent(extent, width, height, point.Coordinate);
        canvas.DrawPoint(targetPoint, paint);
    }

    private static void DrawLineString(SKCanvas canvas, SKPaint paint, LineString lineString, Envelope extent,
        int width, int height, SkiaGeometryBuffer buffer)
    {
        if (lineString.IsEmpty)
        {
            return;
        }

        var points = buffer.Transform(extent, width, height, lineString.CoordinateSequence);
        if (points.IsEmpty)
        {
            return;
        }

        var path = buffer.Path;
        path.Rewind();
        path.MoveTo(points[0]);
        for (var i = 1; i < points.Length; i++)
        {
            path.LineTo(points[i]);
        }

        canvas.DrawPath(path, paint);
    }

    private static void DrawPolygon(SKCanvas canvas, SKPaint paint, Polygon polygon, Envelope extent,
        int width, int height, SkiaGeometryBuffer buffer)
    {
        if (polygon.IsEmpty)
        {
            return;
        }

        var shellPoints = buffer.Transform(extent, width, height, polygon.Shell.CoordinateSequence);
        if (shellPoints.IsEmpty)
        {
            return;
        }

        var path = buffer.Path;
        path.Rewind();
        path.FillType = SKPathFillType.EvenOdd;
        path.MoveTo(shellPoints[0]);
        path.AddPoly(shellPoints, false);

        foreach (var polygonHole in polygon.Holes)
        {
            var holePoints = buffer.Transform(extent, width, height, polygonHole.CoordinateSequence);
            if (holePoints.IsEmpty)
            {
                continue;
            }

            path.MoveTo(holePoints[0]);
            path.AddPoly(holePoints, false);
        }

        canvas.DrawPath(path, paint);
    }
}
