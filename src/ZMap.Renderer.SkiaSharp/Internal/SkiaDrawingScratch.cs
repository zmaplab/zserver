using System;
using NetTopologySuite.Geometries;
using SkiaSharp;
using ZMap.Renderer.SkiaSharp.Utilities;

namespace ZMap.Renderer.SkiaSharp.Internal;

/// <summary>
/// 请求目标内复用绘制对象，避免按要素反复创建原生画笔、路径和投影点数组。
/// </summary>
internal sealed class SkiaDrawingScratch : IDisposable
{
    public SKPaint FillPaint { get; } = new();
    public SKPaint LinePaint { get; } = new();
    public SKPaint MarkerPaint { get; } = new();
    public SKPaint TextPaint { get; } = new();
    public SKPaint TextBackgroundPaint { get; } = new();
    public SKPath TextOutlinePath { get; } = new();
    public SkiaGeometryBuffer Geometry { get; } = new();

    public void Dispose()
    {
        TextOutlinePath.Dispose();
        TextBackgroundPaint.Dispose();
        TextPaint.Dispose();
        MarkerPaint.Dispose();
        LinePaint.Dispose();
        FillPaint.Dispose();
        Geometry.Dispose();
    }
}

/// <summary>
/// 几何绘制的可复用路径和投影点缓冲。同一渲染目标内按顺序复用，不跨并发请求共享。
/// </summary>
internal sealed class SkiaGeometryBuffer : IDisposable
{
    private SKPoint[] _points = [];

    public SKPath Path { get; } = new();

    /// <summary>将坐标序列投影到输出画布坐标，并写入可复用缓冲区。</summary>
    public Span<SKPoint> Transform(Envelope extent, int width, int height, CoordinateSequence sequence)
    {
        var count = sequence.Count;
        if (count == 0)
        {
            return Span<SKPoint>.Empty;
        }

        if (_points.Length < count)
        {
            var capacity = Math.Max(count, Math.Max(16, _points.Length * 2));
            _points = new SKPoint[capacity];
        }

        for (var i = 0; i < count; i++)
        {
            _points[i] = CoordinateTransformUtility.WordToExtent(extent, width, height,
                sequence.GetX(i), sequence.GetY(i));
        }

        return _points.AsSpan(0, count);
    }

    public void Dispose()
    {
        Path.Dispose();
    }
}
