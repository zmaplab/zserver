# V2 model layers

## Goal

在 core/sources/styles 之上建立新的运行时对象图：`Layer` 只持有 DataBinding、已发布 StyleSheet、元数据与源能力；`LayerGroup` 只持有有序 Layer 与组元数据；由配置模型构建不可变 `RuntimeSnapshot`，并把请求展开、样式选择、服务白名单、鉴权、过滤、Fields/Buffers/QueryOptions 迁移到新模型。旧 `LayerStore`/`Layer` 管线暂保留，供尚未切换的协议入口使用。

## Background

当前 `Layer` 直接持有 `ISource`、`StyleGroups`、`IHttpClientFactory`、`Filter` 和请求样式字段；`LayerGroup` 只有 Layer 列表；`LayerQueryService` 已实现展开/去重/鉴权，但基于旧类型。快照图虽然原子发布，但图内是旧对象。需要把“行为正确”迁移到“模型正确”。

## Requirements

- R1：新增配置模型加载器 `ConfigurationModelStore`，把完整 JSON 解析为：
  - ResourceGroup、ConnectionProfile、SourceDefinition、StyleSheet、LayerDefinition、LayerGroupDefinition；
  - 旧 `styleGroups` → 默认 StyleSheet 的 Rule 列表；
  - 旧 `sourceTable/sourceSRID` → 独立 DatabaseSourceDefinition，共享 Profile；
  - `services` 空值语义、全局 Layer 名称唯一、组引用存在性。
- R2：新增 `RuntimeSnapshotBuilder`，用 SourceCatalog/Provider、StyleSheet/后端能力构建不可变运行时图：
  - `Layer`：Id、Name、ResourceGroup、DataBinding、AvailableStyles、DefaultStyle、Envelope、VisibleLimit、Services、Enabled、SourceInfo、Provider；
  - `LayerGroup`：有序 Layer、Services、Envelope、CoordinateSystems、Queryable、Opaque、VisibleLimit、Enabled；
  - 构建失败保留旧版本；请求租约固定版本；旧图在最后一个租约释放。
- R3：`Layer` 不持有 `ISource`、`StyleGroups`、`IHttpClientFactory`、`Filter` 或请求样式；不提供 `Clone()`；需要请求级状态时只存在于 Selection。
- R4：DataBinding 执行规则：
  - 固定 `DefinitionFilter` 与请求过滤按 AND 合并，参数化执行；
  - `Fields` 首版只用于 GetFeatureInfo 输出裁剪；渲染读取保持完整字段，避免动态规则缺字段；文档明确该边界；
  - `Buffers` 按可见范围选择第一条匹配规则，缺省 0；重叠规则按 first-match，发布时记录；
  - `QueryOptions.MaxFeatures` 正数、`OrderBy` 受控、`Timeout` 正数；不可下推时拒绝。
- R5：新 `RuntimeLayerQueryService` 保留上一轮已验收语义：
  - 原始目标顺序展开、组内顺序、全局 Name 首次出现去重；
  - 直接图层只允许已发布样式；组内同名 ID 匹配、未命中回退成员默认；
  - 服务白名单、成员独立鉴权、未授权与不存在一致错误；
  - WMS STYLES/Z_FILTER 与原始目标对齐；
  - 能力文档使用 `RequestName`，只广告可请求且已授权目标；
  - 去重后首次出现的样式/过滤不被后续覆盖；展开数与绘制数分别统计。
- R6：新 `Layer` 提供过渡渲染入口（使用新 SourceProvider/Reader + 新 StyleSheet + 旧 `IGraphicsService`），使新图可端到端绘制；render 子任务再替换为 `RenderService`。
- R7：测试覆盖快照构建/失败保留/租约、Fields/Buffers/QueryOptions、选择等价、鉴权、组样式回退、过滤合并、并发/旧图释放。

## Acceptance Criteria

- [ ] `ConfigurationModelStore` 能从新旧混合配置构建完整模型图；非法引用/重名/字段报路径。
- [ ] `RuntimeSnapshot` 原子发布、租约、旧资源释放有测试；失败候选不替换旧版本。
- [ ] 新 `Layer`/`LayerGroup` 不持有旧 Source/StyleGroup/IHttpClientFactory。
- [ ] 选择/鉴权/去重/组样式/过滤/能力文档行为与上一轮基线等价，并有测试。
- [ ] Fields/Buffers/QueryOptions 边界有测试和文档；不可下推时明确拒绝。
- [ ] 新图可完成一次真实渲染（过渡入口），像素/取消/资源释放正常。
- [ ] 旧管线与既有测试无回归；`dotnet build` 与全量测试通过。
- [ ] 敏感工作区文件未被读取/修改/提交。

## Out of Scope

- RenderService/ImageRenderBackend/RenderTarget（render）。
- 协议入口全量切换与旧类型删除（integration）。
- MVT、多 Source、递归组、跨瓦片标注。
