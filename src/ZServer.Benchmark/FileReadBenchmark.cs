using System;
using System.IO;
using BenchmarkDotNet.Attributes;
using ZMap.Infrastructure;

namespace ZServer.Benchmark;

/// <summary>比较缓存映射和普通文件流的随机块读取。</summary>
[MemoryDiagnoser]
public class FileReadBenchmark
{
    private string _path;
    private MemoryMappedFileCache _cache;
    private readonly byte[] _buffer = new byte[4096];

    /// <summary>测试文件大小，单位 MiB。</summary>
    [Params(1, 64)]
    public int FileSizeMiB { get; set; }

    /// <summary>创建测试文件并预热映射。</summary>
    [GlobalSetup]
    public void Setup()
    {
        _path = Path.Combine(Path.GetTempPath(), $"zserver-read-{Guid.NewGuid():N}.bin");
        using (var stream = new FileStream(_path, FileMode.CreateNew, FileAccess.Write))
        {
            var data = new byte[1024 * 1024];
            new Random(42).NextBytes(data);
            for (var i = 0; i < FileSizeMiB; i++)
            {
                stream.Write(data);
            }
        }

        _cache = new MemoryMappedFileCache();
        using var lease = _cache.Acquire(_path);
        using var view = lease.CreateViewStream();
        view.ReadExactly(_buffer);
    }

    /// <summary>使用文件流读取 64 个随机块。</summary>
    [Benchmark(Baseline = true)]
    public void FileStreamRandomReads()
    {
        using var stream = File.OpenRead(_path);
        ReadBlocks(stream);
    }

    /// <summary>使用共享内存映射视图读取 64 个随机块。</summary>
    [Benchmark]
    public void MappedStreamRandomReads()
    {
        using var lease = _cache.Acquire(_path);
        using var stream = lease.CreateViewStream();
        ReadBlocks(stream);
    }

    private void ReadBlocks(Stream stream)
    {
        var blockCount = FileSizeMiB * 1024 * 1024 / _buffer.Length;
        for (var i = 0; i < 64; i++)
        {
            stream.Position = (long)((i * 7919) % blockCount) * _buffer.Length;
            stream.ReadExactly(_buffer);
        }
    }

    /// <summary>释放缓存并删除测试文件。</summary>
    [GlobalCleanup]
    public void Cleanup()
    {
        _cache?.Dispose();
        if (_path != null && File.Exists(_path))
        {
            File.Delete(_path);
        }
    }
}
