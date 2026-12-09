# V2 model layers 实施计划

## 前置

- 依赖 `12-09-v2-model-core`、`12-09-v2-model-sources`、`12-09-v2-model-styles` 已提交。
- 新图与旧 Store 并存；生产协议入口在 render/integration 切换。
- 不得读取/打印/修改/提交敏感工作区文件。

## Steps

1. [ ] 新增 `ConfigurationModelStore`：解析资源组、Profile、Source 定义、样式表、Layer、LayerGroup；旧 `styleGroups`/`sourceTable`/`sourceSRID` 适配；全局重名/引用/services 校验。
2. [ ] 重写运行时 `Layer`/`LayerGroup` 为不可变对象；删除 `ISource`/`StyleGroups`/`IHttpClientFactory`/请求样式字段；提供 `IsPublishedFor`/`RequestName`/`Queryable`。
3. [ ] 新增 `RuntimeSnapshot`/`RuntimeSnapshots`：构建、原子发布、租约、版本、失败保留、旧资源释放。
4. [ ] 实现 DataBinding：固定+请求过滤合并/参数化、Fields 输出裁剪边界、Buffers first-match、QueryOptions 校验、CRS/缓冲范围。
5. [ ] 实现 `RuntimeLayerQueryService`：目标解析、组展开、样式选择/回退、服务白名单、成员鉴权、去重、过滤对齐、能力文档 RequestName。
6. [ ] 实现过渡 `RuntimeLayerRenderer`：新 Provider/Reader + 新 StyleSheet + 现有 `IGraphicsService`，支持取消/释放/空图失败。
7. [ ] 测试：`ConfigurationModelTests`、`RuntimeSnapshotTests`、`RuntimeSelectionTests`、`DataBindingTests`、`RuntimeLayerRendererTests`。
8. [ ] 对上一轮 `LayerSelectionTests`/`CapabilityDocumentTests` 的断言做等价迁移，不降低强度。
9. [ ] 运行定向测试、Debug/Release 构建、全量测试；记录证据与环境限制。
10. [ ] 交独立复核；修复阻塞后提交并归档。

## Validation Commands

```bash
dotnet build ZServer.sln -c Debug
dotnet build ZServer.sln -c Release
dotnet test src/ZServer.Tests/ZServer.Tests.csproj --filter "FullyQualifiedName~ConfigurationModel|FullyQualifiedName~RuntimeSnapshot|FullyQualifiedName~RuntimeSelection|FullyQualifiedName~DataBinding|FullyQualifiedName~RuntimeLayerRenderer"
dotnet test src/ZServer.Tests/ZServer.Tests.csproj
```

## Review Gates

- 新模型不再持有旧 Source/StyleGroup/IHttpClientFactory。
- 选择/鉴权/去重/组回退/过滤行为与上一轮等价。
- 快照租约/失败保留/旧资源释放正确。
- Fields/Buffers/QueryOptions 边界有测试与文档。
- 真实渲染像素/取消/释放通过。
- 旧管线无回归。

## Rollback

新图为并行实现，旧管线不变；revert 本任务提交即可。render 任务开始消费新图后，回滚需同时回滚 render。
