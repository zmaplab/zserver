using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FreeSql.Internal.Model;
using Microsoft.Extensions.Logging;
using NetTopologySuite.Geometries;
using Newtonsoft.Json.Linq;
using Npgsql;
using ZMap.Infrastructure;

namespace ZMap.Source.Postgre;

public sealed class PostgreSource(string connectionString) : SpatialDatabaseSource(connectionString), IValidatedSource
{
    private static readonly Lazy<ILogger> Logger = new(Log.CreateLogger<PostgreSource>);
    private static readonly ResourceCache<(string ProfileId, string ConnectionString), NpgsqlDataSource> DataSourceCache = new(
        32,
        TimeSpan.FromMinutes(30),
        protectActiveResources: true);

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

    public override async IAsyncEnumerable<Feature> GetFeaturesAsync(
        Envelope bbox,
        string fitler,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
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
        var sql = BuildBaseSql(parameters);
        if (!string.IsNullOrWhiteSpace(fitler))
        {
            sql += " AND (" + CompileRequestFilter(JObject.Parse(fitler), parameters, 0) + ")";
        }

        if (EnvironmentVariables.EnableSensitiveDataLogging)
        {
            Logger.Value.LogInformation("{Sql} {MinX}, {MinY}, {MaxX}, {MaxY}, {SRID}", sql, bbox.MinX,
                bbox.MinY, bbox.MaxX, bbox.MaxY, Srid);
        }

        using var dataSourceLease = DataSourceCache.Acquire(
            (ProfileId ?? "", ConnectionString),
            static profile =>
            {
                var builder = new NpgsqlDataSourceBuilder(profile.ConnectionString);
                builder.UseNetTopologySuite();
                return builder.Build();
            });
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
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var attributes = new Dictionary<string, dynamic>(StringComparer.Ordinal);
            for (var i = 0; i < reader.FieldCount; i++)
            {
                attributes[reader.GetName(i)] = await reader.IsDBNullAsync(i, cancellationToken)
                    ? null
                    : reader.GetValue(i);
            }

            var f = new Feature(Geometry, attributes);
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
        return BuildBaseSql(new Dictionary<string, object>());
    }

    /// <summary>编译请求过滤器并附加到基础 SQL。</summary>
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
    private static string CompileFixedFilter(string filter, Dictionary<string, object> parameters)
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

    private static string CompileRequestFilter(JObject filter, Dictionary<string, object> parameters, int depth)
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
                var values = token is JArray array ? array : token?.Type == JTokenType.String
                    ? new JArray(token.Value<string>().Split(','))
                    : throw new ArgumentException("Request filter requires an array or comma-separated values.");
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
                parts.Add("(" + CompileRequestFilter(childFilter, parameters, depth + 1) + ")");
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
        var clone = (PostgreSource)MemberwiseClone();
        clone.Properties = Properties == null ? null : new HashSet<string>(Properties);
        return clone;
    }

    public override void Dispose()
    {
    }

}
