# V2 model integration 实施计划

## 前置

- 依赖 `core`、`sources`、`styles`、`layers`、`render` 全部提交并归档。
- 本任务先切换入口，再分步删除旧类型；每一步必须可构建、可测试、可 revert。
- 不得读取/打印/修改/提交敏感工作区文件。

## Steps

1. [ ] 注册新运行时：`RuntimeSnapshots`、`RenderService`、`IImageRenderBackend`、`RuntimeLayerQueryService`；`RefreshConfigService` 改为新发布路径。
2. [ ] 切换 WMS：`WmsService` 构造 `RenderRequest` 并调用 `RenderService`；能力文档/GetMap/GetFeatureInfo 使用新选择。
3. [ ] 切换 WMTS/XYZ：`WmtsService` 与 tile 缓存使用快照版本；授权先于缓存；失败不缓存；取消释放。
4. [ ] 更新 `WMSGrain`/`WMTSGrain`/控制器与 DI；删除旧 `WmsService` 的 `IGraphicsServiceProvider`/旧 query 注入。
5. [ ] 删除旧渲染入口：`Map`、`Map.GetImageAsync`、旧 `Layer.RenderAsync` 调用与相关测试辅助。
6. [ ] 删除旧 Store 与旧快照装配：`LayerStore`、`SourceStore`、`StyleGroupStore`、`IStyleGroupStore`、`ConfigurationSnapshots` 旧图；保留刷新服务。
7. [ ] 引擎类改为 Provider 内部实现；删除 `ISource` 家族、`SpatialDatabaseSource`；更新所有调用方。
8. [ ] 删除 `StyleGroup`/`Style` 家族、临时 `Legacy*Adapter` 与 `RuntimeLayerRenderer`。
9. [ ] `IGraphicsService` 公共契约降为 Skia 内部；`IGraphicsServiceProvider` 由后端取代。
10. [ ] 运行像素对照，记录基线、容差与已确认变化到 `research/pixel-baseline.md`。
11. [ ] 更新 `docs/V2升级与运维指南.md`、`V2/*.md`、`AGENTS.md`、示例/Benchmark/测试。
12. [ ] `rg` 零引用检查；Debug/Release 构建与全量测试；记录环境限制。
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
