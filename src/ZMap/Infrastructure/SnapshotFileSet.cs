using System.Threading;

namespace ZMap.Infrastructure;

/// <summary>为一个配置版本持有本地数据文件副本和对应内存映射，最后一个持有者负责释放。</summary>
public sealed class SnapshotFileSet : IDisposable
{
    private readonly string _directory;
    private int _released;

    private SnapshotFileSet(string directory, string file)
    {
        _directory = directory;
        File = file;
        Mappings = new MemoryMappedFileCache();
    }

    /// <summary>快照主文件的私有路径。</summary>
    public string File { get; }

    /// <summary>仅属于此文件版本的内存映射缓存。</summary>
    public MemoryMappedFileCache Mappings { get; }

    /// <summary>将主文件和要求的同名配套文件复制到私有目录。</summary>
    /// <param name="source">主文件路径，必须存在。</param>
    /// <param name="requiredExtensions">必须存在的配套文件扩展名。</param>
    /// <param name="optionalExtensions">存在时复制的配套文件扩展名。</param>
    /// <param name="optionalSuffixes">存在时复制、追加在完整文件名后的配套文件后缀。</param>
    /// <returns>独立持有文件内容的快照。</returns>
    /// <exception cref="IOException">文件缺失、复制失败或复制期间源发生变化。</exception>
    public static SnapshotFileSet Create(string source, string[] requiredExtensions, string[] optionalExtensions,
        string[] optionalSuffixes = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentNullException.ThrowIfNull(requiredExtensions);
        ArgumentNullException.ThrowIfNull(optionalExtensions);
        var root = Path.Combine(Path.GetTempPath(), "zserver-snapshot-" + Guid.NewGuid().ToString("N"));
        if (OperatingSystem.IsWindows())
            Directory.CreateDirectory(root);
        else
            Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            var destination = Path.Combine(root, Path.GetFileName(source));
            var copies = new List<(string Source, string Destination)> { (source, destination) };
            foreach (var extension in requiredExtensions)
                copies.Add((Path.ChangeExtension(source, extension), Path.ChangeExtension(destination, extension)));
            foreach (var extension in optionalExtensions)
            {
                var sidecar = Path.ChangeExtension(source, extension);
                if (System.IO.File.Exists(sidecar))
                    copies.Add((sidecar, Path.ChangeExtension(destination, extension)));
            }
            foreach (var suffix in optionalSuffixes ?? [])
                if (System.IO.File.Exists(source + suffix))
                    copies.Add((source + suffix, destination + suffix));
            var stamps = copies.Select(copy => GetStamp(copy.Source)).ToArray();
            for (var i = 0; i < copies.Count; i++)
                System.IO.File.Copy(copies[i].Source, copies[i].Destination);
            for (var i = 0; i < copies.Count; i++)
                if (GetStamp(copies[i].Source) != stamps[i])
                    throw new IOException("Snapshot source changed while it was being copied.");
            return new SnapshotFileSet(root, destination);
        }
        catch
        {
            Directory.Delete(root, recursive: true);
            throw;
        }
    }

    private static (long Length, DateTime Updated) GetStamp(string source)
    {
        var info = new FileInfo(source);
        if (!info.Exists) throw new FileNotFoundException("Snapshot source file was not found.", source);
        return (info.Length, info.LastWriteTimeUtc);
    }

    /// <summary>释放一个持有引用，最后一个引用关闭映射并删除私有文件。</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _released, 1) != 0) return;
        try { Mappings.Dispose(); }
        finally { Directory.Delete(_directory, recursive: true); }
    }
}
