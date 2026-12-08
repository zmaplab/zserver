using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;
using Npgsql;
using Xunit;
using ZMap.Infrastructure;
using ZMap.Source.Postgre;
using ZServer.Store;

namespace ZServer.Tests;

public class PostgreSnapshotLifetimeTests
{
    [Fact]
    public async Task PoolLivesUntilLastSourceCloneIsDisposed()
    {
        const string connection = "Host=127.0.0.1;Port=1;Database=maps;Username=reader;Timeout=1";
        var source = new PostgreSource(connection) { Table = "roads" };
        var clone = (PostgreSource)source.Clone();
        await Assert.ThrowsAnyAsync<Exception>(() => source.LoadAsync());
        var state = typeof(PostgreSource).GetField("_pools", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(source)!;
        var pool = (ResourceCache<(string ProfileId, string ConnectionString), NpgsqlDataSource>)state.GetType()
            .GetField("Cache", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(state)!;
        source.Dispose();
        using (pool.Acquire(("", connection), _ => throw new InvalidOperationException("Pool was unexpectedly rebuilt."))) { }
        clone.Dispose();
        Assert.Throws<ObjectDisposedException>(() =>
            pool.Acquire(("", connection), _ => throw new InvalidOperationException()));
    }

    /// <summary>使用环境提供的 PostGIS 数据集验证真实的元数据和读取权限查询。</summary>
    [ConfiguredPostgreFact]
    public async Task ConfiguredPostgisDatasetPassesRealValidation()
    {
        var connection = Environment.GetEnvironmentVariable("ZSERVER_TEST_POSTGRES_CONNECTION_STRING")!;
        var table = Environment.GetEnvironmentVariable("ZSERVER_TEST_POSTGRES_TABLE")!;
        var geometry = Environment.GetEnvironmentVariable("ZSERVER_TEST_POSTGRES_GEOMETRY") ?? "geom";
        using var source = new PostgreSource(connection) { Table = table, Geometry = geometry };
        using var second = (PostgreSource)source.Clone();
        try
        {
            await source.LoadBatchAsync([source, second], default);
        }
        catch (Exception exception)
        {
            // 连接配置可能含凭据，测试输出只报告异常类型。
            throw new InvalidOperationException($"Configured PostgreSQL validation failed ({exception.GetType().Name}).");
        }
    }

    /// <summary>过滤器列缺失或不可读时，首次发布失败且刷新保留上一版本。</summary>
    /// <param name="readable">模拟元数据是否包含不可读列。</param>
    /// <returns>异步测试任务。</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FixedFilterFieldValidationPreventsInvalidPublication(bool readable)
    {
        var fields = new Dictionary<string, (string Type, bool Readable)>
        {
            ["valid"] = ("text", true)
        };
        if (readable) fields["missing"] = ("text", false);
        using var services = new ServiceCollection().BuildServiceProvider();
        using var snapshots = new ConfigurationSnapshots(services, () => new GridSetStore(),
            () => new SldStore(Path.Combine(Path.GetTempPath(), "missing-sld-" + Guid.NewGuid().ToString("N"))),
            (source, _) =>
            {
                ((PostgreSource)source).ValidateFixedFilterFields(fields, 0);
                return Task.CompletedTask;
            });
        JObject Config(string field) => JObject.Parse($$"""
        {
          "connectionProfiles": { "db": { "provider": "postgis", "host": "localhost", "database": "maps", "username": "reader" } },
          "sources": { "db": { "profile": "db", "table": "roads", "where": "{{field}} = 'x'" } },
          "layers": { "roads": { "source": "db" } }
        }
        """);
        var firstError = await Assert.ThrowsAsync<ArgumentException>(() => snapshots.PublishAsync([Config("missing")]));
        Assert.Equal("Where", firstError.ParamName);
        Assert.Throws<InvalidOperationException>(() => snapshots.Acquire());
        await snapshots.PublishAsync([Config("VALID")]);
        using var old = snapshots.Acquire();
        var refreshError = await Assert.ThrowsAsync<ArgumentException>(() => snapshots.PublishAsync([Config("missing")]));
        Assert.Equal("Where", refreshError.ParamName);
        using var current = snapshots.Acquire();
        Assert.Equal(old.Version, current.Version);
    }

    private sealed class ConfiguredPostgreFactAttribute : FactAttribute
    {
        public ConfiguredPostgreFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ZSERVER_TEST_POSTGRES_CONNECTION_STRING")) ||
                string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ZSERVER_TEST_POSTGRES_TABLE")))
                Skip = "Optional PostgreSQL connection and dataset are not configured.";
        }
    }
}
