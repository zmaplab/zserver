using System;
using System.Collections.Concurrent;
using System.Threading;
using SkiaSharp;

namespace ZMap.Renderer.SkiaSharp.Internal;

/// <summary>
/// 请求目标租用的位图、画布和复用绘制缓冲。归还时由调用方清理画布状态和像素。
/// </summary>
internal sealed class SkiaRenderBuffer : IDisposable
{
    public SkiaRenderBuffer(int width, int height)
    {
        Bitmap = new SKBitmap(width, height);
        try
        {
            Canvas = new SKCanvas(Bitmap);
        }
        catch
        {
            Bitmap.Dispose();
            throw;
        }

        Scratch = new SkiaDrawingScratch();
    }

    public SKBitmap Bitmap { get; }
    public SKCanvas Canvas { get; }
    public SkiaDrawingScratch Scratch { get; }
    public int Width => Bitmap.Width;
    public int Height => Bitmap.Height;

    public void ResetCanvas()
    {
        Canvas.RestoreToCount(-1);
        Canvas.ResetMatrix();
    }

    public void Dispose()
    {
        Scratch.Dispose();
        Canvas.Dispose();
        Bitmap.Dispose();
    }
}

/// <summary>
/// 按尺寸复用渲染位图和画布，并通过总字节上限限制空闲时保留的原生内存。
/// </summary>
internal sealed class SkiaRenderBufferPool
{
    private const long MaxPooledBytes = 16L * 1024 * 1024;

    private readonly ConcurrentDictionary<(int Width, int Height), ConcurrentStack<SkiaRenderBuffer>> _buckets = new();
    private long _pooledBytes;

    public static SkiaRenderBufferPool Shared { get; } = new();

    public SkiaRenderBuffer Rent(int width, int height)
    {
        if (_buckets.TryGetValue((width, height), out var bucket) &&
            bucket.TryPop(out var buffer))
        {
            Interlocked.Add(ref _pooledBytes, -BufferBytes(buffer));
            buffer.ResetCanvas();
            return buffer;
        }

        return new SkiaRenderBuffer(width, height);
    }

    public void Return(SkiaRenderBuffer buffer)
    {
        if (buffer == null)
        {
            return;
        }

        var bytes = BufferBytes(buffer);
        if (bytes <= 0 || bytes > MaxPooledBytes)
        {
            buffer.Dispose();
            return;
        }

        var current = Interlocked.Read(ref _pooledBytes);
        while (true)
        {
            if (current + bytes > MaxPooledBytes)
            {
                buffer.Dispose();
                return;
            }

            var updated = Interlocked.CompareExchange(ref _pooledBytes, current + bytes, current);
            if (updated == current)
            {
                break;
            }

            current = updated;
        }

        buffer.ResetCanvas();
        _buckets.GetOrAdd((buffer.Width, buffer.Height), static _ => new ConcurrentStack<SkiaRenderBuffer>())
            .Push(buffer);
    }

    private static long BufferBytes(SkiaRenderBuffer buffer)
    {
        return (long)buffer.Width * buffer.Height * 4;
    }
}
