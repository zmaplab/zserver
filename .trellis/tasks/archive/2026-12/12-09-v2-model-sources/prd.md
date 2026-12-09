# V2 model sources

## Goal

在 core 模型之上实现数据源运行时：把连接配置、数据集定义、Provider 与 Reader 分离；由配置构建 `SourceCatalog`；Provider 发现 `SourceInfo` 并按请求打开独立的 Vector/Raster/Tile Reader。旧 `SourceStore`/`LayerStore` 暂不修改，避免中断尚未迁移的旧管线；新路径由 layers 子任务消费。

## Background

`SourceStore` 目前通过反射创建 `ISource`，`SpatialDatabaseSource` 同时持有连接字符串、表名、过滤和读取逻辑。`connectionProfiles` 只被拼成连接字符串，`SourceInfo` 不存在。直接替换旧 Store 会与 `LayerStore` 的 `sourceTable/sourceSRID` 覆盖和 `SpatialDatabaseSource` 可变属性冲突，因此本任务先建立并行新路径，并在测试中证明其可用。

## Requirements

- R1：新增 `SourceCatalogStore`，从 `connectionProfiles`、`sources`、`sourceSecurity` 构建不可变 `SourceCatalog`：
  - Profile 定义与解析后的运行时连接分离；
  - Source 定义使用 core 模型；
  - 显式 Provider 注册表，不接受任意类型名反射；
  - 重复 ID/缺失引用/非法字段在候选加载阶段拒绝，错误带配置路径。
- R2：实现 `ISecretResolver` 与默认环境变量实现（约定前缀 `ZSERVER_SECRET_`）；`passwordSecretRef` 缺失或无法解析时拒绝 Profile；解析后的密码只存在于 `ResolvedConnectionProfile` 内部，`ToString()`/日志/异常不输出。
- R3：连接资源按解析后的 Profile 稳定身份复用：多个数据集共享同一 Profile 时只有一个物理池；密码轮换/版本切换产生新身份，旧请求结束后释放旧池。PostgreSQL 连接字符串由结构化字段生成，不接受任意 `Options` 直接拼接。
- R4：新增 `ISourceProvider` 与 `ISourceReader` 契约：
  - `IVectorReader`：范围、过滤、字段投影、最大要素数、排序、取消令牌 → `IAsyncEnumerable<Feature>`；
  - `IRasterReader`：范围、目标尺寸/分辨率、波段/重采样、取消令牌 → `ImageData`；
  - `ITileReader`：GridSet、矩阵、行列、格式、取消令牌 → 瓦片；
  - Reader 为请求级，可并发独立打开；游标、事务、HTTP 响应不共享；取消/异常确定性释放。
- R5：实现 Provider：PostGIS、ShapeFile、COG GeoTIFF、GDAL GeoTIFF、远端 WMTS。首版只注册实际支持的 Provider；未实现协议（远端 WMS/XYZ/WFS）在目录构建时明确拒绝。
- R6：Provider 发现 `SourceInfo`（Srid、范围、几何类型、字段、格式、GridSet、波段）；显式配置与发现结果冲突时报错，不静默覆盖；缺失可选信息时按不支持该优化的路径工作。
- R7：提供旧配置映射辅助：
  - 旧 `connectionString` 生成运行时 Profile（不写入持久化模型、不记录密码）；
  - 旧 `sourceTable/sourceSRID` 覆盖生成独立 `DatabaseSourceDefinition`，与原 Source 共享 Profile；
  - `sourceSecurity` 的允许目录/远程端点继续生效。
- R8：单元/集成测试覆盖 Profile 复用、密钥缺失、旧连接串、SourceInfo 发现、Provider 注册拒绝、Reader 取消/释放、文件/远程策略。

## Acceptance Criteria

- [ ] `SourceCatalogStore` 能从测试 JSON 构建 Profile、Source 定义和 Provider，且不使用任意类型反射。
- [ ] 同一 Profile 的多个数据集共享池；不同 Profile 不共享；旧连接串不进入持久化模型或日志。
- [ ] Vector/Raster/Tile Reader 契约存在，至少 PostGIS/ShapeFile/COG/WMTS 中可离线验证的实现有测试；数据库/GDAL 环境限制如实标注。
- [ ] SourceInfo 发现与冲突规则有测试。
- [ ] 旧 `SourceStore`/`LayerStore` 行为不变，既有测试继续通过。
- [ ] `dotnet build` 与全量测试无新增失败。
- [ ] 敏感工作区文件未被读取/修改/提交。

## Out of Scope

- 用新 Catalog 替换旧 `SourceStore` 的生产路径（layers/integration）。
- Layer 绑定、选择、渲染。
- 远端 WMS/XYZ/WFS Reader 的完整实现。
- 连接池健康检查、自动重连与运维指标。
