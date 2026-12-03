using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Dapper;
using FreeSql.Internal.Model;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using NetTopologySuite.Geometries;
using Newtonsoft.Json;
using Npgsql;
using ZMap.Infrastructure;
using DataType = FreeSql.DataType;

namespace ZMap.Source.Postgre;

public sealed class PostgreSource(string connectionString) : SpatialDatabaseSource(connectionString)
{
    private static readonly Lazy<ILogger> Logger = new(Log.CreateLogger<PostgreSource>);
    private static readonly MemoryCache BaseSqlCache = new(new MemoryCacheOptions { SizeLimit = 1024 });
    private static readonly object BaseSqlLock = new();
    private static readonly ResourceCache<string, NpgsqlDataSource> DataSourceCache = new(
        32,
        TimeSpan.FromMinutes(30),
        StringComparer.Ordinal);

    public string OverlapOperator { get; set; } = "&&";

    private readonly Lazy<IFreeSql> _freeSql = new(() =>
        new FreeSql.FreeSqlBuilder()
            .UseConnectionString(DataType.PostgreSQL, connectionString)
            .Build());

    public override async IAsyncEnumerable<Feature> GetFeaturesAsync(
        Envelope bbox,
        string fitler,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(Geometry))
        {
            throw new ArgumentException("未设置图形在数据库中的列名");
        }

        // todo: 使用 PG 的 Simplify 达不到效果, 需要继续研究
        // sql =
        //     $"SELECT CASE WHEN ST_HasArc({Geometry}) THEN {Geometry} ELSE ST_Simplify(ST_Force2D({Geometry}), 0.00001, true) END as geom{columnSql} from (SELECT {Geometry} as geom{columnSql} FROM {Table} WHERE {@where} {Geometry} && ST_MakeEnvelope({bbox.MinX}, {bbox.MinY},{bbox.MaxX},{bbox.MaxY}, {SRID})) t";

        var baseSql = GetBaseSql();

        var sql = !string.IsNullOrEmpty(fitler) ? CombineFilter(baseSql, fitler) : baseSql;

        if (EnvironmentVariables.EnableSensitiveDataLogging)
        {
            Logger.Value.LogInformation("{Sql} {MinX}, {MinY}, {MaxX}, {MaxY}, {SRID}", sql, bbox.MinX,
                bbox.MinY, bbox.MaxX, bbox.MaxY, Srid);
        }

        using var dataSourceLease = DataSourceCache.Acquire(
            ConnectionString,
            static connectionString =>
            {
                var builder = new NpgsqlDataSourceBuilder(connectionString);
                builder.UseNetTopologySuite();
                return builder.Build();
            });
        await using var conn = await dataSourceLease.Resource.OpenConnectionAsync(cancellationToken);
        await foreach (var x in conn.QueryUnbufferedAsync(
                           sql,
                           new { bbox.MinX, bbox.MaxX, bbox.MinY, bbox.MaxY, Srid },
                           commandTimeout: 30).WithCancellation(cancellationToken))
        {
            var f = new Feature(Geometry, x);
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

    /// <summary>按数据源键获取基础查询 SQL；缺少键时直接构建。</summary>
    /// <returns>根据当前配置构建或缓存的基础 SQL。</returns>
    internal string GetBaseSql()
    {
        if (string.IsNullOrWhiteSpace(Key))
        {
            return BuildBaseSql();
        }

        if (BaseSqlCache.TryGetValue(Key, out string cached))
        {
            return cached;
        }

        lock (BaseSqlLock)
        {
            return BaseSqlCache.GetOrCreate(Key, entry =>
            {
                entry.SetSize(1);
                entry.SetAbsoluteExpiration(TimeSpan.FromMinutes(1));
                return BuildBaseSql();
            });
        }
    }

    private string BuildBaseSql()
    {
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

            sqlBuilder.Append(' ').Append(Geometry).Append(" WHERE ");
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
            var sanitized = SanitizeWhereClause(Where);
            sqlBuilder.Append(" AND ").Append(sanitized);
        }

        return sqlBuilder.ToString();
    }

    internal string CombineFilter(string baseSql, string filter)
    {
        var select = _freeSql.Value.Select<object>().WithSql(baseSql);
        var filterInfo = JsonConvert.DeserializeObject<DynamicFilterInfo>(filter);
        select = select.WhereDynamicFilter(filterInfo);
        return select.ToSql();
    }

    public override Envelope Envelope => null;

    public override ISource Clone()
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
        return (ISource)MemberwiseClone();
    }

    public override void Dispose()
    {
    }

}
