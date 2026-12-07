# Data access and resource ownership

The codebase uses Dapper/Npgsql and some FreeSql, not a common EF Core DbContext or migrations pipeline. `src/ZMap.Source.Postgre/PostgreSource.cs` streams features with `QueryUnbufferedAsync` and `WithCancellation`, and acquires/disposes a pooled `NpgsqlDataSource` lease and connection. `src/ZServer/Store/SourceStore.cs` currently clones Source objects per lookup; its independent store refreshes are legacy behavior, not an atomic snapshot.

```csharp
using var dataSourceLease = DataSourceCache.Acquire(
    ConnectionString,
    static connectionString =>
    {
        var builder = new NpgsqlDataSourceBuilder(connectionString);
        builder.UseNetTopologySuite();
        return builder.Build();
    });
await using var conn = await dataSourceLease.Resource.OpenConnectionAsync(cancellationToken);
```

For V2, keep connection/profile ownership separate from the selected logical dataset; a request borrows readers and releases them on completion or cancellation. Reuse a bounded pool per resolved profile, not per Layer. Validate table/column identifiers against trusted metadata, parameterize query values and spatial bounds, and do not splice request predicates into SQL. The existing `PostgreSource.GetBaseSql` and `CombineFilter` paths build SQL strings; treat them as legacy debt, not examples to copy. Batch related queries; do not query once per feature or in a loop. Page in the database with `page`/`limit` where applicable. If EF Core is introduced, use `EntityTypeConfigurationBase`, explicit eager loading and indexed high-frequency keys.

`V2/模型设计.md` specifies candidate snapshot validation and atomic publication: a failed refresh retains the previous version, and old resources live until in-flight requests finish.
