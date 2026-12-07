// ReSharper disable UnusedAutoPropertyAccessor.Global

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
