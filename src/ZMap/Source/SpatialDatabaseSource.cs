// ReSharper disable UnusedAutoPropertyAccessor.Global

using System.Threading;

namespace ZMap.Source;

public abstract class SpatialDatabaseSource(string connectionString) : VectorSourceBase
{
    /// <summary>
    /// 连接字符串
    /// todo: 要换成 db, port, user, password 的配置方式
    /// 字符串太 Tec 了，后面做 UI 不合适
    /// </summary>
    public string ConnectionString { get; } = connectionString;

    /// <summary>物理连接配置标识；旧配置可留空并按连接配置共享资源。</summary>
    public string ProfileId { get; set; }

    // /// <summary>
    // /// 数据库名
    // /// </summary>
    // public string Database { get; } = database;

    /// <summary>
    /// 表名
    /// </summary>
    public string Table { get; set; }

    /// <summary>
    /// ID 列名
    /// </summary>
    public string Id { get; set; }

    /// <summary>
    /// 图形列名
    /// </summary>
    public string Geometry { get; set; } = "geom";

    /// <summary>
    /// SQL 查询的 WHERE
    /// </summary>
    public string Where { get; set; }

    /// <summary>
    /// 数据列
    /// </summary>
    public HashSet<string> Properties { get; set; }

    public override Task LoadAsync()
    {
        return Task.CompletedTask;
    }

    /// <summary>准备数据集元数据，并在调用方取消时中止准备。</summary>
    /// <param name="cancellationToken">候选配置的取消信号。</param>
    /// <returns>数据集准备任务。</returns>
    /// <exception cref="OperationCanceledException">准备被取消。</exception>
    public override Task LoadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return LoadAsync();
    }

    /// <summary>批量准备使用相同连接的数据集；不支持批量的驱动只能接收单个数据集。</summary>
    /// <param name="sources">同一连接的数据集，不能为空。</param>
    /// <param name="cancellationToken">候选配置的取消信号。</param>
    /// <returns>数据集准备任务。</returns>
    /// <exception cref="ArgumentException">数据集列表为空或与当前驱动不匹配。</exception>
    /// <exception cref="NotSupportedException">驱动没有实现多个数据集的批量准备。</exception>
    /// <exception cref="OperationCanceledException">准备被取消。</exception>
    public virtual Task LoadBatchAsync(IReadOnlyList<SpatialDatabaseSource> sources, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sources);
        if (sources.Count == 0 || !ReferenceEquals(sources[0], this))
            throw new ArgumentException("The batch must begin with this source.", nameof(sources));
        if (sources.Count != 1)
            throw new NotSupportedException("The database provider does not support batch dataset validation.");
        return LoadAsync(cancellationToken);
    }

    public override string ToString()
    {
        return
            $"Table: {Table}, SRID: {Srid}, Geometry: {Geometry}";
    }
    
    protected static string SanitizeWhereClause(string where)
    {
        // 白名單驗證：只允許特定字段和操作符
        var allowedPattern = @"^[\w\s=<>!''"",\.\(\)]+$";
        if (!Regex.IsMatch(where, allowedPattern))
        {
            throw new ArgumentException("Invalid WHERE clause");
        }
        return where;
    }
}
