using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Npgsql;
using Xunit;
using ZMap.Source.Postgre;

namespace ZServer.Tests;

/// <summary>验证 PostgreSQL 基础 SQL 按数据集配置隔离。</summary>
public class PostgreBaseSqlCacheTests
{
    /// <summary>读取命令继承连接配置中的超时，不由数据源覆盖。</summary>
    [Fact]
    public void ReadCommandUsesProfileTimeout()
    {
        using var connection = new NpgsqlConnection("Host=localhost;Command Timeout=17");
        using var command = PostgreSource.CreateReadCommand(connection, "SELECT 1");
        Assert.Equal(17, command.CommandTimeout);
    }
    /// <summary>相同键的数据集仍按各自表名生成 SQL。</summary>
    [Fact]
    public void SameKeyReusesSqlAndDifferentKeysRemainIndependent()
    {
        var key = Guid.NewGuid().ToString();
        var first = new PostgreSource("Host=localhost") { Key = key, Table = "first" };
        var sameKey = new PostgreSource("Host=localhost") { Key = key, Table = "second" };
        var otherKey = new PostgreSource("Host=localhost") { Key = Guid.NewGuid().ToString(), Table = "second" };

        var firstSql = first.GetBaseSql();
        Assert.Contains("FROM first", firstSql);
        Assert.Contains("FROM second", sameKey.GetBaseSql());
        Assert.Contains("FROM second", otherKey.GetBaseSql());
    }

    /// <summary>未设置键时直接构建，配置修改应立即生效。</summary>
    [Fact]
    public void MissingKeyUsesCurrentConfiguration()
    {
        var source = new PostgreSource("Host=localhost") { Table = "first" };
        Assert.Contains("FROM first", source.GetBaseSql());
        source.Table = "second";
        Assert.Contains("FROM second", source.GetBaseSql());
    }

    /// <summary>并发生成查询时结果保持一致。</summary>
    [Fact]
    public async Task ConcurrentRequestsReuseSql()
    {
        var source = new PostgreSource("Host=localhost") { Key = Guid.NewGuid().ToString(), Table = "items" };
        var tasks = new Task<string>[32];
        for (var i = 0; i < tasks.Length; i++)
        {
            tasks[i] = Task.Run(source.GetBaseSql);
        }

        var results = await Task.WhenAll(tasks);
        Assert.All(results, result => Assert.Equal(results[0], result));
    }

    /// <summary>字段投影必须从对应的数据表读取。</summary>
    [Fact]
    public void ProjectionIncludesSourceTable()
    {
        var source = new PostgreSource("Host=localhost")
        {
            Table = "public.roads",
            Id = "id",
            Properties = new HashSet<string> { "name" }
        };
        Assert.Contains("FROM public.roads WHERE", source.GetBaseSql());
    }

    /// <summary>不可信表名及能够绕过空间条件的固定过滤器必须被拒绝。</summary>
    [Fact]
    public void RejectsUnsafeIdentifiersAndPredicates()
    {
        var source = new PostgreSource("Host=localhost") { Table = "roads; DROP TABLE roads" };
        Assert.Throws<ArgumentException>(() => source.GetBaseSql());
        source.Table = "roads";
        source.Where = "id = 1 OR 1 = 1";
        Assert.Throws<ArgumentException>(() => source.GetBaseSql());
    }

    /// <summary>固定过滤值和请求过滤值均只能以参数形式进入查询。</summary>
    [Fact]
    public void FiltersUseParameters()
    {
        var source = new PostgreSource("Host=localhost") { Table = "roads", Where = "name = 'secret' AND id > 10" };
        var sql = source.GetBaseSql();
        Assert.DoesNotContain("secret", sql);
        Assert.Contains("name = @filter0 AND id > @filter1", sql);
        var request = source.CombineFilter("SELECT * FROM roads WHERE true", """{"field":"name","operator":"Equal","value":"secret"}""");
        Assert.DoesNotContain("secret", request);
        Assert.Contains("name = @filter0", request);
        Assert.Throws<ArgumentException>(() => source.CombineFilter("SELECT 1 WHERE true", """{"field":"id OR true","operator":"Equal","value":1}"""));
    }

    /// <summary>克隆后的字段集合互不影响。</summary>
    [Fact]
    public void CloneHasIndependentProperties()
    {
        var source = new PostgreSource("Host=localhost") { Properties = new HashSet<string> { "name" } };
        var clone = (PostgreSource)source.Clone();
        clone.Properties.Add("other");
        Assert.DoesNotContain("other", source.Properties);
    }
}
