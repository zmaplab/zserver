namespace ZMap;

/// <summary>在固定配置快照内解析协议目标、展开图层组并生成请求级选择。</summary>
public interface ILayerQueryService
{
    /// <summary>解析图层目标并返回请求级选择；每次调用返回独立的 Layer/Source 副本。</summary>
    /// <param name="queryList">按原始协议顺序排列的目标。</param>
    /// <param name="service">请求所属协议，用于发布服务白名单校验。</param>
    /// <param name="permissionService">按每个展开成员独立授权的服务。</param>
    /// <param name="traceIdentifier">不含凭据的请求跟踪标识。</param>
    /// <returns>包含全部展开项、最终绘制项和协议错误的请求结果。</returns>
    Task<LayerSelectionResult> SelectAsync(IReadOnlyList<LayerQuery> queryList, ServiceType service,
        IPermissionService permissionService, string traceIdentifier);

    /// <summary>枚举当前快照允许指定服务、且成员完整的目标，供能力文档做授权过滤。</summary>
    /// <param name="service">请求所属协议。</param>
    /// <param name="traceIdentifier">不含凭据的请求跟踪标识。</param>
    /// <returns>按图层与图层组配置顺序排列的可发布目标。</returns>
    Task<IReadOnlyList<LayerCapability>> GetPublishedTargetsAsync(ServiceType service, string traceIdentifier);

    /// <summary>兼容旧调用：按 WMS 规则返回首次出现的绘制图层，并必须使用真实权限服务。</summary>
    /// <param name="queryList">按原始协议顺序排列的目标。</param>
    /// <param name="permissionService">真实权限服务；兼容入口不提供无条件放行实现。</param>
    /// <param name="traceIdentifier">请求跟踪标识。</param>
    /// <returns>图层、绘制数与原始目标下标。</returns>
    Task<LayerQueryResult> GetLayersAsync(List<LayerQuery> queryList, IPermissionService permissionService,
        string traceIdentifier);
}
