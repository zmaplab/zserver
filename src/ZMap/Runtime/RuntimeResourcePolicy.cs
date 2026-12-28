using ZMap.Source;

namespace ZMap.Runtime;

/// <summary>运行时样式资源访问策略，复用候选构建阶段解析的文件白名单。</summary>
/// <param name="FilePolicy">文件访问策略；为空表示兼容的未限制模式。</param>
public sealed record RuntimeResourcePolicy(SourceFilePolicy FilePolicy)
{
    /// <summary>校验本地样式资源路径并返回规范化绝对路径。</summary>
    /// <param name="path">待访问路径。</param>
    /// <returns>允许访问时的规范化路径。</returns>
    public string Validate(string path)
    {
        return FilePolicy == null ? path : FilePolicy.Validate(path);
    }
}
