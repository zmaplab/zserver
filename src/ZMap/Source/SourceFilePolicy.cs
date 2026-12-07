namespace ZMap.Source;

/// <summary>限制文件数据源只能访问指定根目录内且不经过符号链接的路径。</summary>
public sealed class SourceFilePolicy
{
    private readonly string[] _roots;
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>创建文件访问策略。</summary>
    /// <param name="roots">允许的数据目录，至少包含一个目录。</param>
    /// <exception cref="ArgumentException">目录列表为空。</exception>
    public SourceFilePolicy(IEnumerable<string> roots)
    {
        ArgumentNullException.ThrowIfNull(roots);
        _roots = roots.Select(Path.GetFullPath).ToArray();
        if (_roots.Length == 0) throw new ArgumentException("At least one source file root is required.", nameof(roots));
    }

    /// <summary>校验文件路径及其现有的每一级目录均不为符号链接。</summary>
    /// <param name="path">需要读取的本地路径。</param>
    /// <returns>规范化绝对路径。</returns>
    /// <exception cref="ArgumentException">路径不在允许目录内或经过符号链接。</exception>
    public string Validate(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Source file path is required.", nameof(path));
        var full = Path.GetFullPath(path);
        var matchedRoot = _roots.FirstOrDefault(root => full.Equals(root, PathComparison) ||
            full.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, PathComparison));
        if (matchedRoot == null)
            throw new ArgumentException("Source file is outside the allowed roots.", nameof(path));
        var rootPath = Path.GetPathRoot(full);
        var current = rootPath;
        foreach (var part in full[rootPath.Length..]
                     .Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            if (File.Exists(current) || Directory.Exists(current))
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new ArgumentException("Source file path contains a symbolic link.", nameof(path));
            }
            else
            {
                // LinkTarget also detects dangling links, which File.Exists intentionally hides.
                if (new FileInfo(current).LinkTarget != null || new DirectoryInfo(current).LinkTarget != null)
                    throw new ArgumentException("Source file path contains a symbolic link.", nameof(path));
            }
        }
        return full;
    }
}
