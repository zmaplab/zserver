# V2 model core

## Goal

新增 V2 首版领域模型定义与静态校验，作为后续 Source、Style、Layer、Render 子任务的共同基础。本任务只建立类型与校验，不修改任何生产请求路径。

## Background

当前仓库没有 `ConnectionProfile`、`SourceInfo`、`LayerDataBinding`、`VisibleLimit` 等模型类型；配置解析与运行时对象混在一起。先建立纯模型层，可以固定字段语义、不可变性和错误路径，避免后续每个子任务各自发明字段。

## Requirements

- R1：新增 `ZMap.Model` 命名空间，包含：
  - `ResourceGroupDefinition`；
  - `ConnectionProfileDefinition`、`PoolingOptions`；
  - `RemoteEndpointProfileDefinition`、`RemoteAuthentication`、`RemoteRetryPolicy`、`RemoteCachePolicy`；
  - `SourceDefinition` 及 `DatabaseSourceDefinition`、`FileSourceDefinition`、`RemoteSourceDefinition`；
  - `SourceInfo`、`SourceField`、`SourceGeometryType`；
  - `LayerDataBinding`、`BufferRule`、`QueryOptions`；
  - `LayerDefinition`、`LayerGroupDefinition`；
  - `VisibleLimit`、`VisibleLimitUnits`；
  - `ModelExtent`（不可变范围值）。
- R2：模型不可变：集合使用 `ImmutableArray`/`ImmutableHashSet`/`ImmutableDictionary`，构造时复制；不暴露可写集合；不引用 `IServiceProvider`、`HttpContext`、`IHttpClientFactory`、SkiaSharp。
- R3：静态校验集中在 `ModelValidation`，错误类型 `ModelValidationException` 带 `Path` 与稳定 `Code`；所有错误路径使用配置路径（如 `layers.roads.availableStyles`）。
- R4：校验覆盖设计文档第 13 节的首版约束：非空 ID/名称、端口范围、池大小关系、正超时、有限非负 VisibleLimit 且 `MinValue < MaxValue`、Layer 样式列表非空/唯一/默认项在列表内、LayerGroup 成员非空、DataBinding 字段/缓冲/查询选项、Source 定位必需字段、SourceInfo 唯一字段/有效范围/正波段数、RemoteEndpoint 绝对 URI 与正超时/连接数。
- R5：提供纯图级校验 `ValidateUniqueLayerNames`（跨 ResourceGroup 全局唯一）与 `ValidateLayerGroupReferences`（组引用的 Layer 必须存在），供 layers 子任务使用。
- R6：单元测试覆盖每条校验的成功/失败分支、字段路径、不可变性和 VisibleLimit 半开区间。

## Acceptance Criteria

- [ ] 上述类型全部存在，XML 文档注释完整（类、泛型参数、参数、返回值、异常）。
- [ ] 不修改 `Layer`、`SourceStore`、`Map`、`StyleGroup` 或任何现有生产路径。
- [ ] `dotnet build ZServer.sln` 通过。
- [ ] 新增测试通过；全量测试无新增失败。
- [ ] 敏感工作区文件未被读取/修改/提交。

## Out of Scope

- Provider/Reader 运行时、连接池、凭据解析。
- StyleSheet/StyleRule/Symbolizer（由 styles 子任务负责）。
- RenderRequest/RenderService/后端契约（由 render 子任务负责）。
- JSON 反序列化与旧配置适配（由 sources/layers/integration 负责）。
