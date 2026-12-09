# V2 model sources 技术设计

## 1. 文件布局

```text
src/ZMap/Source/
├── SourceDataKind.cs
├── SourceOpenContext.cs
├── ResolvedConnectionProfile.cs
├── ISourceProvider.cs
├── ISourceReader.cs
├── IVectorReader.cs
├── IRasterReader.cs
├── ITileReader.cs
├── VectorReadRequest.cs
├── RasterReadRequest.cs
├── TileReadRequest.cs
├── SourceCatalog.cs
└── Providers/
    ├── PostgreSourceProvider.cs
    ├── ShapeFileSourceProvider.cs
    ├── CogSourceProvider.cs
    ├── GdalSourceProvider.cs
    └── WmtsSourceProvider.cs
src/ZServer/Store/SourceCatalogStore.cs
src/ZServer/Secrets/ISecretResolver.cs
src/ZServer/Secrets/EnvironmentSecretResolver.cs
```

测试：`src/ZServer.Tests/SourceCatalogTests.cs`、`SourceReaderTests.cs`、`SecretResolverTests.cs`。

## 2. 运行时连接

```csharp
public sealed class ResolvedConnectionProfile : IDisposable
{
    public string ProfileId { get; }
    public string Provider { get; }
    public string Identity { get; }      // 由 profile + 凭据版本计算的稳定摘要
    public bool IsLegacy { get; }
    // 连接字符串仅在内部使用；不暴露 Password 属性
    internal string ConnectionString { get; }
    public PoolingOptions Pooling { get; }
    public TimeSpan? ConnectionTimeout { get; }
    public TimeSpan? CommandTimeout { get; }
    public string SslMode { get; }
    public void Dispose();
}
```

- `Identity` 使用 SHA-256（profile ID + 结构化字段 + 凭据版本），不包含明文密码。
- `ToString()` 只输出 `ProfileId`/`Provider`/`Identity` 摘要，不输出连接串。
- 解析流程：`ConnectionProfileDefinition` → `ISecretResolver.ResolveAsync(passwordSecretRef)` → 结构化 `NpgsqlConnectionStringBuilder` → `ResolvedConnectionProfile`。
- 默认 `ISecretResolver` 读取环境变量 `ZSERVER_SECRET_<归一化引用>`；引用为空/缺失/值为空时抛 `ConfigurationValidationException`（或 `ModelValidationException` 等价路径错误），消息不含值。
- 旧 `connectionString` 走 `LegacyConnectionProfileFactory`：直接构造 `ResolvedConnectionProfile`，`IsLegacy=true`，不进入 `ConnectionProfileDefinition`、不写日志。

## 3. Provider 与 Reader

```csharp
public enum SourceDataKind { Vector, Raster, Tile }

public sealed record SourceOpenContext(
    ResolvedConnectionProfile Connection,
    SourceFilePolicy FilePolicy,
    ImmutableArray<string> AllowedRemoteEndpoints,
    IHttpClientFactory HttpClientFactory);

public interface ISourceProvider
{
    string ProviderId { get; }
    SourceDataKind DataKind { get; }
    Task<SourceInfo> DiscoverAsync(SourceDefinition definition, SourceOpenContext context, CancellationToken ct);
    Task<ISourceReader> OpenAsync(SourceDefinition definition, SourceInfo info, SourceOpenContext context, CancellationToken ct);
}

public interface ISourceReader : IAsyncDisposable
{
    SourceInfo Info { get; }
}

public interface IVectorReader : ISourceReader
{
    IAsyncEnumerable<Feature> QueryAsync(VectorReadRequest request, CancellationToken ct);
}

public interface IRasterReader : ISourceReader
{
    Task<ImageData> ReadAsync(RasterReadRequest request, CancellationToken ct);
}

public interface ITileReader : ISourceReader
{
    Task<ImageData> ReadAsync(TileReadRequest request, CancellationToken ct);
}
```

读取请求：

```csharp
public sealed record VectorReadRequest(
    ModelExtent Extent, string Filter, ImmutableArray<string> Fields,
    int? MaxFeatures, string OrderBy, TimeSpan? Timeout);

public sealed record RasterReadRequest(
    ModelExtent Extent, int Width, int Height,
    ImmutableArray<int> Bands, string Resampling);

public sealed record TileReadRequest(
    string GridSet, string Matrix, long Column, long Row, string Format);
```

- 请求过滤必须已由选择/校验层完成语法与字段检查；Reader 只做参数化执行，不拼接原始字符串。
- Reader 在打开时固定 `SourceInfo` 与连接/端点身份；查询期间不读取配置 Store。
- 取消贯穿到驱动命令/HTTP 请求；取消后关闭 reader/command/response。
- 首版 Provider 复用现有引擎类作为内部实现：
  - `PostgreSourceProvider` 包装 `PostgreSource`；
  - `ShapeFileSourceProvider` 包装 `ShapeFileSource`；
  - `CogSourceProvider` 包装 `COGGeoTiffSource`；
  - `GdalSourceProvider` 包装 `GDALSource`；
  - `WmtsSourceProvider` 包装 `RemoteWmtsSource`。
  这些引擎类不再直接作为配置模型暴露；后续可逐步下沉为 Reader 内部实现。

## 4. SourceCatalog

```csharp
public sealed class SourceCatalog : IDisposable
{
    public ImmutableDictionary<string, ConnectionProfileDefinition> Profiles { get; }
    public ImmutableDictionary<string, SourceDefinition> Sources { get; }
    public IReadOnlyCollection<ISourceProvider> Providers { get; }
    public ISourceProvider GetProvider(SourceDefinition definition);
    public ResolvedConnectionProfile ResolveConnection(SourceDefinition definition);
    public void Dispose();
}
```

构建步骤：

1. 读取所有配置中的 `connectionProfiles`，重复 ID 拒绝；校验字段。
2. 读取 `sourceSecurity`：`allowedFileRoots`（默认当前目录）、`allowedRemoteEndpoints`；拒绝空项/相对路径/非 http(s) 端点。
3. 解析每个 `sources.<id>`：
   - `provider`/`type` 必填或由 Profile 推导；
   - 结构化字段 → `DatabaseSourceDefinition`/`FileSourceDefinition`/`RemoteSourceDefinition`；
   - 旧 `connectionString` → 运行时 Profile + 无 ProfileId 的 DatabaseSourceDefinition（或由调用方传入 legacy profile 标识）。
4. 选择 Provider：按显式注册表（`ProviderId` + `SourceDataKind`）匹配；未注册/协议不支持时抛配置错误。
5. 调用 `DiscoverAsync` 构建 `SourceInfo`；显式 `SourceSrid` 与发现 SRID 冲突时报错。
6. 返回不可变 `SourceCatalog`；任何失败释放已解析的 Profile/Reader。

## 5. 旧配置映射

- `SourceCatalogStore.BuildDatasetOverride(SourceDefinition source, string table, int? srid)`：
  - 仅允许 `DatabaseSourceDefinition`；
  - 返回新的 `DatabaseSourceDefinition`，共享 `ConnectionProfileId`，不复制 Profile/池；
  - 字段路径由调用方补充为 `layers.<name>.sourceTable`/`sourceSRID`。
- 旧 `sources.<id>.connectionString`：
  - 生成 `ResolvedConnectionProfile`，`IsLegacy=true`；
  - 不写入 `SourceCatalog.Profiles`（避免把明文连接串持久化到模型）；
  - 由 `SourceCatalogStore` 内部字典按 SourceId 保存，生命周期与 Catalog 一致。
- `sourceSecurity` 语义保持上一轮：文件路径必须位于允许根目录；远程只访问允许端点。新 Provider 必须复用同一 `SourceFilePolicy`。

## 6. SourceInfo 发现规则

| Provider | 必发现 | 可选/按能力 |
|---|---|---|
| PostGIS | Srid、Extent、Fields、GeometryType | Format 固定 `postgis` |
| ShapeFile | Srid、Extent、Fields、GeometryType | Format `shapefile` |
| COG | Srid、Extent、Bands、Format | GridSet、Fields 无 |
| GDAL | Srid、Extent、Bands、Format | GridSet |
| WMTS | Srid、Extent、GridSet、Format | Fields 无 |

- 显式 `SourceSrid` 与发现值不一致：拒绝并报告 `sources.<id>.srid`。
- 文件扩展名与 `format` 不一致：拒绝。
- 缺 Extent：`SourceInfo.Extent=null`，调用方不得用空范围裁剪；缺 Fields：不得假定字段下推可用。
- 发现失败不得伪造空值；候选快照失败。

## 7. 连接池与生命周期

- `PostgreSourceProvider` 持有 `ResourceCache<(string ProfileIdentity, string Provider), NpgsqlDataSource>`，按 `Identity` 复用；`SourceCatalog.Dispose` 释放 Provider。
- 每个 Reader 从 Provider 借用连接/数据源，不拥有池；Reader 释放时归还。
- 旧引擎 `PostgreSource` 的内部 `SharedPools` 可暂时复用；新 Provider 必须确保同一 Profile 的多个数据集不各自创建独立池。
- 密码轮换/配置版本变化生成新 `Identity`；旧请求使用旧池，最后一个 Reader 释放后关闭。
- HTTP Reader 使用 `IHttpClientFactory`，不把请求专属凭据写入共享客户端。

## 8. 测试

- `SecretResolverTests`：环境变量命中、缺失、空值、引用归一化；错误消息不含值。
- `SourceCatalogTests`：
  - 两个 `connectionProfiles` + 三个数据集：同 Profile 池身份相同，不同 Profile 不同；
  - 旧 `connectionString` 可用且 `Profiles` 不含明文；
  - 重复 Source/Profile、缺失引用、未知 Provider、非法端口/池参数报字段路径；
  - `sourceSecurity` 拒绝越界文件和未允许远程端点；
  - `sourceTable/sourceSRID` 辅助生成独立定义并共享 Profile。
- `SourceReaderTests`：
  - COG fixture 发现 Srid/Extent/Bands/Format；
  - ShapeFile fixture 发现字段/几何类型；
  - 取消 token 在打开/读取前生效；Reader 释放幂等；
  - 并发两个 Reader 不共享游标/状态。
- 环境限制：真实 PostGIS、GDAL 原生池按现有跳过策略标注；不得伪造通过。

## 9. 兼容与风险

- 旧 `SourceStore`/`LayerStore` 保持不变，避免与 `sourceTable/sourceSRID` 可变覆盖冲突；新 Catalog 由 layers 消费。
- 旧引擎类可能要求 `IHttpClientFactory`/`FilePolicy` 在 Load 前注入；Provider 必须显式设置并验证，不依赖共享可变静态状态。
- `PostgreSource` 的 `Where`/`Properties` 可变；新 Reader 在每次打开时基于不可变请求构造引擎副本，不能把请求过滤写回共享对象。
- 首版不实现远端 WMS/XYZ/WFS；目录构建时拒绝，文档记录后续范围。
