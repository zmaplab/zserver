using System;
using System.Threading.Tasks;
using Xunit;
using ZMap.Source.Postgre;

namespace ZServer.Tests;

/// <summary>验证 PostgreSQL 基础 SQL 的按键缓存。</summary>
public class PostgreBaseSqlCacheTests
{
    /// <summary>相同键在有效期内复用 SQL，不同键独立缓存。</summary>
    [Fact]
    public void SameKeyReusesSqlAndDifferentKeysRemainIndependent()
    {
        var key = Guid.NewGuid().ToString();
        var first = new PostgreSource("Host=localhost") { Key = key, Table = "first" };
        var sameKey = new PostgreSource("Host=localhost") { Key = key, Table = "second" };
        var otherKey = new PostgreSource("Host=localhost") { Key = Guid.NewGuid().ToString(), Table = "second" };

        var firstSql = first.GetBaseSql();
        Assert.Same(firstSql, sameKey.GetBaseSql());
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

    /// <summary>并发查询同一键时共享同一个生成结果。</summary>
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
        Assert.All(results, result => Assert.Same(results[0], result));
    }
}
