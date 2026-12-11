# V2 model styles 实施计划

## 前置

- 依赖 `12-09-v2-model-core` 已提交。
- 本任务直接替换旧样式类型；必须保持旧 JSON/SLD 行为与像素结果。
- 不得读取/打印/修改/提交敏感工作区文件。

## Steps

1. [x] 建立 V2 `Symbolizer` 与具体符号器类型；旧样式基类暂作迁移适配。
2. [x] 建立 `StyleRule` 与新版 `StyleSheet`，实现 Scope/Else 匹配语义。
3. [x] 建立旧规则到 V2 规则的兼容转换；旧 Clone 延后到 integration 删除。
4. [x] 新增 `StyleRuleStore`/`IStyleRuleStore`/DI，返回 V2 Rule/Symbolizer。
5. [x] 更新 SLD 产物与 `SldStore` 的类型边界，保留协议模型命名空间。
6. [x] 接入 StyleSheet 新规则匹配和 Layer/TiledLayer 兼容入口；完整 Renderer 替换延后到 render。
7. [x] 增加 V2 规则、Symbolizer 和 StyleRuleStore 测试。
8. [ ] 旧类型清零，延后到 render/integration。
9. [x] Debug/Release 构建和全量测试。
10. [ ] 独立复核、提交和归档。

## Validation Commands

```bash
dotnet build ZServer.sln -c Debug
dotnet build ZServer.sln -c Release
dotnet test src/ZServer.Tests/ZServer.Tests.csproj --filter "FullyQualifiedName~StyleSheetTests|FullyQualifiedName~StyleRule|FullyQualifiedName~Sld|FullyQualifiedName~RasterStyle"
dotnet test src/ZServer.Tests/ZServer.Tests.csproj
rg "StyleGroup|FillStyle|LineStyle|TextStyle|SymbolStyle|RasterStyle|VectorStyle" src --glob "*.cs"
```

## Review Gates

- Rule/Symbolizer 两级条件与 Else 语义有测试，不是只改类型名。
- 旧 JSON/SLD 迁移等价；不支持的属性仍拒绝。
- 无共享可变样式/画笔；并发请求不串色。
- 像素/alpha/叠放回归通过。
- 旧类型名零残留（迁移说明除外）。

## Rollback

本任务改动样式核心与渲染器，回滚需整体 revert 本任务提交；因此必须在提交前完成像素与全量测试。

## Verification Evidence

- Debug/Release solution build：成功。
- 样式定向测试：21 passed，0 failed。
- 全量测试：453 passed，4 skipped，0 failed。

## Design Deviations and Risks

- 当前采用兼容式迁移：旧 `Style`/`StyleGroup`、Renderer 参数和 Layer 入口仍保留；完整删除留给 render/integration。
- `StyleRule.Symbolizers` 使用 `ImmutableArray`，同时保留标记弃用的 `Styles` 视图。
- `IVisibleLimit` 保持旧可写接口，以兼容 Layer/GridBuffer；V2 Rule 属性使用 init-only。
- `StyleRuleStore` 当前包装旧 Store 并在边界转换；后续可将 JSON 解析直接下沉。
- 独立复核子代理因模型额度限制未运行。
