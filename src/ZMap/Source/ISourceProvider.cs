using System.Threading;
using ZMap.Model;
using ZMap.TileGrid;

namespace ZMap.Source;

/// <summary>
/// 数据源 Provider 契约：发现元数据并按请求打开独立的 Reader。
/// </summary>
/// <remarks>
/// Provider 由宿主显式注册，按稳定 <see cref="ProviderId"/> 选择；
/// 不接受任意 CLR 类型名反射。Provider 可以持有连接池/文件快照等共享资源，
/// 但不得持有请求级游标、事务或 HTTP 响应。
/// </remarks>
public interface ISourceProvider : ISourceProviderDescriptor
{
    /// <summary>
    /// 是否支持在数据源侧按 <c>QueryOptions.OrderBy</c> 排序；不支持时发布期拒绝该配置。
    /// </summary>
    bool SupportsOrderBy => false;

    /// <summary>是否支持受控 JSON 请求过滤；未声明时必须拒绝包含过滤的请求。</summary>
    bool SupportsRequestFilter => false;

    /// <summary>验证受控请求过滤的语法和复杂度，不访问数据源。</summary>
    /// <param name="filter">非空过滤表达式。</param>
    /// <exception cref="ArgumentException">表达式不合法。</exception>
    /// <exception cref="NotSupportedException">Provider 不支持过滤。</exception>
    void ValidateRequestFilter(string filter) =>
        throw new NotSupportedException("The source provider does not support request filtering.");

    /// <summary>验证请求过滤语法、数据源字段权限和图层字段白名单。</summary>
    /// <param name="filter">非空过滤表达式。</param>
    /// <param name="info">候选阶段发现的数据源字段元数据。</param>
    /// <param name="allowedFields">图层允许使用的字段；为空表示使用数据源可读字段。</param>
    /// <exception cref="ArgumentNullException">字段元数据为空。</exception>
    void ValidateRequestFilter(string filter, SourceInfo info, IReadOnlySet<string> allowedFields = null)
    {
        ArgumentNullException.ThrowIfNull(info);
        ValidateRequestFilter(filter);
    }

    /// <summary>是否支持在数据源侧安全执行旧版固定过滤。</summary>
    bool SupportsFixedFilter => false;

    /// <summary>是否支持数据库源定义中的 ID 列及属性列限制。</summary>
    bool SupportsSourceProperties => false;

    /// <summary>不访问数据源，验证旧版固定过滤的语法及其引用字段。</summary>
    /// <param name="filter">非空固定过滤表达式。</param>
    /// <param name="info">已发现的数据源字段和访问权限。</param>
    /// <exception cref="ArgumentException">过滤不合法或引用不可读字段。</exception>
    /// <exception cref="NotSupportedException">Provider 不支持旧版固定过滤。</exception>
    void ValidateFixedFilter(string filter, SourceInfo info) =>
        throw new NotSupportedException("The source provider does not support fixed filtering.");

    /// <summary>
    /// 发现数据源元数据；候选快照构建失败时不得发布。
    /// </summary>
    /// <param name="definition">数据源定义；类型必须与 Provider 匹配。</param>
    /// <param name="context">共享连接/文件/远端策略。</param>
    /// <param name="cancellationToken">候选构建取消信号。</param>
    /// <returns>发现的元数据；无法发现的字段保留 null/空集合。</returns>
    Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
        CancellationToken cancellationToken);

    /// <summary>
    /// 为单次请求打开独立 Reader。
    /// </summary>
    /// <param name="definition">数据源定义。</param>
    /// <param name="info">候选阶段发现的元数据，用于固定 SRID/范围/字段。</param>
    /// <param name="context">共享连接/文件/远端策略。</param>
    /// <param name="cancellationToken">请求取消信号。</param>
    /// <returns>调用方负责释放的 Reader。</returns>
    Task<ISourceReader> OpenAsync(SourceDefinition definition, SourceInfo info, SourceOpenContext context,
        CancellationToken cancellationToken);
}

/// <summary>可按连接批量发现多个数据源的 Provider 扩展契约。</summary>
public interface IBatchSourceProvider
{
    /// <summary>按请求顺序发现同一批数据源。</summary>
    /// <param name="requests">非空批量发现请求；请求必须属于同一 Provider 连接分组。</param>
    /// <param name="cancellationToken">候选构建取消信号。</param>
    /// <returns>按请求数据源标识索引的发现结果。</returns>
    /// <exception cref="ArgumentNullException">请求集合为 null。</exception>
    /// <exception cref="OperationCanceledException">发现被取消。</exception>
    Task<IReadOnlyDictionary<string, SourceInfo>> DiscoverBatchAsync(
        IReadOnlyList<SourceDiscoveryRequest> requests, CancellationToken cancellationToken);
}

/// <summary>Provider 批量发现所需的数据源定义与打开上下文。</summary>
/// <param name="SourceId">稳定数据源标识。</param>
/// <param name="Definition">数据源定义。</param>
/// <param name="Context">包含解析连接和访问策略的上下文。</param>
public sealed record SourceDiscoveryRequest(
    string SourceId, SourceDefinition Definition, SourceOpenContext Context);

/// <summary>
/// 数据源 Reader 基契约，表示一次请求独占的读取会话。
/// </summary>
/// <remarks>
/// Reader 必须在成功、异常与取消路径确定性释放；不得跨请求复用。
/// </remarks>
public interface ISourceReader : IAsyncDisposable
{
    /// <summary>
    /// 打开时固定的数据源元数据。
    /// </summary>
    SourceInfo Info { get; }
}

/// <summary>
/// 矢量 Reader，按范围与过滤读取要素。
/// </summary>
public interface IVectorReader : ISourceReader
{
    /// <summary>
    /// 流式读取指定范围内的要素。
    /// </summary>
    /// <param name="request">读取范围、过滤、字段与数量限制；过滤必须已通过安全校验。</param>
    /// <param name="cancellationToken">请求取消信号。</param>
    /// <returns>按 Provider 返回顺序流式产出的要素。</returns>
    IAsyncEnumerable<Feature> QueryAsync(VectorReadRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// 栅格 Reader，按范围与目标尺寸读取影像。
/// </summary>
public interface IRasterReader : ISourceReader
{
    /// <summary>
    /// 读取指定地理范围的影像。
    /// </summary>
    /// <param name="request">范围、目标尺寸、波段与重采样。</param>
    /// <param name="cancellationToken">请求取消信号。</param>
    /// <returns>影像数据；范围不相交时返回 null。</returns>
    Task<ImageData> ReadAsync(RasterReadRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// 瓦片 Reader，按矩阵行列读取预切片。
/// </summary>
public interface ITileReader : ISourceReader
{
    /// <summary>
    /// 读取指定矩阵行列的瓦片。
    /// </summary>
    /// <param name="request">矩阵集、矩阵、行列与格式。</param>
    /// <param name="cancellationToken">请求取消信号。</param>
    /// <returns>瓦片影像；越界或不存在时返回 null。</returns>
    Task<ImageData> ReadAsync(TileReadRequest request, CancellationToken cancellationToken);
}

/// <summary>提供请求期间有效的源瓦片网格，以便按数据源坐标和分辨率定位瓦片。</summary>
/// <remarks>网格由 Reader 持有；调用方只能读取，不得修改，Reader 释放后不得继续使用。</remarks>
public interface ISpatialTileReader : ITileReader
{
    /// <summary>源数据实际使用的瓦片网格，不是输出请求使用的网格。</summary>
    GridSet GridSet { get; }

    /// <summary>源数据实际坐标系；未提供时调用方可根据已验证的 SRID 查找。</summary>
    CoordinateSystem CoordinateSystem { get; }
}
