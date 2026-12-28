using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using NetTopologySuite.Geometries;
using Newtonsoft.Json.Linq;
using Npgsql;
using Xunit;
using ZMap.Engine.Runtime;
using ZMap.Infrastructure;
using ZMap.Model;
using ZMap.Source;
using ZMap.Source.Postgre;
using ZMap.Configuration;

namespace ZServer.Tests;

public class PostgreSnapshotLifetimeTests
{
    /// <summary>批次重复或取消时保留已发布原型，且不发布部分候选。</summary>
    /// <returns>异步读取器验证任务。</returns>
    [Fact]
    public async Task PrototypePublicationRejectsIncompleteBatch()
    {
        using var provider = new PostgreSourceProvider();
        provider.PublishPrototypes([new("roads", new PostgreSource("validation"))], CancellationToken.None);
        using var candidate = new PostgreSource("validation");
        Assert.Throws<ArgumentException>(() => provider.PublishPrototypes(
            [new("buildings", candidate), new("buildings", candidate)], CancellationToken.None));
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => provider.PublishPrototypes(
            [new("buildings", candidate)], canceled.Token));
        var info = new SourceInfo();
        await using var reader = await provider.OpenAsync(
            new DatabaseSourceDefinition { Id = "roads", Name = "roads" }, info, null, CancellationToken.None);
        Assert.NotNull(reader);
        await Assert.ThrowsAsync<ArgumentException>(() => provider.OpenAsync(
            new DatabaseSourceDefinition { Id = "buildings", Name = "buildings" }, info, null, CancellationToken.None));
    }

    /// <summary>未加引号的配置列按小写查找，不能把仅存在的大写数据库列当作可访问列。</summary>
    [Fact]
    public void DiscoveryRejectsQuotedMixedCaseColumns()
    {
        using var source = new PostgreSource("validation")
        {
            Table = "roads", Geometry = "GEOM", Id = "ID", Properties = ["NAME"]
        };
        Assert.Equal("geom", source.MetadataGeometryColumn);
        var fields = new Dictionary<string, (string Name, string Type, bool Readable)>
        {
            ["Geom"] = ("Geom", "geometry", true),
            ["id"] = ("id", "int4", true),
            ["name"] = ("name", "text", true)
        };
        Assert.Throws<DatasetValidationException>(() => source.ValidateDiscoveredFields(fields));
        fields["geom"] = ("geom", "geometry", true);
        source.ValidateDiscoveredFields(fields);
        fields.Remove("name");
        fields["Name"] = ("Name", "text", true);
        Assert.Throws<DatasetValidationException>(() => source.ValidateDiscoveredFields(fields));
    }

    /// <summary>未加引号的大写配置能够读取 PostgreSQL 返回的小写几何列。</summary>
    [Fact]
    public void FeatureReadsFoldedGeometryColumn()
    {
        using var source = new PostgreSource("validation") { Geometry = "GEOM" };
        var geometry = new Point(1, 2);
        var attributes = new Dictionary<string, dynamic> { ["geom"] = geometry, ["name"] = "road" };
        using var feature = source.CreateFeature(attributes);
        Assert.Same(geometry, feature.Geometry);
        Assert.False(attributes.ContainsKey("geom"));
        Assert.Equal("road", (string)feature["name"]);
    }

    /// <summary>固定过滤字段使用实际列名校验，避免将带引号的大写列误认为可读取。</summary>
    [Fact]
    public void FixedFilterRejectsQuotedMixedCaseColumn()
    {
        using var provider = new PostgreSourceProvider();
        var info = new SourceInfo { Fields = ImmutableArray.Create(
            new SourceField { Name = "Status", Type = "text", Readable = true },
            new SourceField { Name = "status", Type = "text", Readable = true }) };
        provider.ValidateFixedFilter("STATUS = 'open'", info);
        info = info with { Fields = [new SourceField { Name = "Status", Type = "text", Readable = true }] };
        Assert.Throws<DatasetValidationException>(() => provider.ValidateFixedFilter("status = 'open'", info));
    }

    /// <summary>旧批量和运行时共享列权限规则，并保留批次索引及固定过滤优先级。</summary>
    [Fact]
    public void SharedFieldValidationPreservesBatchIndexAndFilterOrder()
    {
        using var source = new PostgreSource("validation")
        {
            Table = "roads", Geometry = "GEOM", Id = "id", Properties = ["name"], Where = "status = 'open'"
        };
        var fields = new Dictionary<string, (string Type, bool Readable)>
        {
            ["geom"] = ("geometry", true),
            ["id"] = ("int4", true),
            ["name"] = ("text", false),
            ["status"] = ("text", false)
        };
        var batchError = Assert.Throws<DatasetValidationException>(() =>
            source.ValidateDatasetFields(fields, 3, validateFixedFilter: true));
        Assert.Equal(3, batchError.DatasetIndex);
        Assert.Equal(nameof(PostgreSource.Where), batchError.ParamName);

        var runtimeError = Assert.Throws<DatasetValidationException>(() =>
            source.ValidateDatasetFields(fields, 0, validateFixedFilter: false));
        Assert.Equal(0, runtimeError.DatasetIndex);
        Assert.Equal(nameof(PostgreSource.Properties), runtimeError.ParamName);

        fields["status"] = ("text", true);
        fields["name"] = ("text", true);
        source.ValidateDatasetFields(fields, 3, validateFixedFilter: true);
        source.ValidateDatasetFields(fields, 0, validateFixedFilter: false);
    }

    /// <summary>同一 Provider 下不同数据集共享连接池作用域，Provider 与克隆各自持有引用。</summary>
    [Fact]
    public void ProviderSharesPoolAcrossSourcesAndReleasesAfterLastOwner()
    {
        const string connection = "Host=127.0.0.1;Port=1;Database=maps;Username=reader;Timeout=1";
        using var provider = new PostgreSourceProvider();
        var providerPools = (PostgreSource.SharedPools)typeof(PostgreSourceProvider)
            .GetField("_pools", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(provider)!;
        using var resolved = new ResolvedConnectionProfile("fixture", "postgis", connection, false);
        var context = new SourceOpenContext(resolved, null, ImmutableArray<string>.Empty, null);
        var first = PostgreSourceProvider.CreateSource(new DatabaseSourceDefinition
        {
            Id = "roads", Name = "roads", ConnectionProfileId = "fixture", TableOrView = "roads"
        }, context, null, providerPools);
        var second = PostgreSourceProvider.CreateSource(new DatabaseSourceDefinition
        {
            Id = "buildings", Name = "buildings", ConnectionProfileId = "fixture", TableOrView = "buildings"
        }, context, null, providerPools);
        var sourcePools = typeof(PostgreSource)
            .GetField("_pools", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.Same(providerPools, sourcePools.GetValue(first));
        Assert.Same(providerPools, sourcePools.GetValue(second));

        var clone = (PostgreSource)first.Clone();
        Assert.Same(providerPools, sourcePools.GetValue(clone));
        var cache = (ResourceCache<(string ProfileId, string ConnectionString), NpgsqlDataSource>)
            providerPools.GetType().GetField("Cache", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(providerPools)!;

        first.Dispose();
        second.Dispose();
        // Provider 与 clone 仍持有引用，缓存保持可用。
        Assert.Throws<InvalidOperationException>(() =>
            cache.Acquire(("", connection), _ => throw new InvalidOperationException("alive")));
        provider.Dispose();
        Assert.Throws<InvalidOperationException>(() =>
            cache.Acquire(("", connection), _ => throw new InvalidOperationException("alive")));
        clone.Dispose();
        Assert.Throws<ObjectDisposedException>(() =>
            cache.Acquire(("", connection), _ => throw new InvalidOperationException("disposed")));
    }

    [Fact]
    public async Task PoolLivesUntilLastSourceCloneIsDisposed()
    {
        const string connection = "Host=127.0.0.1;Port=1;Database=maps;Username=reader;Timeout=1";
        var source = new PostgreSource(connection) { Table = "roads" };
        var clone = (PostgreSource)source.Clone();
        clone.Where = "status = 'active'";
        Assert.True(string.IsNullOrEmpty(source.Where));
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
        using var snapshots = new TestRuntimeSnapshots(async (configurations, version, cancellationToken) =>
        {
            var store = new ConfigurationModelStore([new SimulatedPostgreProvider(readable)],
                new FixedSecretResolver());
            var model = await store.BuildAsync(configurations, cancellationToken);
            return new RuntimeSnapshotBuilder().Build(model, version);
        });
        JObject Config(string field) => JObject.Parse($$"""
        {
          "connectionProfiles": { "db": { "provider": "postgis", "host": "localhost", "database": "maps", "username": "reader", "passwordSecretRef": "test" } },
          "sources": { "db": { "provider": "postgis", "profile": "db", "tableOrView": "roads" } },
          "layers": { "roads": { "source": "db", "sourceWhere": "{{field}} = 'x'" } }
        }
        """);
        var firstError = await Assert.ThrowsAsync<ModelValidationException>(() => snapshots.PublishAsync([Config("missing")]));
        Assert.Equal("layers.roads.sourceWhere", firstError.Path);
        Assert.Throws<InvalidOperationException>(() => snapshots.Acquire());
        await snapshots.PublishAsync([Config("VALID")]);
        using var old = snapshots.Acquire();
        var refreshError = await Assert.ThrowsAsync<ModelValidationException>(() => snapshots.PublishAsync([Config("missing")]));
        Assert.Equal("layers.roads.sourceWhere", refreshError.Path);
        using var current = snapshots.Acquire();
        Assert.Equal(old.Snapshot.Version, current.Snapshot.Version);
    }

    /// <summary>为隔离测试提供固定凭据，避免访问进程环境变量。</summary>
    private sealed class FixedSecretResolver : ISecretResolver
    {
        /// <inheritdoc />
        public Task<string> ResolveAsync(string secretRef, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult("test");
        }
    }

    /// <summary>模拟数据库字段发现，并使用真实 PostGIS 固定过滤验证器。</summary>
    private sealed class SimulatedPostgreProvider(bool includeUnreadable) : ISourceProvider, IDisposable
    {
        private readonly PostgreSourceProvider _validator = new();

        /// <inheritdoc />
        public string ProviderId => "postgis";
        /// <inheritdoc />
        public SourceDataKind DataKind => SourceDataKind.Vector;
        /// <inheritdoc />
        public bool SupportsFixedFilter => true;
        /// <inheritdoc />
        public void ValidateFixedFilter(string filter, SourceInfo info) =>
            _validator.ValidateFixedFilter(filter, info);
        /// <inheritdoc />
        public Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fields = ImmutableArray.CreateBuilder<SourceField>();
            fields.Add(new SourceField { Name = "valid", Type = "text", Readable = true });
            if (includeUnreadable) fields.Add(new SourceField { Name = "missing", Type = "text", Readable = false });
            return Task.FromResult(new SourceInfo { Srid = 4326, Format = "postgis", Fields = fields.ToImmutable() });
        }
        /// <inheritdoc />
        public Task<ISourceReader> OpenAsync(SourceDefinition definition, SourceInfo info, SourceOpenContext context,
            CancellationToken cancellationToken) => throw new NotSupportedException();
        /// <inheritdoc />
        public void Dispose() => _validator.Dispose();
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
