using ZMap.Model;
using ZMap.Source;

namespace ZMap.Runtime;

/// <summary>
/// 运行时图层绑定的数据源与打开上下文。
/// </summary>
/// <param name="SourceId">数据源标识。</param>
/// <param name="Definition">不可变数据源定义。</param>
/// <param name="OpenContext">打开 Reader 时复用的共享上下文。</param>
/// <param name="Info">候选阶段发现的数据源元数据。</param>
/// <param name="Provider">该数据源选定的 Provider。</param>
public sealed record RuntimeSourceBinding(
    string SourceId,
    SourceDefinition Definition,
    SourceOpenContext OpenContext,
    SourceInfo Info,
    ISourceProvider Provider)
{
    /// <summary>数据源读取形态。</summary>
    public SourceDataKind DataKind => Provider.DataKind;
}
