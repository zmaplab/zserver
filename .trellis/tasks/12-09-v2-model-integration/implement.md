# V2 model integration 实施计划

## 前置

- 依赖 `core`、`sources`、`styles`、`layers`、`render` 全部提交并归档。
- 本任务先切换入口，再分步删除旧类型；每一步必须可构建、可测试、可 revert。
- 不得读取/打印/修改/提交敏感工作区文件。

## Steps

1. [x] 注册新运行时：`RuntimeSnapshots`、`RenderService`、`IImageRenderBackend`、Runtime WMS 过渡服务；`RefreshConfigService` 优先尝试新发布并在旧配置不等价时回退。
2. [x] 建立 WMS 显式切换：`UseRuntimeWms=false` 默认关闭；API 本地路径和 WMS Grain 的 GetMap/GetCapabilities/GetFeatureInfo 仅在开关开启且快照就绪时使用 RuntimeSnapshot/RenderService/VectorReader，未就绪时回退旧路径。
3. [x] 接入 WMTS/XYZ 瓦片过渡路径：XYZ 复用 WMTS Grain，因此 `UseRuntimeWmts` 同时控制两种瓦片协议；Runtime Tile 已接入矩阵/行列和快照版本缓存的授权后读取、成功原子写入和快照释放回收，Runtime WMTS 能力文档支持对应开关，旧路径仍为默认。
4. [ ] 更新 Grain/控制器与 DI；新服务已注册，旧 Grain 默认仍走旧路径以保持旧配置回退。
5. [ ] 删除旧渲染入口：`Map`、`Map.GetImageAsync`、旧 `Layer.RenderAsync` 调用与相关测试辅助。
6. [ ] 删除旧 Store 与旧快照装配：`LayerStore`、`SourceStore`、`StyleGroupStore`、`IStyleGroupStore`、`ConfigurationSnapshots` 旧图；保留刷新服务。
7. [ ] 引擎类改为 Provider 内部实现；删除 `ISource` 家族、`SpatialDatabaseSource`；更新所有调用方。
8. [ ] 删除 `StyleGroup`/`Style` 家族、临时 `Legacy*Adapter` 与 `RuntimeLayerRenderer`。
9. [ ] `IGraphicsService` 公共契约降为 Skia 内部；本阶段已建立后端适配，旧契约仍保留。
10. [ ] 运行像素对照，记录基线、容差与已确认变化到 `research/pixel-baseline.md`。
11. [ ] 更新 `docs/V2升级与运维指南.md`、`V2/*.md`、`AGENTS.md`、示例/Benchmark/测试。
12. [ ] `rg` 零引用检查；Debug/Release 构建与全量测试；本阶段完成构建和全量测试，旧引用清零留待删除步骤。
13. [ ] 交独立复核；修复阻塞后按删除步骤分别提交并归档父任务。

## Validation Commands

```bash
dotnet build ZServer.sln -c Debug
dotnet build ZServer.sln -c Release
dotnet test src/ZServer.Tests/ZServer.Tests.csproj
rg "StyleGroup|ISource|IGraphicsService|class Map" src --glob '*.cs'
git status --short
```

## Review Gates

- 三协议真实走 `RuntimeSnapshot` + `RenderService`，无旧路径旁路。
- 像素对照通过；已确认变化单列，不冒充等价。
- 旧类型零引用；删除按步骤可 revert。
- 缓存授权/取消/失败不缓存语义不变。
- 文档与代码一致；敏感文件未进入提交。
- 全量测试无新增失败；跳过项如实列明。

## Rollback

- 每个删除步骤单独提交；按逆序 revert 可恢复到旧路径并存状态。
- 配置回滚需同时恢复旧二进制与匹配配置备份；缓存键版本变化需清理或等待过期。
- 不 push、不合并。

## Progress Evidence

- Debug/Release solution build：成功。
- 全量测试：462 passed，4 skipped，0 failed。
- 已验证旧 API/Silo 测试仍通过；RuntimeSnapshot 失败时回退旧 ConfigurationSnapshots。
- 尚未切换 WMTS/XYZ，未删除旧类型；旧 `sourceTable/sourceSRID` 已转换为图层独立 SourceDefinition 并有测试。
- 敏感工作区文件未读取、未修改、未提交。
- Runtime WMS opt-in focused test：1 passed，0 failed。
- WMS opt-in 只切换 GetMap；GetCapabilities/GetFeatureInfo、WMTS、XYZ 仍走旧入口。
- WMTS/XYZ 暂缓原因：当前 `RenderRequest` 尚未携带 tile matrix set、matrix、row、col，
  直接切换会使 TileReader 无法按请求读取正确瓦片；需要下一步先扩展请求模型并保持缓存/授权/取消语义。
- `TileRenderAddress` 已加入 RenderRequest；Runtime WMTS 入口现可按正确矩阵/行列读取并写入快照版本缓存。
- RuntimeSnapshot 已关联 `SnapshotTileCache` 版本身份；Runtime WMTS 缓存键包含该版本，失败/取消不发布最终文件。
