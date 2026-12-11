# V2 model styles

## Goal

把 `StyleGroup` + `Style` 的属性包模型替换为 `StyleSheet` + `StyleRule` + `Symbolizer` 的 V2 运行时模型，并让现有 JSON/SLD 解析、规则匹配和 Skia 渲染实际使用新类型。旧 JSON 字段名继续兼容，但旧类型名从代码中删除。

## Background

当前 `StyleSheet` 只是 `StyleGroup` 列表的包装；`StyleGroup` 同时承担样式表身份和规则职责；`Style`/`FillStyle` 等是可变属性包，`Clone()` 用于隔离请求状态。设计要求三者分离，且 Rule 与 Symbolizer 各自拥有 Filter/VisibleLimit。上一轮已实现 `StyleValue<T>` 无状态求值，在此基础上可以安全地改为不可变规则/符号。

## Requirements

- R1：引入 `StyleSheet`（Id/Name/Description/Rules）、`StyleRule`（Id/Name/Description/Filter/VisibleLimit/GeometryKind/ElseRule/Scope/Symbolizers）、`Symbolizer` 抽象及 `FillSymbolizer`、`LineSymbolizer`、`TextSymbolizer`、`MarkerSymbolizer`、`RasterSymbolizer`；保留 `ResourceFillSymbolizer`、`SpriteFillSymbolizer`、`SpriteLineSymbolizer` 作为资源/精灵特化。
- R2：`StyleSheet.Rules` 与 `StyleRule.Symbolizers` 使用 `ImmutableArray`；Symbolizer 属性使用 `init`；删除 `Style.Clone()`/`StyleGroup.Clone()` 和请求状态字段。`StyleValue<T>`/`ExpressionContext` 复用现状。
- R3：保留并测试规则语义：
  - 普通规则可多条同时匹配；
  - ElseRule 仅在同一 `Scope` 中没有普通规则命中时生效；ElseRule 携带普通 Filter 时拒绝；
  - Rule 条件不满足则整条不绘制；Rule 满足后，仅绘制自身条件满足的 Symbolizer；
  - Symbolizer 局部条件不影响其他 Symbolizer，也不影响 ElseRule 命中判断；
  - 空 Symbolizers 的普通规则算匹配，不触发 ElseRule。
- R4：更新 `StyleGroupStore`/`SldStyleVisitor`/`SldStore` 的解析产物为新模型；旧 JSON `styleGroups[].styles[]` 与 SLD Rule/Symbolizer 映射保持顺序、名称/描述、Filter/可见范围、ElseFilter 语义。
- R5：更新 `VectorLayer`、`TiledLayer`、`RasterLayer` 与 `IGraphicsService`/渲染器，使绘制只读取不可变 Symbolizer 并调用 `StyleValue.Evaluate`；不把 SK 类型写入样式模型。
- R6：发布期静态校验继续拒绝非法常量（颜色、线宽、虚线、字体、资源 URI 等），错误路径包含样式/Rule/属性；动态非法值由渲染层按既有专用异常处理。
- R7：删除 `StyleGroup`/`Style`/`FillStyle`/`LineStyle`/`TextStyle`/`SymbolStyle`/`RasterStyle`/`VectorStyle` 旧类型名，仓库内无残留（迁移文档除外）。
- R8：测试覆盖规则/Else/局部条件、表达式隔离、SLD 迁移、旧 JSON 样式顺序、像素/alpha、并发请求不串色。

## Acceptance Criteria

- [ ] 新类型全部存在，生产样式解析与渲染路径使用新类型；旧类型名零引用。
- [ ] Rule 与 Symbolizer 两级条件、ElseRule、空符号规则有针对性测试。
- [ ] 旧 JSON `styleGroups` 与 `styleSheets/availableStyles/defaultStyle` 仍能发布；SLD 导入等价。
- [ ] 现有像素/透明度/图层顺序测试继续通过；新增规则命中与并发测试。
- [ ] 静态非法值在发布期拒绝并报告字段路径。
- [ ] `dotnet build` 与全量测试无新增失败。
- [ ] 敏感工作区文件未被读取/修改/提交。

## Out of Scope

- RenderService/后端契约（render 子任务）。
- Layer/LayerGroup 发布列表与请求选择（layers 子任务）。
- PatternFill 纹理对齐、跨瓦片虚线/文字、延迟标注、真正文字旋转等设计中的后续能力。
- 新的表达式语言或 Mapbox 兼容。
