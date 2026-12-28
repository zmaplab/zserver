using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FreeSql.Internal.Model;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using NetTopologySuite.Geometries;
using Newtonsoft.Json.Linq;
using Npgsql;
using ZMap.Infrastructure;
using ZMap.Model;

namespace ZMap.Source.Postgre;

internal sealed class PostgreSource : IDisposable, IValidatedSource, IRequestFilterValidator
{
    /// <summary>数据源使用的数据库连接字符串。</summary>
    public string ConnectionString { get; }
    /// <summary>物理连接配置标识。</summary>
    public string ProfileId { get; set; }
    /// <summary>请求级数据源键。</summary>
    public string Key { get; set; }
    /// <summary>数据源名称。</summary>
    public string Name { get; set; }
    /// <summary>数据源的 EPSG 标识。</summary>
    public int Srid { get; set; }
    /// <summary>数据源的坐标参考系统。</summary>
    public ProjNet.CoordinateSystems.CoordinateSystem CoordinateSystem { get; set; }
    /// <summary>数据库表或视图名称。</summary>
    public string Table { get; set; }
    /// <summary>要素标识列名称。</summary>
    public string Id { get; set; }
    /// <summary>空间几何列名称，默认 geom。</summary>
    public string Geometry { get; set; } = "geom";
    /// <summary>固定过滤表达式。</summary>
    public string Where { get; set; }
    /// <summary>允许读取的属性列集合；null 表示未限制。</summary>
    public HashSet<string> Properties { get; set; }
    private static readonly Lazy<ILogger> Logger = new(Log.CreateLogger<PostgreSource>);
    private static bool EnableSensitiveDataLogging => string.Equals("true",
        Environment.GetEnvironmentVariable("EnableSensitiveDataLogging"),
        StringComparison.InvariantCultureIgnoreCase);
    private readonly SharedPools _pools;
    private static readonly MemoryCache BaseSqlCache = new(new MemoryCacheOptions { SizeLimit = 1024 });
    private static readonly Lock BaseSqlLock = new();
    private int _disposed;

    private readonly record struct BaseSqlCacheKey(
        string Table, string Geometry, string Id, string Properties, string Where, string OverlapOperator);

    private sealed record BaseSqlEntry(string Sql, KeyValuePair<string, object>[] Parameters);

    /// <summary>创建独立池作用域的数据源。</summary>
    /// <param name="connectionString">数据库连接字符串。</param>
    public PostgreSource(string connectionString)
    {
        ConnectionString = connectionString;
        _pools = new SharedPools();
    }

    /// <summary>使用 Provider 共享连接池作用域创建数据源。</summary>
    /// <param name="connectionString">数据库连接字符串。</param>
    /// <param name="pools">同一连接档案共享的连接池作用域。</param>
    internal PostgreSource(string connectionString, SharedPools pools)
    {
        ConnectionString = connectionString;
        _pools = pools ?? throw new ArgumentNullException(nameof(pools));
        _pools.AddRef();
    }

    // 同一 Provider 下的数据源与克隆共享池；最后一个数据源释放时同步关闭全部连接池。
    internal sealed class SharedPools
    {
        internal readonly ResourceCache<(string ProfileId, string ConnectionString), NpgsqlDataSource> Cache =
            new(32, TimeSpan.FromMinutes(30), protectActiveResources: true);
        internal int References = 1;

        internal void AddRef()
        {
            Interlocked.Increment(ref References);
        }

        internal void Release()
        {
            if (Interlocked.Decrement(ref References) == 0)
            {
                Cache.Dispose();
            }
        }
    }

    private static NpgsqlDataSource CreateDataSource((string ProfileId, string ConnectionString) profile)
    {
        var builder = new NpgsqlDataSourceBuilder(profile.ConnectionString);
        builder.UseNetTopologySuite();
        return builder.Build();
    }

    /// <summary>连接数据库并检查发布图层依赖的表、几何列和字段。</summary>
    /// <returns>数据集验证任务。</returns>
    /// <exception cref="ArgumentException">数据集定义不合法。</exception>
    /// <exception cref="InvalidOperationException">表不存在、不可读取或所需列不满足要求。</exception>
    public Task LoadAsync() => LoadAsync(CancellationToken.None);

    /// <summary>连接并验证数据集，支持取消正在执行的网络操作。</summary>
    /// <param name="cancellationToken">候选配置的取消信号。</param>
    /// <returns>数据集验证任务。</returns>
    /// <exception cref="OperationCanceledException">验证被取消。</exception>
    /// <exception cref="ArgumentException">数据集或字段无效。</exception>
    public Task LoadAsync(CancellationToken cancellationToken) => LoadBatchAsync([this], cancellationToken);

    /// <summary>使用一次参数化目录查询验证同一连接上的全部发布数据集。</summary>
    /// <param name="sources">同一连接的 PostgreSQL 数据集。</param>
    /// <param name="cancellationToken">候选配置的取消信号。</param>
    /// <returns>批量数据集验证任务。</returns>
    /// <exception cref="ArgumentException">批次为空或包含其他连接或驱动。</exception>
    /// <exception cref="DatasetValidationException">指定数据集或所需字段不可用。</exception>
    /// <exception cref="OperationCanceledException">验证被取消。</exception>
    public async Task LoadBatchAsync(IReadOnlyList<PostgreSource> sources, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sources);
        if (sources.Count == 0 || !ReferenceEquals(sources[0], this))
            throw new ArgumentException("The batch must begin with this source.", nameof(sources));
        var datasets = new PostgreSource[sources.Count];
        var relations = new string[sources.Count];
        for (var i = 0; i < sources.Count; i++)
        {
            if (sources[i] is not { } source || source.ConnectionString != ConnectionString)
                throw new ArgumentException("The batch must use the same PostgreSQL connection.", nameof(sources));
            try { source.ValidateDefinition(true); }
            catch (ArgumentException exception)
            {
                throw new DatasetValidationException(i, exception.ParamName ?? "source", "Dataset definition is invalid.");
            }
            datasets[i] = source;
            relations[i] = source.Table;
        }
        using var lease = _pools.Cache.Acquire((ProfileId ?? "", ConnectionString), CreateDataSource);
        await using var connection = await lease.Resource.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT (r.ordinality - 1)::integer, a.attname, t.typname,
                   has_column_privilege(c.oid, a.attnum, 'SELECT')
            FROM unnest(@relations) WITH ORDINALITY AS r(relation, ordinality)
            LEFT JOIN pg_catalog.pg_class c ON c.oid = pg_catalog.to_regclass(r.relation)
            LEFT JOIN pg_catalog.pg_attribute a ON a.attrelid = c.oid
                 AND a.attnum > 0 AND NOT a.attisdropped
            LEFT JOIN pg_catalog.pg_type t ON t.oid = a.atttypid
            """;
        command.Parameters.AddWithValue("relations", relations);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var columns = new Dictionary<string, (string Type, bool Readable)>[datasets.Length];
        for (var i = 0; i < columns.Length; i++)
            columns[i] = new Dictionary<string, (string Type, bool Readable)>(StringComparer.Ordinal);
        while (await reader.ReadAsync(cancellationToken))
        {
            if (!reader.IsDBNull(1))
                columns[reader.GetInt32(0)].Add(reader.GetString(1), (reader.GetString(2), reader.GetBoolean(3)));
        }
        for (var i = 0; i < datasets.Length; i++)
        {
            datasets[i].ValidateDatasetFields(columns[i], i, validateFixedFilter: true);
        }
    }

    /// <summary>使用同一数据库连接批量发现多个数据集的完整元数据。</summary>
    /// <param name="sources">同一连接上的 PostGIS 数据源；顺序决定结果索引。</param>
    /// <param name="cancellationToken">候选构建取消信号。</param>
    /// <returns>按数据集顺序排列的元数据结果。</returns>
    /// <exception cref="ArgumentNullException">数据源集合为 null。</exception>
    /// <exception cref="ArgumentException">数据源为空、连接不一致或定义无效。</exception>
    /// <exception cref="DatasetValidationException">某个数据集的字段或权限无效。</exception>
    internal static async Task<ImmutableArray<PostgreSourceMetadata>> DiscoverBatchMetadataAsync(
        IReadOnlyList<PostgreSource> sources, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sources);
        if (sources.Count == 0)
            throw new ArgumentException("PostgreSQL discovery batch cannot be empty.", nameof(sources));
        var first = sources[0];
        var relations = new string[sources.Count];
        foreach (var (source, index) in sources.Select((value, index) => (value, index)))
        {
            if (source == null || source.ConnectionString != first.ConnectionString ||
                source.ProfileId != first.ProfileId)
                throw new ArgumentException("PostgreSQL discovery batch must use one connection profile.",
                    nameof(sources));
            try
            {
                source.ValidateDefinition(true);
            }
            catch (ArgumentException exception)
            {
                throw new DatasetValidationException(index, exception.ParamName ?? "source",
                    "Dataset definition is invalid.");
            }
            relations[index] = source.Table;
        }

        using var lease = first._pools.Cache.Acquire((first.ProfileId ?? "", first.ConnectionString),
            CreateDataSource);
        await using var connection = await lease.Resource.OpenConnectionAsync(cancellationToken);
        var columns = await ReadFieldsBatchAsync(connection, relations, cancellationToken);
        var result = ImmutableArray.CreateBuilder<PostgreSourceMetadata>(sources.Count);
        for (var index = 0; index < sources.Count; index++)
        {
            var source = sources[index];
            source.ValidateDatasetFields(columns[index], index, validateFixedFilter: true);
            var relation = await source.ReadRelationAsync(connection, cancellationToken);
            var srid = await source.ReadSridAsync(connection, relation, cancellationToken);
            var geometryType = await source.ReadGeometryTypeAsync(connection, relation, cancellationToken);
            var extent = await source.ReadEstimatedExtentAsync(connection, relation, cancellationToken);
            result.Add(new PostgreSourceMetadata(srid, extent, geometryType,
                columns[index].Select(field => new SourceField
                {
                    Name = field.Key,
                    Type = field.Value.Type,
                    Readable = field.Value.Readable
                }).ToImmutableArray()));
        }
        return result.ToImmutable();
    }

    private static async Task<Dictionary<string, (string Type, bool Readable)>[]>
        ReadFieldsBatchAsync(NpgsqlConnection connection, IReadOnlyList<string> relations,
            CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT (r.ordinality - 1)::integer, a.attname, t.typname,
                   has_column_privilege(c.oid, a.attnum, 'SELECT')
            FROM unnest(@relations) WITH ORDINALITY AS r(relation, ordinality)
            LEFT JOIN pg_catalog.pg_class c ON c.oid = pg_catalog.to_regclass(r.relation)
            LEFT JOIN pg_catalog.pg_attribute a ON a.attrelid = c.oid
                 AND a.attnum > 0 AND NOT a.attisdropped
            LEFT JOIN pg_catalog.pg_type t ON t.oid = a.atttypid
            """;
        command.Parameters.AddWithValue("relations", relations.ToArray());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var columns = new Dictionary<string, (string Type, bool Readable)>[relations.Count];
        for (var index = 0; index < columns.Length; index++)
            columns[index] = new Dictionary<string, (string Type, bool Readable)>(StringComparer.Ordinal);
        while (await reader.ReadAsync(cancellationToken))
        {
            if (!reader.IsDBNull(1))
                columns[reader.GetInt32(0)][reader.GetString(1)] =
                    (reader.GetString(2), reader.GetBoolean(3));
        }
        return columns;
    }

    /// <summary>校验固定过滤器引用的字段存在且具有读取权限。</summary>
    /// <param name="fields">数据库列名称、类型及读取权限。</param>
    /// <param name="datasetIndex">批量数据集中当前数据集的索引。</param>
    /// <exception cref="DatasetValidationException">过滤器引用的列不存在或不可读取。</exception>
    internal void ValidateFixedFilterFields(IReadOnlyDictionary<string, (string Type, bool Readable)> fields, int datasetIndex)
    {
        if (string.IsNullOrWhiteSpace(Where)) return;
        var filterFields = new HashSet<string>(StringComparer.Ordinal);
        CompileFixedFilter(Where, new Dictionary<string, object>(), filterFields);
        foreach (var field in filterFields)
            if (!fields.TryGetValue(field.ToLowerInvariant(), out var info) || !info.Readable)
                throw new DatasetValidationException(datasetIndex, nameof(Where), "A fixed filter column is missing or unreadable.");
    }

    public string OverlapOperator { get; set; } = "&&";

    /// <summary>校验数据集标识和固定过滤器，拒绝无法安全迁移的旧 SQL。</summary>
    /// <param name="requireDataset">是否要求已指定数据表。</param>
    /// <exception cref="ArgumentException">标识符或固定过滤器不受支持。</exception>
    public void ValidateDefinition(bool requireDataset)
    {
        if (requireDataset || !string.IsNullOrWhiteSpace(Table))
        {
            ValidateDefinitionIdentifier(Table, true, nameof(Table));
        }
        ValidateDefinitionIdentifier(Geometry, false, nameof(Geometry));
        if (Properties != null && Properties.Count > 0)
        {
            ValidateDefinitionIdentifier(Id, false, nameof(Id));
            foreach (var property in Properties) ValidateDefinitionIdentifier(property, false, nameof(Properties));
        }
        if (!string.IsNullOrWhiteSpace(Where))
        {
            try
            {
                CompileFixedFilter(Where, new Dictionary<string, object>());
            }
            catch (Exception exception) when (exception is ArgumentException or FormatException or OverflowException)
            {
                throw new ArgumentException("Unsupported fixed filter.", nameof(Where), exception);
            }
        }
    }

    private static void ValidateDefinitionIdentifier(string value, bool qualified, string field)
    {
        try
        {
            ValidateIdentifier(value, qualified);
        }
        catch (ArgumentException exception)
        {
            throw new ArgumentException("Invalid database identifier.", field, exception);
        }
    }

    /// <summary>
    /// 发现数据集 SRID、估算范围、几何类型与字段列表，供 V2 数据源目录构建候选快照。
    /// </summary>
    /// <param name="cancellationToken">候选构建取消信号。</param>
    /// <returns>不含连接凭据的元数据。</returns>
    /// <exception cref="ArgumentException">数据集定义或表/几何列不合法。</exception>
    /// <exception cref="OperationCanceledException">发现过程被取消。</exception>
    internal async Task<PostgreSourceMetadata> DiscoverMetadataAsync(CancellationToken cancellationToken)
    {
        ValidateDefinition(true);
        using var lease = _pools.Cache.Acquire((ProfileId ?? "", ConnectionString), CreateDataSource);
        await using var connection = await lease.Resource.OpenConnectionAsync(cancellationToken);

        var relation = await ReadRelationAsync(connection, cancellationToken);
        var fields = await ReadFieldsAsync(connection, cancellationToken);
        ValidateDiscoveredFields(fields);

        var srid = await ReadSridAsync(connection, relation, cancellationToken);
        var geometryType = await ReadGeometryTypeAsync(connection, relation, cancellationToken);
        var extent = await ReadEstimatedExtentAsync(connection, relation, cancellationToken);

        return new PostgreSourceMetadata(
            srid,
            extent,
            geometryType,
            fields.Values
                .Select(field => new SourceField
                {
                    Name = field.Name,
                    Type = field.Type,
                    Readable = field.Readable
                })
                .ToImmutableArray());
    }

    /// <summary>按 PostgreSQL 未加引号标识符语义验证发现的真实列名与读取权限。</summary>
    /// <param name="fields">以数据库真实列名为键的字段类型与权限。</param>
    /// <exception cref="ArgumentNullException">字段集合为 null。</exception>
    /// <exception cref="DatasetValidationException">表、几何列或所需属性列不可读取。</exception>
    internal void ValidateDiscoveredFields(
        IReadOnlyDictionary<string, (string Name, string Type, bool Readable)> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var columns = fields.ToDictionary(field => field.Key, field => (field.Value.Type, field.Value.Readable),
            StringComparer.Ordinal);
        ValidateDatasetFields(columns, 0, validateFixedFilter: false);
    }

    /// <summary>以数据库实际列名验证单个数据集，供批量旧快照及运行时发现共享。</summary>
    /// <param name="fields">按真实列名索引的字段类型及读取权限。</param>
    /// <param name="index">数据集在当前批次中的索引。</param>
    /// <param name="validateFixedFilter">是否同时验证旧快照的固定过滤字段。</param>
    /// <exception cref="ArgumentNullException">字段集合为 null。</exception>
    /// <exception cref="DatasetValidationException">表、几何列、过滤字段或属性列不可读取。</exception>
    internal void ValidateDatasetFields(IReadOnlyDictionary<string, (string Type, bool Readable)> fields,
        int index, bool validateFixedFilter)
    {
        ArgumentNullException.ThrowIfNull(fields);
        if (fields.Count == 0)
            throw new DatasetValidationException(index, nameof(Table), "Table was not found or has no columns.");
        if (!fields.TryGetValue(Geometry.ToLowerInvariant(), out var geometry) || !geometry.Readable ||
            geometry.Type is not ("geometry" or "geography"))
            throw new DatasetValidationException(index, nameof(Geometry),
                "A readable geometry or geography column is required.");
        if (validateFixedFilter && !string.IsNullOrWhiteSpace(Where))
            ValidateFixedFilterFields(fields, index);
        if (Properties is { Count: > 0 })
        {
            foreach (var column in Properties.Append(Id))
                if (!fields.TryGetValue(column.ToLowerInvariant(), out var field) || !field.Readable)
                    throw new DatasetValidationException(index, nameof(Properties),
                        "A configured attribute column is missing or unreadable.");
        }
        else if (fields.Values.Any(field => !field.Readable))
            throw new DatasetValidationException(index, nameof(Properties), validateFixedFilter
                ? "SELECT * requires read permission on every column." : "All selected columns must be readable.");
    }

    private async Task<(string Schema, string Table)> ReadRelationAsync(NpgsqlConnection connection,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT n.nspname, c.relname
            FROM pg_catalog.pg_class c
            JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
            WHERE c.oid = pg_catalog.to_regclass(@relation)
            """;
        command.Parameters.AddWithValue("relation", Table);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            throw new DatasetValidationException(0, nameof(Table), "Table was not found.");
        }

        return (reader.GetString(0), reader.GetString(1));
    }

    private async Task<Dictionary<string, (string Name, string Type, bool Readable)>> ReadFieldsAsync(
        NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT a.attname, t.typname, has_column_privilege(c.oid, a.attnum, 'SELECT')
            FROM pg_catalog.pg_class c
            JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
            JOIN pg_catalog.pg_attribute a ON a.attrelid = c.oid
                 AND a.attnum > 0 AND NOT a.attisdropped
            LEFT JOIN pg_catalog.pg_type t ON t.oid = a.atttypid
            WHERE c.oid = pg_catalog.to_regclass(@relation)
            ORDER BY a.attnum
            """;
        command.Parameters.AddWithValue("relation", Table);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var fields = new Dictionary<string, (string Name, string Type, bool Readable)>(StringComparer.Ordinal);
        while (await reader.ReadAsync(cancellationToken))
        {
            var name = reader.GetString(0);
            fields[name] = (name, reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                reader.GetBoolean(2));
        }

        return fields;
    }

    private async Task<int?> ReadSridAsync(NpgsqlConnection connection, (string Schema, string Table) relation,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Find_SRID(@schema, @table, @geometry)";
        command.Parameters.AddWithValue("schema", relation.Schema);
        command.Parameters.AddWithValue("table", relation.Table);
        command.Parameters.AddWithValue("geometry", MetadataGeometryColumn);
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result is int value and > 0 ? value : null;
    }

    private async Task<SourceGeometryType?> ReadGeometryTypeAsync(NpgsqlConnection connection,
        (string Schema, string Table) relation, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT type
            FROM geometry_columns
            WHERE f_table_schema = @schema AND f_table_name = @table AND f_geometry_column = @geometry
            LIMIT 1
            """;
        command.Parameters.AddWithValue("schema", relation.Schema);
        command.Parameters.AddWithValue("table", relation.Table);
        command.Parameters.AddWithValue("geometry", MetadataGeometryColumn);
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return MapGeometryType(result as string);
    }

    private async Task<Envelope> ReadEstimatedExtentAsync(NpgsqlConnection connection,
        (string Schema, string Table) relation, CancellationToken cancellationToken)
    {
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT ST_XMin(e), ST_YMin(e), ST_XMax(e), ST_YMax(e)
                FROM (SELECT ST_EstimatedExtent(@schema, @table, @geometry) AS e) estimated
                """;
            command.Parameters.AddWithValue("schema", relation.Schema);
            command.Parameters.AddWithValue("table", relation.Table);
            command.Parameters.AddWithValue("geometry", MetadataGeometryColumn);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken) || reader.IsDBNull(0))
            {
                return null;
            }

            return new Envelope(reader.GetDouble(0), reader.GetDouble(2), reader.GetDouble(1), reader.GetDouble(3));
        }
        catch (PostgresException)
        {
            // 视图或缺少统计信息时估算范围不可用；不伪造空范围。
            return null;
        }
    }

    /// <summary>供 PostGIS 元数据函数使用的实际列名，与未加引号查询标识符的折叠规则一致。</summary>
    internal string MetadataGeometryColumn => Geometry.ToLowerInvariant();

    private static SourceGeometryType? MapGeometryType(string type)
    {
        return type?.ToUpperInvariant() switch
        {
            "POINT" => SourceGeometryType.Point,
            "LINESTRING" => SourceGeometryType.LineString,
            "POLYGON" => SourceGeometryType.Polygon,
            "MULTIPOINT" => SourceGeometryType.MultiPoint,
            "MULTILINESTRING" => SourceGeometryType.MultiLineString,
            "MULTIPOLYGON" => SourceGeometryType.MultiPolygon,
            "GEOMETRYCOLLECTION" => SourceGeometryType.GeometryCollection,
            _ => null
        };
    }

    public async IAsyncEnumerable<Feature> GetFeaturesAsync(
        Envelope bbox,
        string fitler,
        [EnumeratorCancellation] CancellationToken cancellationToken = default,
        IReadOnlySet<string> allowedFilterFields = null,
        int? maxFeatures = null)
    {
        ArgumentNullException.ThrowIfNull(bbox);
        if (string.IsNullOrEmpty(Geometry))
        {
            throw new ArgumentException("未设置图形在数据库中的列名");
        }

        // todo: 使用 PG 的 Simplify 达不到效果, 需要继续研究
        // sql =
        //     $"SELECT CASE WHEN ST_HasArc({Geometry}) THEN {Geometry} ELSE ST_Simplify(ST_Force2D({Geometry}), 0.00001, true) END as geom{columnSql} from (SELECT {Geometry} as geom{columnSql} FROM {Table} WHERE {@where} {Geometry} && ST_MakeEnvelope({bbox.MinX}, {bbox.MinY},{bbox.MaxX},{bbox.MaxY}, {SRID})) t";

        var parameters = new Dictionary<string, object>();
        var sql = GetRequestSql(fitler, parameters, allowedFilterFields, maxFeatures);

        if (EnableSensitiveDataLogging)
        {
            Logger.Value.LogInformation("{Sql} {MinX}, {MinY}, {MaxX}, {MaxY}, {SRID}", sql, bbox.MinX,
                bbox.MinY, bbox.MaxX, bbox.MaxY, Srid);
        }

        using var dataSourceLease = _pools.Cache.Acquire((ProfileId ?? "", ConnectionString),
            CreateDataSource);
        await using var conn = await dataSourceLease.Resource.OpenConnectionAsync(cancellationToken);
        await using var command = CreateReadCommand(conn, sql);
        command.Parameters.AddWithValue("MinX", bbox.MinX);
        command.Parameters.AddWithValue("MaxX", bbox.MaxX);
        command.Parameters.AddWithValue("MinY", bbox.MinY);
        command.Parameters.AddWithValue("MaxY", bbox.MaxY);
        command.Parameters.AddWithValue("Srid", Srid);
        foreach (var parameter in parameters)
        {
            command.Parameters.AddWithValue(parameter.Key, parameter.Value);
        }
        await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, cancellationToken);
        var fieldCount = reader.FieldCount;
        var columnNames = new string[fieldCount];
        for (var i = 0; i < fieldCount; i++)
        {
            columnNames[i] = reader.GetName(i);
        }

        while (await reader.ReadAsync(cancellationToken))
        {
            var attributes = new Dictionary<string, dynamic>(fieldCount, StringComparer.Ordinal);
            for (var i = 0; i < fieldCount; i++)
            {
                // SequentialAccess 要求按列序读取；几何等大字段按当前行分块读取，不缓存完整结果集。
                var value = await reader.GetFieldValueAsync<object>(i, cancellationToken);
                attributes[columnNames[i]] = value is DBNull ? null : value;
            }

            var f = CreateFeature(attributes);
            if (f.Geometry == null)
            {
                continue;
            }
            if (f.Geometry.SRID != -1)
            {
                yield return f;
                continue;
            }

            if (f.Geometry is GeometryCollection geometryCollection)
            {
                foreach (var geom in geometryCollection)
                {
                    geom.SRID = Srid;
                }
            }
            else
            {
                f.Geometry.SRID = Srid;
            }

            yield return f;
        }
    }

    /// <summary>从数据库实际列名构造要素，并移除几何列的属性副本。</summary>
    /// <param name="attributes">非空数据库列值集合。</param>
    /// <returns>包含解析后几何和其余属性的要素；缺少几何时几何为空。</returns>
    /// <exception cref="ArgumentNullException">属性集合为 null。</exception>
    internal Feature CreateFeature(IDictionary<string, dynamic> attributes)
    {
        ArgumentNullException.ThrowIfNull(attributes);
        return new Feature(MetadataGeometryColumn, attributes);
    }

    /// <summary>创建查询命令并保留连接配置中的命令超时。</summary>
    /// <param name="connection">数据源提供的连接。</param>
    /// <param name="sql">已参数化的查询。</param>
    /// <returns>调用方负责释放的命令。</returns>
    internal static NpgsqlCommand CreateReadCommand(NpgsqlConnection connection, string sql)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(sql);
        var command = connection.CreateCommand();
        command.CommandText = sql;
        return command;
    }

    /// <summary>根据当前数据集配置生成基础查询 SQL。</summary>
    /// <returns>当前数据集的基础 SQL。</returns>
    internal string GetBaseSql()
    {
        return GetBaseSqlEntry().Sql;
    }

    private BaseSqlEntry GetBaseSqlEntry()
    {
        var properties = Properties == null || Properties.Count == 0
            ? string.Empty
            : string.Join("\u001f", Properties.OrderBy(property => property, StringComparer.Ordinal));
        var key = new BaseSqlCacheKey(Table, Geometry, Id, properties, Where, OverlapOperator ?? string.Empty);
        if (BaseSqlCache.TryGetValue(key, out BaseSqlEntry cached))
        {
            return cached;
        }

        lock (BaseSqlLock)
        {
            if (BaseSqlCache.TryGetValue(key, out cached))
            {
                return cached;
            }

            var fixedParameters = new Dictionary<string, object>();
            var sql = BuildBaseSql(fixedParameters);
            var entry = new BaseSqlEntry(sql, fixedParameters.ToArray());
            using var cacheEntry = BaseSqlCache.CreateEntry(key);
            cacheEntry.Value = entry;
            cacheEntry.Size = 1;
            cacheEntry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(1);
            return entry;
        }
    }

    /// <summary>根据固定过滤和请求过滤构建参数化查询；两者以 AND 组合。</summary>
    /// <param name="requestFilter">请求过滤 JSON；为空时仅包含固定过滤。</param>
    /// <param name="parameters">查询参数集合，方法会追加固定和请求过滤参数。</param>
    /// <param name="allowedFilterFields">请求过滤允许引用的字段白名单。</param>
    /// <param name="maxFeatures">最大返回行数；非空时在数据库端追加参数化 LIMIT。</param>
    /// <returns>基础查询与请求过滤组合后的 SQL。</returns>
    internal string GetRequestSql(string requestFilter, Dictionary<string, object> parameters,
        IReadOnlySet<string> allowedFilterFields = null, int? maxFeatures = null)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        if (maxFeatures is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxFeatures));
        }

        var baseSql = GetBaseSqlEntry();
        foreach (var parameter in baseSql.Parameters)
        {
            parameters.Add(parameter.Key, parameter.Value);
        }

        var sql = baseSql.Sql;
        if (!string.IsNullOrWhiteSpace(requestFilter))
        {
            sql += " AND (" + CompileRequestFilter(JObject.Parse(requestFilter), parameters, 0,
                allowedFilterFields) + ")";
        }

        if (maxFeatures.HasValue)
        {
            parameters.Add("MaxFeatures", maxFeatures.Value);
            sql += " LIMIT @MaxFeatures";
        }

        return sql;
    }

    /// <summary>编译请求过滤以验证语法和参数数量；不会访问数据库。</summary>
    /// <param name="filter">请求过滤 JSON。</param>
    /// <exception cref="ArgumentException">过滤为空、不是合法 JSON、结构不受支持或过于复杂。</exception>
    public void ValidateRequestFilter(string filter)
        => ValidateFilterExpression(filter);

    /// <summary>验证受控请求过滤的语法和复杂度，不连接数据库。</summary>
    /// <param name="filter">非空 JSON 过滤。</param>
    /// <param name="allowedFilterFields"></param>
    /// <exception cref="ArgumentException">过滤为空、不是合法 JSON、结构不受支持或过于复杂。</exception>
    internal static void ValidateFilterExpression(string filter, IReadOnlySet<string> allowedFilterFields = null)
    {
        if (string.IsNullOrWhiteSpace(filter))
            throw new ArgumentException("Request filter is empty.");
        JObject token;
        try
        {
            token = JObject.Parse(filter);
        }
        catch (Newtonsoft.Json.JsonException exception)
        {
            // 对宿主保持统一的过滤参数错误契约，避免引擎依赖具体 JSON 库异常类型。
            throw new ArgumentException("Request filter is not valid JSON.", nameof(filter), exception);
        }

        CompileRequestFilter(token, new Dictionary<string, object>(), 0, allowedFilterFields);
    }

    /// <summary>编译请求过滤器并附加到基础 SQL，供既有无固定过滤的调用方使用。</summary>
    /// <param name="baseSql">基础查询。</param>
    /// <param name="filter">请求过滤器 JSON。</param>
    /// <returns>包含参数占位符的查询。</returns>
    internal string CombineFilter(string baseSql, string filter)
    {
        ArgumentNullException.ThrowIfNull(baseSql);
        return baseSql + " AND (" + CompileRequestFilter(JObject.Parse(filter), new Dictionary<string, object>(), 0) + ")";
    }

    private string BuildBaseSql(Dictionary<string, object> parameters)
    {
        ValidateIdentifier(Table, true);
        ValidateIdentifier(Geometry, false);
        if (Properties != null && Properties.Count > 0)
        {
            ValidateIdentifier(Id, false);
            foreach (var property in Properties)
            {
                ValidateIdentifier(property, false);
            }
        }

        var sqlBuilder = new StringBuilder();
        if (Properties == null || Properties.Count == 0)
        {
            sqlBuilder.Append("SELECT * ").Append("FROM ").Append(Table).Append(" WHERE ");
        }
        else
        {
            sqlBuilder.Append("SELECT");
            var containsId = false;
            foreach (var property in Properties)
            {
                if (property == Geometry)
                {
                    continue;
                }

                if (containsId == false && property == Id)
                {
                    containsId = true;
                }

                sqlBuilder.Append(' ').Append(property).Append(',');
            }

            if (!containsId)
            {
                sqlBuilder.Append(' ').Append(Id).Append(',');
            }

            sqlBuilder.Append(' ').Append(Geometry).Append(" FROM ").Append(Table).Append(" WHERE ");
        }

        if (!"ST_Intersects".Equals(OverlapOperator, StringComparison.OrdinalIgnoreCase))
        {
            sqlBuilder.Append(Geometry).Append(" && ST_MakeEnvelope(@MinX, @MinY, @MaxX, @MaxY, @Srid)");
        }
        else
        {
            sqlBuilder.Append("ST_Intersects(").Append(Geometry)
                .Append(", ST_MakeEnvelope(@MinX, @MinY, @MaxX, @MaxY, @Srid))");
        }

        if (!string.IsNullOrEmpty(Where))
        {
            sqlBuilder.Append(" AND (").Append(CompileFixedFilter(Where, parameters)).Append(')');
        }

        return sqlBuilder.ToString();
    }

    private static void ValidateIdentifier(string value, bool qualified)
    {
        var pattern = qualified ? @"^[a-zA-Z_][a-zA-Z0-9_$]*(\.[a-zA-Z_][a-zA-Z0-9_$]*)?$" : @"^[a-zA-Z_][a-zA-Z0-9_$]*$";
        if (string.IsNullOrWhiteSpace(value) || !Regex.IsMatch(value, pattern, RegexOptions.CultureInvariant))
        {
            throw new ArgumentException("Invalid database identifier.");
        }
    }

    private static string AddParameter(Dictionary<string, object> parameters, object value)
    {
        var name = "filter" + parameters.Count.ToString(CultureInfo.InvariantCulture);
        parameters.Add(name, value);
        return "@" + name;
    }

    // 固定过滤器只接受 AND 连接的简单比较；不支持的旧 SQL 必须显式迁移。
    private static string CompileFixedFilter(string filter, Dictionary<string, object> parameters, ISet<string> fields = null)
    {
        var pattern = @"\G\s*(?<field>[a-zA-Z_][a-zA-Z0-9_$]*)\s*(?<op><>|!=|<=|>=|=|<|>)\s*(?<value>'(?:''|[^'])*'|-?\d+(?:\.\d+)?|true|false)\s*(?<next>AND\b|$)";
        var sql = new StringBuilder();
        var position = 0;
        while (position < filter.Length)
        {
            var match = Regex.Match(filter, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
            if (position > 0)
            {
                match = Regex.Match(filter[position..], pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
            }
            if (!match.Success || match.Length == 0)
            {
                throw new ArgumentException("Unsupported fixed filter; use AND-connected comparisons.");
            }
            var raw = match.Groups["value"].Value;
            fields?.Add(match.Groups["field"].Value);
            object value = raw.StartsWith("'") ? raw[1..^1].Replace("''", "'")
                : bool.TryParse(raw, out var boolean) ? boolean
                : decimal.Parse(raw, CultureInfo.InvariantCulture);
            if (sql.Length > 0) sql.Append(" AND ");
            sql.Append(match.Groups["field"].Value).Append(' ').Append(match.Groups["op"].Value)
                .Append(' ').Append(AddParameter(parameters, value));
            position += match.Length;
            if (match.Groups["next"].Value.Length == 0 && position != filter.Length)
            {
                throw new ArgumentException("Unsupported fixed filter.");
            }
            if (match.Groups["next"].Value.Length > 0 && position == filter.Length)
            {
                throw new ArgumentException("Incomplete fixed filter.");
            }
        }
        return sql.ToString();
    }

    // 仅使用 FreeSql DynamicFilter 的操作符/逻辑语义将 JSON 过滤编译为参数化 SQL，避免拼接用户输入。
    private static string CompileRequestFilter(JObject filter, Dictionary<string, object> parameters, int depth,
        IReadOnlySet<string> allowedFilterFields = null)
    {
        if (depth > 16 || parameters.Count >= 256)
        {
            throw new ArgumentException("Request filter is too complex.");
        }
        string ownCondition = null;
        var field = filter.GetValue("field", StringComparison.OrdinalIgnoreCase)?.Value<string>();
        if (!string.IsNullOrEmpty(field))
        {
            ValidateIdentifier(field, false);
            if (allowedFilterFields != null && !allowedFilterFields.Contains(field))
                throw new ArgumentException("Request filter field is not allowed.");
            var op = filter.GetValue("operator", StringComparison.OrdinalIgnoreCase)?.ToString();
            if (int.TryParse(op, out var numericOperator) &&
                Enum.IsDefined(typeof(DynamicFilterOperator), numericOperator))
            {
                op = ((DynamicFilterOperator)numericOperator).ToString();
            }
            var token = filter.GetValue("value", StringComparison.OrdinalIgnoreCase);
            if (op?.Equals("Contains", StringComparison.OrdinalIgnoreCase) == true)
            {
                if (token is not JValue { Type: JTokenType.String } text)
                {
                    throw new ArgumentException("Contains requires a string value.");
                }
                var escaped = text.Value<string>().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
                ownCondition = field + " LIKE " + AddParameter(parameters, "%" + escaped + "%") + " ESCAPE E'\\\\'";
            }
            else if (op?.Equals("Any", StringComparison.OrdinalIgnoreCase) == true ||
                     op?.Equals("NotAny", StringComparison.OrdinalIgnoreCase) == true ||
                     op?.Equals("Range", StringComparison.OrdinalIgnoreCase) == true)
            {
                var values = token as JArray;
                if (values == null)
                {
                    if (token?.Type != JTokenType.String)
                        throw new ArgumentException("Request filter requires an array or comma-separated values.");
                    values = new JArray();
                    foreach (var value in token.Value<string>().Split(','))
                        values.Add(value);
                }
                if (values.Count == 0 || values.Count > 256 - parameters.Count ||
                    (op.Equals("Range", StringComparison.OrdinalIgnoreCase) && values.Count != 2))
                {
                    throw new ArgumentException("Invalid request filter value count.");
                }
                var placeholders = new List<string>();
                foreach (var value in values)
                {
                    if (value is not JValue scalar || scalar.Type is JTokenType.Null or JTokenType.Undefined)
                    {
                        throw new ArgumentException("Request filter requires scalar values.");
                    }
                    placeholders.Add(AddParameter(parameters, scalar.Value));
                }
                ownCondition = op.Equals("Range", StringComparison.OrdinalIgnoreCase)
                    ? field + " >= " + placeholders[0] + " AND " + field + " < " + placeholders[1]
                    : field + (op.Equals("NotAny", StringComparison.OrdinalIgnoreCase) ? " NOT IN (" : " IN (") +
                      string.Join(", ", placeholders) + ")";
            }
            else
            {
                var sqlOperator = op?.ToLowerInvariant() switch
                {
                    "equal" or "equals" or "eq" => "=",
                    "notequal" => "<>",
                    "greaterthan" => ">",
                    "greaterthanorequal" => ">=",
                    "lessthan" => "<",
                    "lessthanorequal" => "<=",
                    _ => throw new ArgumentException("Unsupported request filter operator.")
                };
                if (token is not JValue scalar || scalar.Type is JTokenType.Null or JTokenType.Undefined)
                {
                    throw new ArgumentException("Request filter requires a scalar value.");
                }
                ownCondition = field + " " + sqlOperator + " " + AddParameter(parameters, scalar.Value);
            }
        }
        var parts = new List<string>();
        if (filter.GetValue("filters", StringComparison.OrdinalIgnoreCase) is JArray children)
        {
            foreach (var child in children)
            {
                if (child is not JObject childFilter) throw new ArgumentException("Invalid request filter.");
                parts.Add("(" + CompileRequestFilter(childFilter, parameters, depth + 1,
                    allowedFilterFields) + ")");
            }
        }
        var logic = filter.GetValue("logic", StringComparison.OrdinalIgnoreCase)?.ToString();
        if (int.TryParse(logic, out var numericLogic) &&
            Enum.IsDefined(typeof(DynamicFilterLogic), numericLogic))
        {
            logic = ((DynamicFilterLogic)numericLogic).ToString();
        }
        var join = string.IsNullOrEmpty(logic) || logic.Equals("and", StringComparison.OrdinalIgnoreCase) ? " AND "
            : logic.Equals("or", StringComparison.OrdinalIgnoreCase) ? " OR "
            : throw new ArgumentException("Unsupported request filter logic.");
        if (parts.Count == 0) return ownCondition ?? throw new ArgumentException("Empty request filter.");
        var childrenCondition = "(" + string.Join(join, parts) + ")";
        return ownCondition == null ? childrenCondition : ownCondition + " AND " + childrenCondition;
    }

    public Envelope Envelope => null;

    public PostgreSource Clone()
    {
        // return new PostgreSource(ConnectionString, Database)
        // {
        //     Table= Table,
        //     Id= Id,
        //     Geometry= Geometry,
        //     Where= Where,
        //     Name= Name,
        //     Properties= Properties.ToHashSet(),
        //     Srid= Srid,
        // };
        var clone = (PostgreSource)MemberwiseClone();
        clone.Properties = Properties == null ? null : new HashSet<string>(Properties);
        clone._disposed = 0;
        _pools.AddRef();
        return clone;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _pools.Release();
        }
    }

}
