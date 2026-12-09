# V2 模型重构（父任务）

## Goal

把当前以行为修复和配置适配为主的 V2 实现，升级为 `V2/模型设计.md` 与 `V2/样式模型详细设计.md` 定义的真实领域模型：连接配置、Source/Reader、SourceInfo、LayerDataBinding、Layer/LayerGroup、StyleSheet/StyleRule/Symbolizer、RenderRequest/RenderContext/RenderService/ImageRenderBackend/RenderTarget，并让生产请求链实际使用这些模型。最终删除被替代的旧类型，而不是让两套模型长期并存。

## Background

上一轮 `12-08-v2-first-version` 已交付原子快照、请求级选择、鉴权、取消、格式与背景语义等可观察行为，测试全绿。但代码核对确认：

- `ConnectionProfile`、`RemoteEndpointProfile`、`SourceInfo`、`LayerDataBinding`、`StyleRule`、`RenderRequest`、`RenderService`、`ImageRenderBackend`、`RenderTarget` 等类型不存在；
- `SourceStore` 只把 `connectionProfiles` 解析成连接字符串，`SpatialDatabaseSource` 仍持有 `string ConnectionString`；
- `Layer` 仍直接持有 `ISource`、`StyleGroups`、`IHttpClientFactory`；
- `StyleSheet` 只是 `StyleGroup` 列表的包装，`StyleRule` 复用 `StyleGroup`；
- 渲染仍由 `Map.GetImageAsync` + `IGraphicsService` 混合承担。

因此上一轮只能算“行为兼容层”，不能算模型完成。用户已选择方案 A：现在进行真正的模型重构。

## Confirmed decisions

1. **渐进替换并删除旧类型**：新增不可变模型层，Store/选择/渲染逐步切换；旧类型仅作迁移期适配，最后一个子任务删除。每个子任务结束时必须可构建、可测试。
2. **旧 JSON 适配层保留并标记弃用**：`styleGroups`、`sources` 旧字段、逐图层 `sourceTable/sourceSRID` 等继续可用；文档标注弃用；无法等价转换的配置在发布期拒绝并报告字段路径。
3. **像素等价基线**：等价旧配置在新模型下的输出与当前分支对照，容差仅限抗锯齿与字体栅格化；已确认的背景、格式、错误码变化单独列出。
4. **允许破坏公共 API**：`Layer`、`ISource`、`StyleGroup`、`Style`、`Map`、`IGraphicsService` 等可重命名/删除，API、Silo、测试、示例同步修改；旧 JSON 仍由适配层兼容。
5. **继续使用 `feat/v2-first-version` 分支**，按子任务独立提交与归档。

## Requirements

- R1：建立纯领域模型层（无 IO、无 DI、无 `HttpContext`、无 SkiaSharp 类型），覆盖设计中的配置模型与运行时定义，并对所有静态约束给出带字段路径的校验错误。
- R2：把数据库/文件/远程连接的运行时资源从 Source 配置对象中分离；引入 SourceProvider 与 Vector/Raster/Tile Reader；SourceInfo 由 Provider 发现并与显式配置核对。
- R3：把 `StyleGroup`/`Style` 替换为不可变 `StyleSheet`/`StyleRule`/`Symbolizer`；保留普通规则多命中、ElseRule、Rule 与 Symbolizer 两级条件、表达式无共享状态等语义；SLD 与旧 JSON 通过适配器迁移。
- R4：Layer 只保留定义、DataBinding、已发布样式和可见性/服务元数据；LayerGroup 保持有序两级模型；快照构建出完整运行时对象图；请求选择、鉴权、去重、过滤与查询能力迁移到新模型。
- R5：引入 `RenderRequest`、请求级 `RenderContext`、`RenderService`、`ImageRenderBackend`/`RenderTarget`；SkiaSharp 仅存在于后端实现；后端能力在发布期校验；取消、输出流所有权、失败不缓存等既有约束保持。
- R6：协议入口切换到新管线；完成旧 JSON 适配与弃用标记；删除被替代类型；用固定数据做旧/新像素对照；更新模型文档、运维指南、项目知识库。
- R7：每个子任务完成独立实现、针对性测试、独立复核、独立提交和归档；父任务最后做全量构建、测试、跨层安全与生命周期复核。

## Child deliverables

| 子任务 | 交付物 | 依赖 |
|---|---|---|
| `12-09-v2-model-core` | 不可变模型类型、校验、字段路径错误、单元测试；不接线 | 无 |
| `12-09-v2-model-sources` | ConnectionProfile/RemoteEndpointProfile 运行时、Provider/Reader、SourceInfo、SourceStore 映射、旧配置适配 | core |
| `12-09-v2-model-styles` | StyleSheet/StyleRule/Symbolizer 运行时、规则语义、渲染器改造、SLD/旧样式适配 | core |
| `12-09-v2-model-layers` | Layer/LayerGroup/DataBinding 运行时图、快照构建、Fields/Buffers/QueryOptions、选择与鉴权迁移 | core + sources + styles |
| `12-09-v2-model-render` | RenderRequest/Context/Service、后端与目标契约、Skia 适配、能力校验、取消与所有权 | layers |
| `12-09-v2-model-integration` | 协议切换、旧 JSON 适配完成、旧类型删除、像素回归、文档与全量验证 | render |

依赖只表示实施顺序，不改变父/子任务结构。每个子任务必须在前一个子任务提交后开始，避免多人同时修改同一文件。

## Acceptance Criteria

- [ ] 设计文档中的首版模型类型全部存在，且生产请求链真实使用；不是只加类型或只改配置字段。
- [ ] `ConnectionProfile`/`RemoteEndpointProfile` 以结构化字段建模，密码不进入持久化模型、日志、异常或 `ToString()`。
- [ ] Source 配置与 Reader 分离；同一 Profile 的物理连接池按稳定身份复用；游标、事务、请求过滤不共享。
- [ ] Layer 不再持有 `ISource`、`StyleGroups`、`IHttpClientFactory` 或请求状态；LayerGroup 使用有序 Layer 列表。
- [ ] StyleRule 是独立模型；Rule 与 Symbolizer 的两级 Filter/VisibleLimit、ElseRule、空符号规则语义有测试。
- [ ] `RenderService` 编排读取、规则匹配、求值与绘制；SkiaSharp 类型不出现在领域模型、选择或协议服务中。
- [ ] 旧 JSON 等价配置仍可发布和请求；无法等价转换时在候选快照阶段拒绝并报告字段路径。
- [ ] 旧/新管线对固定数据的像素对照通过（明确容差）；已确认行为变化单独记录。
- [ ] 旧类型在集成任务后删除，仓库内无残留引用；API/Silo/测试/示例同步。
- [ ] Debug/Release 构建与全量测试通过；环境依赖项如实记录为未验证。
- [ ] 文档更新：模型实现状态、迁移/弃用说明、部署与回滚注意事项。

## Out of Scope

- MVT 输出与矢量瓦片编码。
- 第二个图片后端（只建立可扩展契约，Skia 仍是唯一实现）。
- 递归 Layer 树、一个 Layer 多 Source、多输入 DataBinding。
- 跨瓦片连续的纹理/虚线/标注、延迟标注与碰撞、多阶段道路描边。
- 远端 WMS/XYZ/WFS 协议的完整子类型、远端矢量分页下推。
- 权限模型重构；沿用现有 PermissionApi 与 Orleans 身份传递边界。

## Risks and mitigations

- **改动面大**：按子任务顺序推进，每个任务结束必须构建/测试通过并独立提交；不做一次性大爆炸提交。
- **像素回归**：在渲染任务建立固定基线与对照工具，集成任务在删除旧类型前完成对照。
- **旧配置兼容**：适配器只做等价转换；不等价项拒绝并写入运维文档，不静默回退。
- **敏感工作区文件**：`src/ZServer.API/conf/appsettings.json`、`conf/zserver.json`、`PostgreSourceTests.cs` 含既有未提交凭据，任何子任务不得读取、打印、修改或提交。
