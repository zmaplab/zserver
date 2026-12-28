using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Threading.Tasks;
using BenchmarkDotNet.Attributes;

namespace ZServer.Benchmark;

/// <summary>
/// 比较每个请求创建文件映射与共享映射下创建视图的开销。
/// </summary>
[MemoryDiagnoser]
public class MemoryMappedFileBenchmark
{
    private string _filePath;

    /// <summary>
    /// 并发读取请求数。
    /// </summary>
    [Params(1, 32, 128)]
    public int RequestCount { get; set; }

    /// <summary>
    /// 创建测试文件和测试数据。
    /// </summary>
    [GlobalSetup]
    public void Setup()
    {
        _filePath = Path.Combine(Path.GetTempPath(), $"zserver-mmf-{Guid.NewGuid():N}.bin");
        using var stream = new FileStream(_filePath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
        stream.SetLength(64 * 1024 * 1024);
    }

    /// <summary>
    /// 测量每个请求创建和释放 MemoryMappedFile 的开销。
    /// </summary>
    [Benchmark(Baseline = true)]
    public void OpenMappingPerRequest()
    {
        Parallel.For(0, RequestCount, _ =>
        {
            using var file = MemoryMappedFile.CreateFromFile(
                _filePath,
                FileMode.Open,
                null,
                0L,
                MemoryMappedFileAccess.Read);
            using var accessor = file.CreateViewAccessor(0, 4096, MemoryMappedFileAccess.Read);
            _ = accessor.ReadByte(0);
        });
    }

    /// <summary>
    /// 测量复用映射、每个请求只创建视图的开销。
    /// </summary>
    [Benchmark]
    public void ReuseMappingPerRequest()
    {
        using var file = MemoryMappedFile.CreateFromFile(
            _filePath,
            FileMode.Open,
            null,
            0L,
            MemoryMappedFileAccess.Read);

        Parallel.For(0, RequestCount, _ =>
        {
            using var accessor = file.CreateViewAccessor(0, 4096, MemoryMappedFileAccess.Read);
            _ = accessor.ReadByte(0);
        });
    }

    /// <summary>
    /// 删除测试文件。
    /// </summary>
    [GlobalCleanup]
    public void Cleanup()
    {
        if (File.Exists(_filePath))
        {
            File.Delete(_filePath);
        }
    }
}
