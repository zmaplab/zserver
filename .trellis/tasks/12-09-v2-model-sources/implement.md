# V2 model sources 实施计划

## 前置

- 依赖 `12-09-v2-model-core` 已提交。
- 本任务不修改旧 `SourceStore`/`LayerStore` 生产路径；新增并行 Catalog，供 layers 使用。
- 不得读取/打印/修改/提交敏感工作区文件。

## Steps

1. [ ] 新增 `ZMap.Source` 运行时契约：`SourceDataKind`、`SourceOpenContext`、`ResolvedConnectionProfile`、`ISourceProvider`、`ISourceReader`、`IVectorReader`、`IRasterReader`、`ITileReader`、读取请求记录。
2. [ ] 新增 `ISecretResolver` 与 `EnvironmentSecretResolver`；实现 Profile 解析、稳定身份摘要、连接字符串构造与脱敏。
3. [ ] 新增 `SourceCatalog` 与 `SourceCatalogStore`：解析 `connectionProfiles`/`sources`/`sourceSecurity`，显式 Provider 注册表，引用/重复/字段校验；支持旧 `connectionString` 与数据集覆盖辅助。
4. [ ] 实现 Provider：
   - PostGIS：复用 `PostgreSource`，发现 Srid/Extent/Fields/GeometryType；池按 Profile 身份复用。
   - ShapeFile：复用 `ShapeFileSource`，发现字段/几何类型/范围。
   - COG：复用 `COGGeoTiffSource`，发现 Srid/Extent/Bands/Format。
   - GDAL：复用 `GDALSource`，发现 Srid/Extent/Bands/Format。
   - WMTS：复用 `RemoteWmtsSource`，发现 GridSet/Extent/Format。
5. [ ] 实现 Reader 的取消、释放、并发隔离；请求过滤只接受已校验输入并按参数化路径执行。
6. [ ] 显式配置与发现结果冲突规则：SRID、格式/扩展名、必需 WMTS 参数。
7. [ ] 测试：`SecretResolverTests`、`SourceCatalogTests`、`SourceReaderTests`；COG/ShapeFile 使用仓库 fixture；PostGIS/GDAL 环境依赖跳过并记录。
8. [ ] 运行定向测试、`dotnet build`、全量测试；确认旧路径无回归。
9. [ ] 记录验证证据、环境限制与残留风险，交独立复核。

## Validation Commands

```bash
dotnet build ZServer.sln -c Debug
dotnet test src/ZServer.Tests/ZServer.Tests.csproj --filter "FullyQualifiedName~SourceCatalogTests|FullyQualifiedName~SourceReaderTests|FullyQualifiedName~SecretResolverTests"
dotnet test src/ZServer.Tests/ZServer.Tests.csproj
```

## Review Gates

- Profile/凭据不出现在日志、异常、`ToString()`、持久化模型或缓存键。
- 同一 Profile 不复制池；不同 Profile 不误共享。
- Reader 请求级隔离；取消/异常释放。
- 旧 `SourceStore`/`LayerStore` 与既有测试无回归。
- 未注册 Provider/未实现协议明确拒绝。

## Rollback

新路径为并行实现；revert 本任务提交即可，旧管线不受影响。
