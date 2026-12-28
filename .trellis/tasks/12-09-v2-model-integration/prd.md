# V2 model integration

## Goal

把 WMS、WMTS、XYZ 三个协议入口全部切换到 `RuntimeSnapshot` + `RenderService`，随后删除旧 Store、旧类型与临时适配器，完成新旧像素对照、文档更新和全量验证。本任务结束后，仓库中只保留 V2 模型一条生产路径。

## Background

前五个子任务分别建立了 core 模型、SourceCatalog、StyleRule/Symbolizer、运行时图层图与 RenderService，但协议入口仍走旧的 `LayerStore`/`Map.GetImageAsync`。只有切换入口并删除旧类型，`12-09` 的模型重构才算真正完成；否则仍是上一轮“行为修复 + 适配补丁”的状态。

## Requirements

- R1：协议切换：
  - WMS `GetCapabilities`/`GetMap`/`GetFeatureInfo` 使用 `RuntimeSnapshot` 的模型、`RuntimeLayerQueryService` 的选择结果与 `RenderService` 渲染；
  - WMTS `GetCapabilities`/`GetTile` 使用同一快照与渲染入口，保留 `SnapshotTileCache` 的版本化、授权先于缓存、失败不缓存、取消释放语义；
  - XYZ 使用同一快照与渲染入口，保留缓存语义；
  - 能力文档的格式来自后端探测后的 `ImageBackendCapabilities`，只广告可请求、已授权、服务允许的目标。
- R2：Orleans 边界：
  - grain 契约继续只传稳定数据（图层名、样式、范围、尺寸、格式、CRS、过滤、环境参数），不传运行时对象；
  - API 与 Silo 必须同版本部署，`RequestContext` 信任边界保持既有部署约束；
  - 非 HTTP 入口显式传入取消令牌与跟踪标识。
- R3：配置刷新：
  - `RefreshConfigService` 用 `RuntimeSnapshots.PublishAsync` 原子发布；失败保留旧版本并记录可定位错误；
  - 首启失败不提供半成品图；`ConfigurationSnapshots` 迁移完成后删除或退化为内部实现；
  - 旧快照在最后一个租约释放后清理。
- R4：删除旧类型与旧路径（零引用后执行）：
  - `Map`、`Map.GetImageAsync`；
  - `LayerStore`、`SourceStore`、`StyleGroupStore`、`IStyleGroupStore`、`SldStore` 旧装配逻辑；
  - `ISource`/`IVectorSource`/`IRasterSource`/`ITiledSource`/`SpatialDatabaseSource` 及旧引擎的 `ISource` 实现形态；
  - `StyleGroup`、`Style`、`FillStyle`、`LineStyle`、`TextStyle`、`SymbolStyle`、`RasterStyle`、`VectorStyle`、`ResourceFillStyle`、`SpriteFillStyle`、`SpriteLineStyle`；
  - 公共 `IGraphicsService` 契约退化为 Skia 后端内部实现（如仍需保留，改名并标 internal）；
  - 临时适配器 `LegacySourceAdapter`/`LegacyStyleAdapter`/`RuntimeLayerRenderer`；
  - 示例、Benchmark、测试与 `AGENTS.md`/`docs` 中的旧类型引用同步更新。
- R5：像素对照：
  - 用 render 任务建立的固定合成数据，对同一请求比较切换前后输出；
  - 容差：纯色/线/alpha 每通道 ≤ 2；文字按包围盒 ≤ 1px、覆盖率 ≤ 5%；栅格每通道 ≤ 2；
  - 已确认变化（背景色、格式广告、错误码、缓存键版本、配置发布收紧）单独列出，不混入“等价”结论。
- R6：文档：
  - 更新 `docs/V2升级与运维指南.md`：旧字段弃用清单、`styleGroups` 映射、`sourceTable/sourceSRID` 处理、无法等价转换的拒绝项、回滚步骤、API/Silo 同版本要求；
  - 更新 `V2/模型设计.md`/`V2/样式模型详细设计.md` 中与实现不一致的字段或标注首版边界；
  - 更新 `AGENTS.md` 的代码地图与命令，移除已删除类型。
- R7：验证：
  - Debug/Release 全量构建与测试；
  - `rg` 确认旧类型零引用（迁移文档与归档任务除外）；
  - 环境限制（真实 PostGIS、arm64 GDAL、跨进程锁、外部服务）如实列出，不声称通过；
  - 敏感工作区文件此后不得读取、修改或提交；历史会话曾读取并打印部分敏感差异，不得声称从未读取。

## Acceptance Criteria

- [ ] WMS/WMTS/XYZ 全部通过 `RuntimeSnapshot` + `RenderService` 提供服务。
- [ ] 旧 JSON 等价配置可发布；不等价项报字段路径并拒绝。
- [ ] 新旧像素对照通过，容差与已确认变化写入 `research/pixel-baseline.md`。
- [ ] 旧类型删除后仓库可构建、可测试，`rg` 检查为零引用。
- [ ] 配置刷新失败保留旧版本；缓存授权/取消/失败不缓存语义不变。
- [ ] Debug/Release 全量测试通过；跳过项与环境限制列明。
- [ ] 运维文档、模型文档、项目知识库同步更新。
- [ ] 敏感工作区文件未进入任何提交。

## Out of Scope

- MVT、第二个图片后端、递归图层组、多 Source 图层、跨瓦片标注。
- 连接池自动调优、指标看板、分布式配置中心。
- 旧 JSON 字段的物理移除（保留弃用适配，后续版本再删）。
- push/合并/发布。

## 追加需求（2026-12-28，已确认）

基线：当前工作区 `feat/v2-first-version`（含未提交改动）对比 `main`。追加需求已在对话中确认：

1. **数据库 `overlapOperator`**：新增 `sources.<id>.overlapOperator`，仅允许 `&&`（默认）或 `ST_Intersects`，并传递到 PostGIS 查询。旧图层字段 `sourceOverlapOperator` 在候选阶段拒绝，错误信息必须指出迁移目标字段与可选值；后台刷新日志要打印该可定位消息。
2. **WMTS/XYZ API 本地缓存**：API 入口在调用 Orleans Grain 前检查当前快照的版本化本地缓存；命中前必须执行与 Grain 相同的格式、矩阵、目标选择和授权检查。命中直接返回文件，未命中或错误回退 Grain；成功 Grain 响应可回填 API 本地缓存。
3. **本地文件数据源不复制**：ShapeFile、COG、GDAL 直接读取原路径文件，删除快照私有文件复制机制；保留路径安全校验、文件指纹刷新、读取取消和资源释放。ShapeFile `.sidx`、COG 瓦片缓存可基于原路径复用，文件变化后不得命中旧缓存。
4. **PostGIS 发现跨快照缓存**：仅查询配置中声明并被图层引用的数据源，不扫描数据库全表；发现元数据在进程内跨候选/快照缓存（键含连接摘要、表/视图、几何列，30 分钟过期），只有新增或定义变更的数据源才重新连库；缓存命中仍需完成字段/固定过滤校验。
5. **恢复 BaseSqlCache**：PostgreSQL 基础 SQL 与固定过滤参数模板按结构键缓存，避免每次请求重新拼接 SQL；缓存键包含表、几何列、ID/属性列、固定过滤和 overlapOperator。
6. **资源图片全局缓存**：Marker/Pattern 图片解码缓存改为进程级有界缓存（128 项、30 分钟空闲过期），访问前仍执行当前快照路径策略校验，不随请求目标释放。

### 追加验收标准

- [x] AC-07：配置 `sources.<id>.overlapOperator` 支持 `&&` 与 `ST_Intersects`，非法值按字段路径拒绝；旧 `layers.<id>.sourceOverlapOperator` 被拒绝且错误消息/日志包含迁移说明。
- [x] AC-08：WMTS/XYZ API 入口先完成本地快照、格式、矩阵、图层选择与授权检查，再查版本化缓存；缓存命中不调用 Grain，未命中回退 Grain，成功响应回填本地缓存；权限撤销后不返回缓存。
- [x] AC-09：ShapeFile/COG/GDAL 不再创建临时私有文件；直接读取原路径并保留路径策略、指纹刷新、释放与取消语义；COG 缓存身份随文件元数据变化，旧缓存不串用。
- [x] AC-10：已声明的 PostGIS 数据源元数据可跨 Provider/快照复用且命中时不连接数据库；新增/变更数据源才发现；固定过滤和字段权限校验仍按缓存元数据执行。
- [x] AC-11：Postgres 基础 SQL 在相同结构配置下复用缓存，固定过滤参数与请求过滤/SQL 参数组合正确隔离。
- [x] AC-12：Marker/Pattern 解码缓存跨渲染器/请求共享且有界；资源越界仍被路径策略拒绝。
