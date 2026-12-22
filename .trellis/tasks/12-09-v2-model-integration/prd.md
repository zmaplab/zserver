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
