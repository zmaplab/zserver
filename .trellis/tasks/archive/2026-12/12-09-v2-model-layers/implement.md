# V2 model layers 实施计划

## 前置

- 依赖 `12-09-v2-model-core`、`12-09-v2-model-sources`、`12-09-v2-model-styles` 已提交。
- 新图与旧 Store 并存；生产协议入口在 render/integration 切换。
- 不得读取/打印/修改/提交敏感工作区文件。

## Steps

1. [x] 新增 `ConfigurationModelStore`：解析资源组、Profile、Source 定义、样式表、Layer、LayerGroup；旧 `styleGroups` 合成默认 StyleSheet；全局重名/引用/services 校验。
2. [x] 新增并行不可变 `RuntimeLayer`/`RuntimeLayerGroup`，提供 `IsPublishedFor`、`RequestName`、`Queryable`；旧 Layer 保留给旧协议。
3. [x] 新增 `RuntimeSnapshot`/`RuntimeSnapshots`：构建、原子发布、租约、版本、失败保留、旧资源释放。
4. [ ] DataBinding 完整执行：固定+请求过滤、Fields、Buffers、QueryOptions、CRS/缓冲范围，留待过渡渲染阶段。
5. [x] 实现 `RuntimeLayerQueryService`：目标解析、组展开、样式选择/回退、服务白名单、鉴权回调、去重、展开/绘制统计。
6. [ ] 实现过渡 `RuntimeLayerRenderer`：新 Provider/Reader + 新 StyleSheet + 现有 `IGraphicsService`，留待下一阶段。
7. [x] 测试：`ConfigurationModelTests`、`RuntimeSnapshotTests`、`RuntimeSelectionTests`。
8. [ ] 对上一轮 LayerSelection/Capability 断言做等价迁移，留待过渡渲染和协议切换。
9. [x] 运行定向测试、Debug/Release 构建、全量测试。
10. [ ] 独立复核；修复阻塞后提交并归档。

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

## Verification Evidence

- Debug/Release solution build：成功。
- layers 定向测试：5 passed，0 failed。
- 全量测试：458 passed，4 skipped，0 failed。
- 敏感工作区文件未读取、未修改、未提交。

## Design Deviations and Risks

- 为避免破坏旧协议，运行时新类型使用 `ZMap.Runtime.RuntimeLayer`/`RuntimeLayerGroup`，旧 `ZMap.Layer`/`LayerGroup` 暂不重写；integration 阶段再完成类型切换。
- `ConfigurationModelStore` 已支持旧 `styleGroups` 合成按图层默认样式表；旧 `sourceTable/sourceSRID` 的独立数据源覆盖和完整 DataBinding 执行尚未接入，需在后续过渡渲染阶段完成。
- `RuntimeLayerQueryService` 使用授权回调而不直接依赖具体授权服务，便于 HTTP、Orleans 和后台入口分别传入授权上下文。
- 独立复核子代理未运行，原因是模型额度限制。
