namespace ZMap.Source;

/// <summary>可在每次读取前重新验证路径的本地文件源。</summary>
public interface IFilePolicySource
{
    /// <summary>该数据源的文件访问策略。</summary>
    SourceFilePolicy FilePolicy { get; set; }
}
