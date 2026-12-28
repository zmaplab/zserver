using System;
using System.Collections.Generic;
using System.IO;

namespace ZServer.Store;

/// <summary>捕获同一刷新批次的 SLD 文件内容，供指纹计算和候选构建复用。</summary>
internal static class SldFileCapture
{
    /// <summary>按文件名排序读取 SLD 目录中的全部文件内容。</summary>
    /// <param name="directory">非空的 SLD 目录路径；目录不存在时返回空集合。</param>
    /// <returns>以文件名排序的文件内容集合。</returns>
    /// <exception cref="ArgumentException">目录路径为空。</exception>
    /// <exception cref="IOException">目录或文件读取失败。</exception>
    internal static IReadOnlyDictionary<string, byte[]> Capture(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        var files = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        if (Directory.Exists(directory))
            foreach (var file in Directory.GetFiles(directory))
                files.Add(Path.GetFileName(file), File.ReadAllBytes(file));
        return files;
    }
}
