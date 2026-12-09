# V2 模型重构技术设计

## 1. 目标形态

```text
配置 JSON
  ↓  Store（只做解析、引用解析、校验，不创建请求状态）
模型定义（不可变）
  ├── ResourceGroupDefinition
  ├── ConnectionProfileDefinition / RemoteEndpointProfileDefinition
  ├── SourceDefinition（Database / File / Remote）
  ├── LayerDataBinding
  ├── LayerDefinition / LayerGroupDefinition
  └── StyleSheetDefinition / StyleRule / Symbolizer
  ↓  候选快照构建（Provider/Reader、样式、后端能力校验）
RuntimeSnapshot（不可变对象图 + 版本）
  ├── ConnectionProfile 运行时（凭据、池）
  ├── SourceProvider → SourceReader（Vector/Raster/Tile）
  ├── Layer（DataBinding + 已发布 StyleSheet + 元数据）
  └── LayerGroup（有序 Layer + 元数据）
  ↓  请求
RenderRequest → 选择/鉴权 → RenderContext → RenderService → ImageRenderBackend/RenderTarget
```

领域模型不引用 `IServiceProvider`、`HttpContext`、`IHttpClientFactory`、SkiaSharp。宿主负责注册 Provider、后端、Secret 解析器与 `IHttpClientFactory`；快照构建通过显式工厂参数使用这些服务。

## 2. 命名空间与类型归属

| 类型 | 建议位置 | 归属子任务 |
|---|---|---|
| `VisibleLimit`、`ResourceGroupDefinition` | `ZMap.Model` | core |
| `ConnectionProfileDefinition`、`PoolingOptions`、`RemoteEndpointProfileDefinition` | `ZMap.Model` | core |
| `SourceDefinition`、`DatabaseSourceDefinition`、`FileSourceDefinition`、`RemoteSourceDefinition`、`SourceInfo` | `ZMap.Model` | core |
| `LayerDataBinding`、`BufferRule`、`QueryOptions`、`LayerDefinition`、`LayerGroupDefinition` | `ZMap.Model` | core |
| `ISourceProvider`、`IVectorReader`、`IRasterReader`、`ITileReader`、`SourceOpenContext` | `ZMap.Source` | sources |
| `StyleSheet`、`StyleRule`、`Symbolizer` 及五种 Symbolizer | `ZMap.Style` | styles |
| 运行时 `Layer`、`LayerGroup` | `ZMap` | layers |
| `RuntimeSnapshot`、图构建与租约 | `ZServer` | layers |
| `RenderRequest`、`RenderContext`、`RenderService`、`IImageRenderBackend`、`IRenderTarget` | `ZMap.Rendering` | render |
| Skia 后端适配 | `ZMap.Renderer.SkiaSharp` | render |

`core` 只新增类型与校验，不修改现有生产路径。`sources`、`styles` 各自替换自己的旧类型，并保留临时适配器供旧 `Layer` 路径使用。`layers` 建立新运行时图并迁移选择。`render` 建立新编排并让 `Map` 退化为快照定义/兼容入口。`integration` 切换协议入口并删除旧类型。

## 3. 兼容与迁移策略

### 3.1 旧 JSON 适配

- `styleGroups` → 单个默认 `StyleSheet`，每个旧 `StyleGroup` 转成一条 `StyleRule`；`Style` 转成对应 `Symbolizer`；`Style.Group` 的 Filter/可见范围留在 Rule，`Style` 自身的 Filter/可见范围留在 Symbolizer。
- `styleSheets` / `availableStyles` / `defaultStyle` 直接映射为 `StyleSheetDefinition` 与 Layer 发布列表。
- `connectionProfiles` 已经是新模型输入；旧 `connectionString` 在 Store 中合成一个匿名 Profile（不持久化密码）。
- 旧 `sourceTable/sourceSRID` 图层覆盖在 Store 中生成独立 `DatabaseSourceDefinition`，与原 Source 共享 Profile，不复制连接池。
- `services: []` 继续保持“不限制”，显式非空才是白名单。
- 无法等价转换（如跨组重名、未知样式引用、非法缓冲规则、Profile 字段冲突）在候选快照阶段拒绝，错误包含资源配置路径。

### 3.2 运行时替换顺序

1. core：新增模型，旧路径不动。
2. sources：新增 `SourceCatalogStore`（配置 → `SourceDefinition` + Profile + Provider/Reader）作为新路径；旧 `SourceStore`/`LayerStore` 暂不动，避免旧图层覆盖逻辑中断。新路径由 layers 消费。
3. styles：新样式模型直接替换 `StyleGroup`/`Style` 的运行时角色，`StyleGroupStore`/`SldStore` 产出新 Rule/Symbolizer，渲染器同步改造；旧 JSON 字段名保持不变。
4. layers：新增 `ConfigurationModelStore` 与 `RuntimeSnapshotBuilder`，用新 Source/Profile/Style 模型构建运行时图；`LayerQueryService` 改用新模型；旧 `LayerStore`/`Layer` 仅服务尚未切换的协议路径。
5. render：新增 `RenderService`、后端/目标契约与 Skia 适配，替换 layers 的过渡渲染入口；用新图 + 新渲染完成像素基线。协议入口仍走旧路径。
6. integration：控制器/Orleans 全量切换到 `RuntimeSnapshot` + `RenderService`，删除旧 Store/类型/适配器，完成新旧像素对照和文档。

每个阶段结束时旧路径仍可运行，避免中间状态不可发布。

### 3.3 像素基线

在 render 任务建立 `PixelRegressionHarness`：

- 固定合成数据源（纯色面、线、半透明叠加、文字/图标）与固定视口，不依赖网络/数据库。
- 对同一请求分别走旧路径（`Map.GetImageAsync`）和新路径（`RenderService`），逐像素比较 RGB/Alpha。
- 容差：纯色/线/alpha 允许 0；抗锯齿边缘允许每通道 ≤ 2；文字区域按包围盒与非空像素比例比较，不做逐像素相等。
- 集成任务在删除旧类型前运行完整对照，并将基线 PNG/哈希写入 `research/pixel-baseline.md` 或测试夹具。

## 4. 快照与生命周期

- `RuntimeSnapshot` 持有版本号、Layer/Group 图、Reader 工厂、样式表与后端能力声明。
- 候选快照构建失败保留上一版；首启失败不就绪；请求在入口获取租约并固定版本。
- 连接池、文件句柄、HttpClient、字体/纹理缓存的共享边界由 Provider/后端声明；请求独占游标、事务、画布、编码流。
- 旧快照在最后一个租约释放后清理；缓存键包含快照版本、目标、格式、样式、过滤与影响像素的环境参数。
- 授权在读取缓存和渲染之前完成；未授权与不存在返回一致错误。

## 5. 错误模型

- 配置/发布错误：`ConfigurationValidationException`（或等价类型）带 `path`、`code`、`message`；日志脱敏。
- 请求错误：协议层映射为稳定错误码（`LayerNotDefined`、`InvalidFormat`、`InvalidParameterValue`、`OperationNotSupported`、`InternalError`）。
- 取消：`OperationCanceledException` 原样传播；不写缓存、不返回成功空图。
- 后端不支持的效果使用专用异常，不用宽泛 `NotSupportedException` 分类。
- 内部异常不返回客户端，只记录脱敏摘要与关联 ID。

## 6. 安全边界

- `ConnectionProfile` 只保存 `PasswordSecretRef`；解析后的密码只存在于驱动连接配置/池生命周期内。
- `RemoteEndpointProfile` 限制协议、主机、重定向、代理、请求头与响应大小；凭据不进入 URL、缓存键或异常。
- 文件 Source 只能访问允许根目录；远程 Source 只能访问允许端点。
- 配置中的表名/列名/字段名作为受控标识符处理，不拼接请求输入。
- Orleans `RequestContext` 与 `GatewayBearer` 的信任边界保持既有部署约束，文档继续要求网关隔离与头部重写。

## 7. 评审门禁

| 阶段 | 必须通过 |
|---|---|
| core | 新类型单元测试；无生产路径改动；`dotnet build` |
| sources | 定向 Provider/Reader/Store 测试；旧适配器回归；`dotnet build` |
| styles | 规则/表达式/像素测试；SLD/旧样式迁移；`dotnet build` |
| layers | 快照图、选择、鉴权、过滤、Fields/Buffers 测试；旧协议路径回归 |
| render | 新旧像素对照、取消/所有权、能力校验、并发测试 |
| integration | 全量 Debug/Release 构建与测试；旧类型零引用；文档更新；敏感文件未提交 |

## 8. 回滚形状

- 每个子任务独立提交，可单独 revert。
- 旧类型删除只发生在最后一个子任务，之前始终保留可回退路径。
- 不引入运行时 V1/V2 开关；回滚依赖旧二进制与匹配配置备份。
- 子任务提交不得包含 `src/ZServer.API/conf/appsettings.json`、`src/ZServer.API/conf/zserver.json`、`src/ZServer.Tests/PostgreSourceTests.cs` 等既有敏感/无关改动。
