# V2 model sources 实施计划

## 前置

- 依赖 `12-09-v2-model-core` 已提交。
- 本任务不修改旧 `SourceStore`/`LayerStore` 生产路径；新增并行 Catalog，供 layers 使用。
- 不得读取/打印/修改/提交敏感工作区文件。

## Steps

1. [x] 新增 `ZMap.Source` 运行时契约：`SourceDataKind`、`SourceOpenContext`、`ResolvedConnectionProfile`、`ISourceProvider`、`ISourceReader`、`IVectorReader`、`IRasterReader`、`ITileReader`、读取请求记录。
2. [x] 新增 `ISecretResolver` 与 `EnvironmentSecretResolver`；实现 Profile 解析、稳定身份摘要、连接字符串构造与脱敏。
3. [x] 新增 `SourceCatalog` 与 `SourceCatalogStore`：解析 `connectionProfiles`/`sources`/`sourceSecurity`，显式 Provider 注册表，引用/重复/字段校验；支持旧 `connectionString` 与数据集覆盖辅助。
4. [x] 实现 Provider：
   - PostGIS：复用 `PostgreSource`，发现 Srid/Extent/Fields/GeometryType；池按 Profile 身份复用。
   - ShapeFile：复用 `ShapeFileSource`，发现字段/几何类型/范围。
   - COG：复用 `COGGeoTiffSource`，发现 Srid/Extent/Bands/Format。
   - GDAL：复用 `GDALSource`，发现 Srid/Extent/Bands/Format。
   - WMTS：复用 `RemoteWmtsSource`，发现 GridSet/Extent/Format。
5. [x] 实现 Reader 的取消、释放、并发隔离；请求过滤只接受已校验输入并按参数化路径执行。
6. [x] 显式配置与发现结果冲突规则：SRID、格式/扩展名、必需 WMTS 参数。
7. [x] 测试：`SecretResolverTests`、`SourceCatalogTests`、`SourceReaderTests`；COG/ShapeFile 使用仓库 fixture；PostGIS/GDAL 环境依赖跳过并记录。
8. [x] 运行定向测试、`dotnet build`、全量测试；确认旧路径无回归。
9. [x] 记录验证证据、环境限制与残留风险，交独立复核。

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

## Verification Evidence

- `dotnet build ZServer.sln -c Debug`：成功，仅 2 条既有 `System.Drawing.Common` NU1904 漏洞公告警告。
- `dotnet build ZServer.sln -c Release`：成功，仅既有 NU1904 警告。
- 定向测试（`SourceCatalogTests|SourceReaderTests|SecretResolverTests`）：22 passed，0 failed。
  - `SecretResolverTests` 5：原始引用命中、归一化前缀命中、缺失只报引用名、空引用拒绝、取消。
  - `SourceCatalogTests` 12：同 Profile 连接共享/不同 Profile 隔离、旧连接串不进 Profiles 且脱敏、重复 Profile/Source、缺失引用、未知 Provider、非法端口、相对文件根、远端端点拒绝/放行、旧 `where` 字段拒绝、`BuildDatasetOverride`。
  - `SourceReaderTests` 5：COG fixture 元数据+瓦片读取+双重释放、ShapeFile 元数据+并发 Reader、请求过滤拒绝、已取消请求立即失败、越界文件拒绝。
- 全量测试：450 passed，4 skipped，0 failed；跳过项与基线一致（真实 PostGIS 数据集、arm64 GDAL 原生池、SLD/Function 占位）。
- 旧生产路径未修改：`SourceStore`/`LayerStore` 无改动；对旧代码仅新增 `PostgreSource.DiscoverMetadataAsync`（internal）、`RemoteSourceDefinition.Url`（迁移字段）与 `ZMap.csproj` 的 `InternalsVisibleTo`。

## Review Fixes（自检轮）

独立复核子代理因模型额度中断未返回结果，本轮以自检清单替代并完成以下修复：

1. `ResolvedConnectionProfile.ConnectionString` 由 public 改为 internal，仅对 `ZServer` 与各引擎 Provider 程序集开放 `InternalsVisibleTo`，公共 API 不暴露凭据。
2. PostGIS 元数据 SRID 始终从数据库读取（不再优先返回配置值），保证显式 `SourceSrid` 与发现值冲突可检出。
3. PostGIS 元数据 SQL 修正：`Find_SRID`/`geometry_columns` 不加 `pg_catalog.`/`public.` 前缀，遵循 search_path；`ST_EstimatedExtent` 失败（视图/缺统计）返回 null，不伪造空范围。
4. `sourceSecurity` 校验收紧：文件根必须绝对路径且非空；远端端点必须是绝对 http(s)、无 userinfo、无编码斜杠；空 `allowedRemoteEndpoints` 拒绝全部远端访问。
5. `sources` 字段按 Provider 存储形态白名单校验：数据库允许 profile/表/列字段，文件允许 file/format 字段，远端允许 endpoint/协议字段；旧 `where`、`properties` 等无法等价迁移的字段显式拒绝并报告路径（如 `sources.<id>.where`）。
6. Provider 与数据形态不匹配（如 `shapefile` Provider 配 `profile`、`cog` Provider 配端点档案）在 `sources.<id>.provider` 路径拒绝。
7. COG `SamplesPerPixel <= 0` 按未发现处理，避免 Band=0 通过 `ValidateSourceInfo`。
8. WMTS URL 组装剥离 BaseUri fragment；端点档案的非默认策略（认证/请求头/代理/超时/重试/缓存）显式 `NotSupportedException`，不静默忽略；缓存路径名对 `.`/`..`/非法字符做替换。
9. Reader 在进入查询前检查取消令牌；不支持的 Fields 投影、OrderBy、波段选择、重采样显式 `NotSupportedException`；`MaxFeatures` 在 Reader 内截断。
10. `SourceCatalog.Dispose` 释放 Providers 集合与按源注册 Provider 的并集；Provider 对同一 Source ID 重复构建时替换并释放旧原型。
11. ShapeFile 文件头按大端魔数（0x0000270A）校验；原小端读取实现恒失败。
12. PostGIS 元数据发现每源 5 个参数化查询（relation/fields/srid/type/extent），全部走 catalog 元数据而非字符串拼接。

## Design Deviations

1. Postgre/ShapeFile/COG/GDAL 的 Provider 包装位于各自引擎项目（WMTS 位于 `ZMap/Source/Providers`），而非设计草图的 `ZMap/Source/Providers` 统一目录：引擎项目引用 `ZMap`，Provider 放入 ZMap 会形成项目引用循环；宿主通过 `SourceCatalogStore` 显式注册表注入实例。
2. 旧 `RemoteSourceDefinition` 增加迁移期 `Url` 字段（设计概念表未含），用于承载旧 `sources.<id>.url` 模板；新配置应使用端点档案。
3. Provider/Reader 首版不支持字段投影、排序、波段选择、重采样；遇到即抛 `NotSupportedException`，目录字段白名单同步拒绝旧 `properties`/`where`。
4. 数据库 `Table` 采用 `schema.table` 组合传入旧引擎；V2 定义中 `Schema`/`TableOrView` 保持分离，Provider 边界组合。
5. 目录构建对每个数据源逐个调用 `DiscoverAsync`（PostGIS 每源 5 个元数据查询）；这是候选快照阶段而非请求路径，批量发现留待 layers/integration 出现实际规模需求时优化。

## Residual Risks

- 独立复核子代理因额度中断，本轮为自检；后续可补跑 `trellis-check` 复核。
- WMTS HTTP 自动重定向不受 `allowedRemoteEndpoints` 约束（既有 `RemoteWmtsSource` 行为）；需在 integration 注册 Named HttpClient 时关闭自动重定向或校验重定向目标。
- 远端端点档案的认证、请求头、代理、超时、重试与缓存策略尚未接入引擎；非默认配置被显式拒绝，接入后需同步密钥解析。
- 目录构建失败时已发现的 Provider 原型不会自动释放（Provider 实例生命周期由宿主管理）；启动失败通常伴随进程退出，影响有限。
- 真实 PostGIS 元数据发现、GDAL 原生读取、外部 WMTS 服务未在本环境验证；单测使用仓库 fixture 与 fake Provider，环境依赖按既有跳过策略标注。
- `ResolvedConnectionProfile.Dispose` 仅标记状态，托管字符串无法主动擦除；密码轮换产生新 Identity 后旧池随最后一个 Reader 释放。
