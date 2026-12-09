using System;
using System.Collections.Immutable;
using System.Threading;
using System.Threading.Tasks;
using ZMap.Model;

namespace ZMap.Source;

/// <summary>
/// 数据源 Provider 契约：发现元数据并按请求打开独立的 Reader。
/// </summary>
/// <remarks>
/// Provider 由宿主显式注册，按稳定 <see cref="ProviderId"/> 选择；
/// 不接受任意 CLR 类型名反射。Provider 可以持有连接池/文件快照等共享资源，
/// 但不得持有请求级游标、事务或 HTTP 响应。
/// </remarks>
public interface ISourceProvider
{
    /// <summary>
    /// Provider 稳定标识，例如 <c>postgis</c>、<c>shapefile</c>、<c>cog</c>、<c>gdal</c>、<c>wmts</c>。
    /// </summary>
    string ProviderId { get; }

    /// <summary>
    /// Provider 提供的数据读取形态。
    /// </summary>
    SourceDataKind DataKind { get; }

    /// <summary>
    /// 是否支持在数据源侧按 <c>QueryOptions.OrderBy</c> 排序；不支持时发布期拒绝该配置。
    /// </summary>
    bool SupportsOrderBy => false;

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
