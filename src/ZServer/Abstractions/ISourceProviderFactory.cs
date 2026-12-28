using System.Collections.Generic;
using ZMap.Source;

namespace ZServer;

/// <summary>
/// 为单次配置候选创建独立的数据源 Provider 实例。
/// </summary>
/// <remarks>
/// Provider 持有连接池和文件快照等候选级资源，不能跨候选复用。
/// </remarks>
public interface ISourceProviderFactory
{
    /// <summary>
    /// 创建一组新的 Provider 实例；调用方按候选所有权释放。
    /// </summary>
    /// <returns>按固定顺序排列的 Provider 实例。</returns>
    IReadOnlyList<ISourceProvider> Create();
}
