# V2 model styles 实施计划

## 前置

- 依赖 `12-09-v2-model-core` 已提交。
- 本任务直接替换旧样式类型；必须保持旧 JSON/SLD 行为与像素结果。
- 不得读取/打印/修改/提交敏感工作区文件。

## Steps

1. [ ] 建立新类型：`Symbolizer`/`VectorSymbolizer`/`FillSymbolizer`/`LineSymbolizer`/`TextSymbolizer`/`MarkerSymbolizer`/`RasterSymbolizer` 及资源/Sprite 特化；属性改 `init`，集合改 `ImmutableArray`。
2. [ ] 建立 `StyleRule`（替代 `StyleGroup`）与新版 `StyleSheet`；实现 `MatchRules` 语义与 `Scope`。
3. [ ] 删除 `Clone()`/`Clean()` 及请求状态字段；`Layer.Clone()` 改为共享不可变样式。
4. [ ] 更新 `StyleRuleStore`（原 `StyleGroupStore`）/`IStyleRuleStore`/DI：JSON 解析、静态校验、错误路径。
5. [ ] 更新 `SldStyleVisitor`/`SldStore`：Rule/Symbolizer 映射、ElseFilter、Scope、名称/说明。
6. [ ] 更新渲染器与 `IGraphicsService`/`VectorLayer`/`TiledLayer`/`RasterLayer`：类型替换、两级条件、逐 Symbolizer 绘制。
7. [ ] 更新测试与构造：`StyleSheetTests`、`StyleGroupStoreTests`（改名）、`RasterStyleRuleTests`、像素/并发测试。
8. [ ] 用 `rg` 确认旧类型名（`StyleGroup`、`FillStyle`、`LineStyle`、`TextStyle`、`SymbolStyle`、`RasterStyle`、`VectorStyle`）不再被生产代码引用。
9. [ ] 运行定向测试、Debug/Release 构建、全量测试；记录证据与残留风险。
10. [ ] 交独立复核；修复阻塞后提交并归档。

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
