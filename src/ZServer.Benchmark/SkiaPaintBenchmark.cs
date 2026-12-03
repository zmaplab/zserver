using BenchmarkDotNet.Attributes;
using SkiaSharp;

namespace ZServer.Benchmark;

/// <summary>
/// 测量符号渲染中画笔创建和释放的吞吐与托管分配。
/// </summary>
[MemoryDiagnoser]
public class SkiaPaintBenchmark
{
    private SKBitmap _source;

    /// <summary>
    /// 待渲染的符号数量。
    /// </summary>
    [Params(1000)]
    public int SymbolCount { get; set; }

    /// <summary>
    /// 初始化测试图像。
    /// </summary>
    [GlobalSetup]
    public void Setup()
    {
        _source = new SKBitmap(32, 32, SKColorType.Rgba8888, SKAlphaType.Premul);
    }

    /// <summary>
    /// 测量当前逐符号创建并释放画笔的实现。
    /// </summary>
    [Benchmark]
    public void DrawSymbolsWithDisposedPaint()
    {
        using var bitmap = new SKBitmap(1024, 1024);
        using var canvas = new SKCanvas(bitmap);
        var rect = new SKRect(0, 0, 32, 32);

        for (var i = 0; i < SymbolCount; i++)
        {
            using var paint = new SKPaint();
            canvas.DrawBitmap(_source, rect, paint);
        }
    }

    /// <summary>
    /// 释放测试图像。
    /// </summary>
    [GlobalCleanup]
    public void Cleanup()
    {
        _source?.Dispose();
    }
}
