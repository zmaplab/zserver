using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NetTopologySuite.Geometries;
using Xunit;
using ZMap.Model;
using ZMap.Source;
using ZMap.Source.Postgre;

namespace ZServer.Tests;

/// <summary>验证 PostgreSQL 发现元数据跨候选/快照复用且命中时不连接数据库。</summary>
public class PostgreDiscoveryCacheTests
{
    private const string UnreachableConnection =
        "Host=127.0.0.1;Port=1;Database=maps;Username=reader;Password=test;Timeout=1";

    [Fact]
    public async Task CachedMetadataAvoidsDatabaseConnectionAndSupportsFixedFilterValidation()
    {
        PostgreDiscoveryCache.Clear();
        var definition = new DatabaseSourceDefinition
        {
            Id = "roads", Name = "roads", ConnectionProfileId = "shared",
            TableOrView = "public.roads", GeometryColumn = "geom", SourceSrid = 4326
        };
        var connection = new ResolvedConnectionProfile("shared", "postgis", UnreachableConnection, false);
        var context = new SourceOpenContext(connection, null, ImmutableArray<string>.Empty, null);
        using var seed = PostgreSourceProvider.CreateSource(definition, context, null);
        var key = PostgreDiscoveryCache.CreateKey(seed);
        PostgreDiscoveryCache.Set(key, new PostgreSourceMetadata(
            4326,
            new Envelope(0, 10, 0, 10),
            SourceGeometryType.Polygon,
            ImmutableArray.Create(
                new SourceField { Name = "geom", Type = "geometry", Readable = true },
                new SourceField { Name = "id", Type = "int4", Readable = true },
                new SourceField { Name = "name", Type = "text", Readable = true })));

        var firstProvider = new PostgreSourceProvider();
        var secondProvider = new PostgreSourceProvider();
        try
        {
            var first = await firstProvider.DiscoverBatchAsync(
                [new SourceDiscoveryRequest("roads", definition, context)], CancellationToken.None);
            var second = await secondProvider.DiscoverBatchAsync(
                [new SourceDiscoveryRequest("roads", definition, context)], CancellationToken.None);

            Assert.Equal(4326, first["roads"].Srid);
            Assert.Equal(4326, second["roads"].Srid);
            Assert.Equal(SourceGeometryType.Polygon, second["roads"].GeometryType);
            Assert.Equal(["geom", "id", "name"], second["roads"].Fields.Select(field => field.Name));
            await using var reader = await secondProvider.OpenAsync(definition, second["roads"], context,
                CancellationToken.None);
            Assert.IsAssignableFrom<IVectorReader>(reader);
        }
        finally
        {
            firstProvider.Dispose();
            secondProvider.Dispose();
            PostgreDiscoveryCache.Clear();
        }
    }

    [Fact]
    public async Task CachedMetadataStillValidatesFixedFilterColumns()
    {
        PostgreDiscoveryCache.Clear();
        var definition = new DatabaseSourceDefinition
        {
            Id = "roads", Name = "roads", ConnectionProfileId = "shared",
            TableOrView = "public.roads", GeometryColumn = "geom", SourceSrid = 4326
        };
        var connection = new ResolvedConnectionProfile("shared", "postgis", UnreachableConnection, false);
        var context = new SourceOpenContext(connection, null, ImmutableArray<string>.Empty, null);
        using var seed = PostgreSourceProvider.CreateSource(definition, context, null);
        PostgreDiscoveryCache.Set(PostgreDiscoveryCache.CreateKey(seed), new PostgreSourceMetadata(
            4326, new Envelope(0, 10, 0, 10), SourceGeometryType.Polygon,
            ImmutableArray.Create(
                new SourceField { Name = "geom", Type = "geometry", Readable = true },
                new SourceField { Name = "name", Type = "text", Readable = true })));
        using var provider = new PostgreSourceProvider();
        var configuration = Newtonsoft.Json.Linq.JObject.Parse($$"""
            {
              "sources": {
                "roads": {
                  "provider": "postgis",
                  "connectionString": "{{UnreachableConnection}}",
                  "tableOrView": "public.roads",
                  "geometryColumn": "geom",
                  "sourceSrid": 4326
                }
              },
              "layers": { "roads": { "source": "roads", "sourceWhere": "missing = 'x'" } }
            }
            """);
        try
        {
            var store = new ZMap.Configuration.ConfigurationModelStore([provider], new FixedSecretResolver());
            var error = await Assert.ThrowsAsync<ModelValidationException>(() => store.BuildAsync([configuration]));
            Assert.Equal("layers.roads.sourceWhere", error.Path);
        }
        finally
        {
            PostgreDiscoveryCache.Clear();
        }
    }

    [Fact]
    public async Task LegacyConnectionStringLayersShareProfileAndCachedDiscovery()
    {
        PostgreDiscoveryCache.Clear();
        var connection = new ResolvedConnectionProfile("shared", "postgis", UnreachableConnection, false);
        var context = new SourceOpenContext(connection, null, ImmutableArray<string>.Empty, null);
        foreach (var table in new[] { "roads", "buildings" })
        {
            var definition = new DatabaseSourceDefinition
            {
                Id = table, Name = table, ConnectionProfileId = "shared",
                TableOrView = table, GeometryColumn = "geom", SourceSrid = 4326
            };
            using var seed = PostgreSourceProvider.CreateSource(definition, context, null);
            PostgreDiscoveryCache.Set(PostgreDiscoveryCache.CreateKey(seed), new PostgreSourceMetadata(
                4326, new Envelope(0, 10, 0, 10), SourceGeometryType.Polygon,
                ImmutableArray.Create(
                    new SourceField { Name = "geom", Type = "geometry", Readable = true },
                    new SourceField { Name = "id", Type = "int4", Readable = true })));
        }

        var provider = new PostgreSourceProvider();
        try
        {
            var store = new ZMap.Configuration.ConfigurationModelStore([provider], new FixedSecretResolver());
            var model = await store.BuildAsync([Newtonsoft.Json.Linq.JObject.Parse($$"""
                {
                  "sources": {
                    "db": {
                      "provider": "postgis",
                      "connectionString": "{{UnreachableConnection}}",
                      "tableOrView": "roads",
                      "geometryColumn": "geom",
                      "sourceSrid": 4326
                    }
                  },
                  "layers": {
                    "roads": { "source": "db" },
                    "buildings": { "source": "db", "sourceTable": "buildings" }
                  }
                }
                """)]);
            using (model.Sources)
            {
                var roads = model.Sources.ResolveConnection("db");
                var buildings = model.Sources.ResolveConnection("buildings__source");
                Assert.NotNull(roads);
                Assert.Same(roads, buildings);
                Assert.True(roads.IsLegacy);
                Assert.Equal(4326, model.Sources.SourceInfos["db"].Srid);
                Assert.Equal(4326, model.Sources.SourceInfos["buildings__source"].Srid);
            }
        }
        finally
        {
            PostgreDiscoveryCache.Clear();
            provider.Dispose();
        }
    }

    private sealed class FixedSecretResolver : ZMap.Configuration.ISecretResolver
    {
        public Task<string> ResolveAsync(string secretRef, CancellationToken cancellationToken = default) =>
            Task.FromResult("test");
    }
}
