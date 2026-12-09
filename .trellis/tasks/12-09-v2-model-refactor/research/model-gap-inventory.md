# 当前模型与 V2 目标的差距清单

本文件为 `12-09-v2-model-refactor` 的共享研究材料，供各子任务实施前核对。证据来自当前 HEAD `c455756`（`feat/v2-first-version`）。

## 1. 现状证据

| 目标模型 | 当前现实 | 证据 |
|---|---|---|
| `ConnectionProfile` | 不存在类型；Store 将 JSON 解析为连接字符串，`SpatialDatabaseSource` 持有 `string ConnectionString` | `src/ZServer/Store/SourceStore.cs:252-325`；`src/ZMap/Source/SpatialDatabaseSource.cs:11-14`（保留 TODO） |
| `RemoteEndpointProfile` | 不存在；远端 Source 直接持有 URL，仅受全局 `allowedRemoteEndpoints` 限制 | `src/ZMap/Source/RemoteWmtsSource.cs`；`SourceStore.cs:64-66` |
| `SourceInfo` | 不存在；`ISource` 直接暴露 `Srid`/`CoordinateSystem`/`Envelope` | `src/ZMap/Source/ISource.cs` |
| `SourceDefinition` / `SourceProvider` / `SourceReader` | 不存在；`SourceStore` 反射创建 `ISource`，Source 同时承担配置、连接、读取与状态 | `SourceStore.cs:280-330`；`ISource.cs` 顶部 `TODO: 做成无状态类` |
| `LayerDataBinding` | 不存在；`Layer` 直接持有 `ISource`、`Filter`、`Buffers`、`IHttpClientFactory` | `src/ZMap/Layer.cs:104-144` |
| `Layer` 不可变定义 | 可变类，含 `Clone()`、`SetStyle()`、请求样式字段 `_requestStyleSheet` | `Layer.cs:12-15,167-190,330-364` |
| `LayerGroup` 元数据 | 只有 `Layers` 列表与 `ResourceGroup`，无 Services/Envelope/CoordinateSystems/Queryable/Opaque/VisibleLimit | `src/ZMap/LayerGroup.cs`（57 行） |
| `StyleSheet` | 只是 `IReadOnlyList<StyleGroup>` 的包装，规则仍为 `StyleGroup` | `src/ZMap/Style/StyleSheet.cs:8,34` |
| `StyleRule` | 不存在；`StyleGroup` 兼任规则，含 `IsElseRule`、`RuleScope`、Filter、可见范围、`Styles` | `src/ZMap/Style/StyleGroup.cs` |
| `Symbolizer` | 不存在；`Style` 基类 + `FillStyle`/`LineStyle`/`TextStyle`/`SymbolStyle`/`RasterStyle`/`ResourceFillStyle`/`SpriteFillStyle`/`SpriteLineStyle` | `src/ZMap/Style/` |
| `VisibleLimit` | 不存在；`IVisibleLimit` 使用 `MinZoom/MaxZoom/ZoomUnit`，以 `0` 表示无界 | `src/ZMap/IVisibleLimit.cs`；`src/ZMap/Extensions/VisibleLimitExtensions.cs` |
| `RenderRequest` / `RenderContext` | `RenderContext` 只是图形目标 + 视口 + SRID + Zoom + 取消令牌的薄包装；没有请求、选择、读取会话模型 | `src/ZMap/RenderContext.cs` |
| `RenderService` | 不存在；由 `Map.GetImageAsync` 遍历 `Layer.RenderAsync` | `src/ZMap/Map.cs:64-150` |
| `ImageRenderBackend` / `RenderTarget` | 不存在；`IGraphicsService` 同时承担画布、绘制与编码 | `src/ZMap/IGraphicsService.cs`；`src/ZMap.Renderer.SkiaSharp/SkiaGraphicsService.cs` |
| 后端能力校验 | `ImageBackendCapabilities` 存在，但发布期校验仍硬编码 Skia 规则，未消费后端声明 | `src/ZServer/Store/StyleGroupStore.cs:152-291`；`src/ZMap/ImageBackendCapabilities.cs` |
| 快照对象图 | `ConfigurationSnapshots` 已有原子发布/租约，但图中仍是旧 `Layer`/`ISource`/`StyleGroup` | `src/ZServer/ConfigurationSnapshots.cs` |
| 请求选择 | `LayerQueryService` 已在行为层实现展开、去重、鉴权、能力文档，但基于旧类型 | `src/ZServer/Store/LayerQueryService.cs` |

## 2. 目标边界（首版）

- 一个 Layer 绑定一个 Source；LayerGroup 只做有序两层组合，不递归。
- Source 配置只描述定位；连接池、文件句柄、HTTP 客户端、远程能力文档属于 Provider/Reader。
- StyleSheet = 可复用样式；StyleRule = 何时画；Symbolizer = 怎么画。
- 普通 Rule 可多条同时命中；ElseRule 仅在同一规则集合中无普通 Rule 命中时生效；Rule 与 Symbolizer 两级 Filter/VisibleLimit。
- Layer 的固定 `DefinitionFilter` 与请求过滤按 AND 合并；`Fields` 是白名单但不丢几何/ID/规则/GetFeatureInfo 必需字段；`Buffers` 只扩大读取范围。
- 请求级选择不修改共享 Layer；去重按全局唯一 Layer `Name` 保留首次出现。
- 发布期按选定后端能力校验静态样式与格式；请求期校验动态值与请求格式。
- 旧 JSON 等价转换；不等价拒绝并报告字段路径。

## 3. 实施注意

1. `SourceStore` 当前通过反射构造 `ISource`，必须改为显式 Provider 注册/工厂；不能保留任意类型反射作为默认扩展口。
2. `LayerStore` 当前把 `styleGroups` 直接填入 `Layer`，并处理逐图层 `sourceTable/sourceSRID`；适配器必须生成独立 SourceDefinition 并共享 Profile。
3. `StyleGroup.RuleScope` 是 SLD 多 FeatureTypeStyle 的 Else 作用域；新 `StyleRule` 必须保留等价语义，不能简单删除。
4. `StyleValue<T>`/`ExpressionContext` 已经是无状态求值，不要回退到 `Value` 属性。
5. `ImageBackendCapabilities` 的 `Formats`/`TransparentFormats` 已有真实使用；`StyleTypes`/`UnsupportedEffects` 已删除，不要重新引入死数据。
6. `ConfigurationSnapshots` 的租约/版本/缓存回收行为是上一轮已验证资产，重构时保留其语义，只替换图内容。
7. 现有测试 `LayerSelectionTests`、`CapabilityDocumentTests`、`RenderRequestTests`、`RenderOutputCompatibilityTests` 是行为基线，重构后应继续通过；必要时按新类型调整构造，但不能降低断言强度。
8. 敏感文件：`src/ZServer.API/conf/appsettings.json`、`conf/zserver.json`、`PostgreSourceTests.cs` 不得读取/打印/修改/提交。
