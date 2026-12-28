# V2 model integration 技术设计

## 1. 切换后的调用链

```text
Controller / Grain
  ↓ 获取 RuntimeSnapshots 租约（版本固定）
RuntimeLayerQueryService.SelectAsync / GetPublishedTargetsAsync
  ↓
RenderService.RenderAsync(RenderRequest)
  ↓
IImageRenderBackend（Skia） → IRenderTarget → Stream
```

- 协议层只负责参数校验、`LayerQuery` 组装、结果映射与缓存；不再创建 `Map`、不再遍历 `Layer.RenderAsync`。
- Grain 通过 `ActivatorUtilities` 注入 `RuntimeSnapshots`/`WmsService`；`WmsService` 构造函数改为接收快照查询服务与 `RenderService`，不再接收 `IGraphicsServiceProvider`/`IHttpClientFactory`。
- `MapResult`/`ZServerResponse` 保持不变，控制器与 grain 契约的最小改动。

## 2. WMS

- `GetCapabilitiesAsync`：`GetPublishedTargetsAsync` + 授权过滤 + `ImageBackendCapabilities.AdvertisedFormats`；`RequestName` 来自新 `Layer`/`LayerGroup`。
- `GetMapAsync`：
  1. `ParameterValidator` 保持现状；
  2. 选择结果 `LayerSelectionResult` 转换为 `ImmutableArray<LayerSelection>`（已按绘制顺序）；
  3. 构造 `RenderRequest`：Viewport、SRS、Format、Transparent、BgColor、PixelRatio=1、Environment（time、formatOptions、bordered）；
  4. `RenderService.RenderAsync`；
  5. 错误映射保持：`InvalidFormat`、`LayerNotDefined`、`StyleNotDefined`、`OperationNotSupported`、`InternalError`；取消原样抛出。
- `GetFeatureInfoAsync`：使用同一选择；读取走 `IVectorReader` + `Fields` 输出裁剪；不重新解析配置，不修改共享模型。

## 3. WMTS / XYZ

- `GetCapabilitiesAsync`：矩阵集、格式、样式、目标均来自快照；只广告后端可编码格式与已授权目标。
- `GetTileAsync`：
  - 缓存键加入 `SnapshotVersion`；
  - 先授权后读缓存（保持上一轮顺序）；
  - 命中缓存返回文件流；未命中走 `RenderService`，成功写入缓存，失败/取消不写；
  - `SnapshotTileCache` 的版本化与清理语义保持，不新增旁路缓存。
- XYZ：复用 WMTS 的 tile 路径与缓存；格式/背景映射集中在入口，不进入 `RenderService`。
- `TileMatrixSetNotDefined`/`TileMatrixNotDefined`/`LayerFormatIncorrect` 等既有错误码不变。

## 4. Orleans 与 DI

- `ServiceCollectionExtensions`：
  - 注册 `RuntimeSnapshots`（替代 `ConfigurationSnapshots`）、`RenderService`、`IImageRenderBackend`、`RuntimeLayerQueryService`；
  - `RefreshConfigService` 调用 `RuntimeSnapshots.PublishAsync`；
  - 删除旧 Store 注册与旧 `Map` 工厂。
- `WMSGrain`/`WMTSGrain`：
  - 获取租约 → 构造服务 → 执行 → 释放；
  - 不把 `Layer`/`Stream`/`CancellationToken` 放进 grain 状态；
  - 取消令牌来自 grain 方法参数，非 HTTP 入口显式传递。
- `CallerContext`/`RequestContext` 语义不变；安全部署约束继续写入文档。

## 5. 删除顺序（每步零引用后执行）

1. 切换控制器/grain/服务到新入口，旧 `Map` 不再被调用。
2. 删除 `Map`、`Map.GetImageAsync`、旧渲染调用。
3. 删除 `LayerStore`/`SourceStore`/`StyleGroupStore`/`IStyleGroupStore` 与 `ConfigurationSnapshots` 旧快照装配；保留 `RefreshConfigService` 的新实现。
4. 把旧引擎（`PostgreSource`、`ShapeFileSource`、`COGGeoTiffSource`、`GDALSource`、`RemoteWmtsSource`）改为 Provider 内部实现，不再实现 `ISource`；删除 `ISource`/`IVectorSource`/`IRasterSource`/`ITiledSource`/`SpatialDatabaseSource`。
5. 删除 `StyleGroup`/`Style` 家族与临时 `LegacyStyleAdapter`。
6. 公共 `IGraphicsService` 改名为 Skia 内部契约并标 `internal`；`IGraphicsServiceProvider` 由 `IImageRenderBackend` 取代。
7. 删除 `RuntimeLayerRenderer` 过渡入口。
8. 清理 `AGENTS.md`、`docs/`、`src/Web` 示例、Benchmark、测试中的旧引用。

每一步单独提交，保证可 revert；不允许一次性删除后再修编译。

## 6. 像素对照与已确认变化

- 复用 `PixelRegressionTests` 夹具；切换前后各跑一次，结果写入 `.trellis/tasks/12-09-v2-model-refactor/research/pixel-baseline.md`。
- 等价项：图层顺序、alpha、背景、格式字节、文字/图标、栅格叠加。
- 已确认变化单独列出：
  - 直接图层未发布样式 → `StyleNotDefined`（上一轮已确认）；
  - 旧 `styleGroups` 合并为默认单一 StyleSheet；
  - `services` 空值语义保持，但能力文档只广告可请求目标；
  - 缓存键包含快照版本，升级后旧缓存不命中（需运维清理或等待过期）；
  - 无法等价转换的配置在发布期拒绝。
- 不把上述变化写成“像素等价”。

## 7. 文档

- `docs/V2升级与运维指南.md`：
  - 旧字段弃用表：`styleGroups`、`connectionString`、`sourceTable`、`sourceSRID`；
  - 新字段示例：`connectionProfiles`、`styleSheets`、`buffers`、`queryOptions`；
  - 拒绝项与字段路径示例；
  - 回滚：旧二进制 + 匹配配置备份；缓存清理；
  - API/Silo 同版本、网关隔离、`X-Userinfo` 重写要求。
- `V2/模型设计.md`/`V2/样式模型详细设计.md`：把实现中收敛的字段/边界回写，标注首版未实现项。
- `AGENTS.md`：更新代码地图、命令与目录说明。

## 8. 验证矩阵

| 项 | 命令/方法 | 通过标准 |
|---|---|---|
| 构建 | `dotnet build ZServer.sln -c Debug/Release` | 0 error |
| 全量测试 | `dotnet test src/ZServer.Tests/ZServer.Tests.csproj` | 无新增失败；跳过项列明 |
| 旧类型 | `rg "StyleGroup\|ISource\|IGraphicsService\|class Map" src --glob '*.cs'` | 零引用 |
| 像素 | `PixelRegressionTests` + 手工对照 | 容差内一致 |
| 配置 | 新旧混合 JSON fixture | 等价发布；非法项报路径 |
| 缓存 | `SnapshotTileCacheTests`/`WmtsCacheAuthorizationTests` | 授权先于缓存、失败不缓存、版本化 |
| 安全 | 敏感文件 `git status` | 未进入提交 |

## 9. 风险

- 删除面大：按第 5 节分步提交，任一提交必须可构建。
- 引擎类改造可能影响 GDAL/PostGIS 行为：以现有测试 + 跳过策略为准，不伪造验证。
- WMTS/XYZ 缓存键变化会影响升级后首请求性能：文档提示预热或接受冷启动。
- Orleans 与 API 必须同版本：文档与部署清单明确，避免滚动升级混跑。


## 10. 2026-12-28 追加修复设计决定

- `DatabaseSourceDefinition.OverlapOperator` 默认 `&&`，`SourceCatalogStore` 仅接受 `&&`/`ST_Intersects` 并规范化；`PostgreSourceProvider.CreateSource` 传给数据源。`LegacyLayerSourceNormalizer` 对旧 `layers.<id>.sourceOverlapOperator` 抛 `ModelValidationException`（code=`migration`），消息包含目标字段与示例值；`RefreshConfigService` 失败日志输出 `Path (Code): Message`。
- `RuntimeWmtsRenderService` 拆分统一准备流程 `PrepareTileAsync`；新增 `TryGetCachedTileAsync` 仅返回授权且命中的成功流，非命中/错误/未就绪返回 null。`TileDispatcher` 在 API 入口调用该快捷路径，命中直接流式返回；未命中走 Grain，Grain 成功且 API 快照版本未变化时回填 API 本地版本化缓存。
- 本地文件数据源不再复制：删除 `SnapshotFileSet`；ShapeFile/COG/GDAL 直接使用原路径。ShapeFile `.sidx` 按源文件时间戳复用/重建，写失败时回退内存索引；COG 缓存身份为原路径 + 文件大小/修改时间；GDAL 池仅持有数据集句柄。
- `PostgreDiscoveryCache` 为进程级静态缓存（连接串 SHA-256、`Table`、`MetadataGeometryColumn` 为键，1024 项，30 分钟绝对过期，不存明文连接串）；`PostgreSourceProvider.ResolveMetadataAsync` 先读取缓存，仅对缺失键按原连接批量发现，并用缓存字段重新执行定义/权限/固定过滤校验与原始批次索引映射。
- `PostgreSource.GetBaseSqlEntry` 使用 `MemoryCache`（1024 项，1 分钟绝对过期），缓存 SQL 和固定过滤参数模板；键包含表、几何列、ID、排序后的属性列、固定过滤和 overlapOperator。
- `SkiaResourceLoader` 默认使用静态共享 `ResourceCache`（填充图/SKImage、图标/SKBitmap 各 128 项、30 分钟空闲）；路径策略仍先校验，请求级 Dispose 不再释放共享缓存。
