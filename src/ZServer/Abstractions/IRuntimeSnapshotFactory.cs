using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using ZMap.Configuration;
using ZMap.Engine.Runtime;

namespace ZServer;

/// <summary>
/// 将原始配置文档和 SLD 文件构建为已校验的运行时快照。
/// </summary>
/// <remarks>
/// 该端口隔离配置输入格式与快照管理器；新增 YAML、数据库或管理后台配置来源时，
/// 只需提供新的工厂实现，不需要修改 <see cref="IRuntimeSnapshotManager"/>。
/// </remarks>
public interface IRuntimeSnapshotFactory
{
    /// <summary>构建候选快照；失败时释放候选资源。</summary>
    /// <param name="configurations">按优先顺序排列的配置文档。</param>
    /// <param name="version">快照管理器预留的版本号。</param>
    /// <param name="sldFiles">与配置指纹对应的已捕获 SLD 文件；可为 null。</param>
    /// <param name="cancellationToken">候选构建取消信号。</param>
    /// <returns>已完成构建和校验的候选快照；调用方负责发布或释放。</returns>
    Task<RuntimeSnapshot> BuildAsync(List<JObject> configurations, long version,
        IReadOnlyDictionary<string, byte[]> sldFiles, CancellationToken cancellationToken);

    /// <summary>从 ZMap.Configuration 规范化后的配置构建候选快照。</summary>
    /// <param name="configuration">规范化配置；不得为 null。</param>
    /// <param name="version">快照管理器预留的版本号。</param>
    /// <param name="sldFiles">与配置指纹对应的已捕获 SLD 文件；可为 null。</param>
    /// <param name="cancellationToken">候选构建取消信号。</param>
    /// <returns>已完成构建和校验的候选快照；调用方负责发布或释放。</returns>
    Task<RuntimeSnapshot> BuildAsync(NormalizedConfiguration configuration, long version,
        IReadOnlyDictionary<string, byte[]> sldFiles, CancellationToken cancellationToken)
    {
        if (configuration == null) throw new System.ArgumentNullException(nameof(configuration));
        return BuildAsync(configuration.Documents.ToList(), version, sldFiles, cancellationToken);
    }

    /// <summary>构建带部分数据源隔离信息的候选快照。</summary>
    /// <param name="configuration">规范化配置；不得为 null。</param>
    /// <param name="version">快照管理器预留的版本号。</param>
    /// <param name="sldFiles">与配置指纹对应的已捕获 SLD 文件；可为 null。</param>
    /// <param name="unavailableSources">候选构建期间隔离的数据源标识集合。</param>
    /// <param name="cancellationToken">候选构建取消信号。</param>
    /// <returns>已完成构建和校验的候选快照；调用方负责发布或释放。</returns>
    Task<RuntimeSnapshot> BuildAsync(NormalizedConfiguration configuration, long version,
        IReadOnlyDictionary<string, byte[]> sldFiles, IReadOnlyCollection<string> unavailableSources,
        CancellationToken cancellationToken)
    {
        return BuildAsync(configuration, version, sldFiles, cancellationToken);
    }
}
