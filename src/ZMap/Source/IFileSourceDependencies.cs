using ZMap.Model;

namespace ZMap.Source;

/// <summary>文件数据源的关联文件声明；用于刷新指纹和安全白名单检查。</summary>
public interface IFileSourceDependencies
{
    /// <summary>返回主文件之外需要随数据源一起检测的关联文件路径。</summary>
    /// <param name="source">文件数据源定义；不得为 null。</param>
    /// <returns>关联文件路径集合；不包含主文件本身。</returns>
    IEnumerable<string> GetDependentFiles(FileSourceDefinition source);
}
