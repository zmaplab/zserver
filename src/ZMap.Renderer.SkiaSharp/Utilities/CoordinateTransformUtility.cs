using NetTopologySuite.Geometries;
using SkiaSharp;

namespace ZMap.Renderer.SkiaSharp.Utilities;

public static class CoordinateTransformUtility
{
    public static SKPoint[] WordToExtent(Envelope extent, int width, int height,
        Coordinate[] coordinates)
    {
        var points = new SKPoint[coordinates.Length];
        for (var i = 0; i < coordinates.Length; i++)
        {
            points[i] = WordToExtent(extent, width, height, coordinates[i]);
        }

        return points;
    }

    public static SKPoint WordToExtent(Envelope extent, int width, int height,
        Coordinate coordinate)
    {
        return WordToExtent(extent, width, height, coordinate.X, coordinate.Y);
    }

    /// <summary>投影单个坐标，避免为点缓冲创建临时 Coordinate。</summary>
    public static SKPoint WordToExtent(Envelope extent, int width, int height, double x, double y)
    {
        if (double.IsNaN(x) || double.IsNaN(y))
        {
            return SKPoint.Empty;
        }

        var x1 = width * (x - extent.MinX) / (extent.MaxX - extent.MinX);
        var y1 = height * (y - extent.MinY) / (extent.MaxY - extent.MinY);
        return new SKPoint((int)x1, height - (int)y1);
    }
}