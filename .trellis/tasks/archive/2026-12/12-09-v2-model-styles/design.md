# V2 model styles 技术设计

## 1. 类型映射

| 旧 | 新 | 说明 |
|---|---|---|
| `StyleGroup` | `StyleRule` | 规则；`Styles` → `Symbolizers`，`IsElseRule` → `ElseRule`，`RuleScope` → `Scope` |
| `Style` | `Symbolizer` | 抽象符号 |
| `VectorStyle` | `VectorSymbolizer` | 矢量符号基类 |
| `FillStyle` | `FillSymbolizer` | 面填充 |
| `LineStyle` | `LineSymbolizer` | 线 |
| `TextStyle` | `TextSymbolizer` | 文字 |
| `SymbolStyle` | `MarkerSymbolizer` | 点图标 |
| `RasterStyle` | `RasterSymbolizer` | 栅格 |
| `ResourceFillStyle` | `ResourceFillSymbolizer` | 资源图片填充 |
| `SpriteFillStyle` | `SpriteFillSymbolizer` | Sprite 填充 |
| `SpriteLineStyle` | `SpriteLineSymbolizer` | Sprite 线 |

`IStyleGroupStore`/`StyleGroupStore` 重命名为 `IStyleRuleStore`/`StyleRuleStore`；JSON 段名 `styleGroups` 保持不变并标记弃用。`Layer` 发布列表仍使用 `StyleSheet`。

## 2. 模型

```csharp
public sealed class StyleSheet
{
    public string Id { get; init; }
    public string Name { get; init; }
    public string Description { get; init; }
    public ImmutableArray<StyleRule> Rules { get; init; }
    public ImmutableArray<StyleRule> MatchRules(ExpressionContext context, Zoom zoom);
}

public sealed class StyleRule : IVisibleLimit
{
    public string Id { get; init; }
    public string Name { get; init; }
    public string Description { get; init; }
    public StyleValue<bool?> Filter { get; init; }
    public double MinZoom { get; init; }
    public double MaxZoom { get; init; }
    public ZoomUnits ZoomUnit { get; init; }
    public string GeometryKind { get; init; }
    public bool ElseRule { get; init; }
    public string Scope { get; init; }
    public ImmutableArray<Symbolizer> Symbolizers { get; init; }
    public bool Matches(ExpressionContext context);
}

public abstract class Symbolizer : IVisibleLimit
{
    public StyleValue<bool?> Filter { get; init; }
    public double MinZoom { get; init; }
    public double MaxZoom { get; init; }
    public ZoomUnits ZoomUnit { get; init; }
    public bool Matches(ExpressionContext context);
}
```

- 为兼容现有 JSON/SLD 解析，`MinZoom/MaxZoom/ZoomUnit` 暂时保留在 Rule/Symbolizer 上，`IVisibleLimit` 继续使用；`VisibleLimit` 值对象由 layers/render 阶段使用，styles 任务不强行替换，避免一次改动过大。设计要求的“可选边界/半开区间”在 layers 任务通过 `VisibleLimit` 适配层实现，旧 `0` 哨兵继续兼容。
- `Scope` 用 `string` 代替 `object`；`SldStyleVisitor` 为每个 `FeatureTypeStyle` 生成稳定作用域 ID（如 `sld-{counter}`），JSON 规则默认 `null`。
- `GeometryKind` 首版只保存/校验，不改变现有几何绘制行为；后续 render 任务按能力消费。
- 集合使用 `ImmutableArray`；Symbolizer 属性 `init`；不再提供 `Clone()`。共享不可变对象，请求只读。

## 3. 规则匹配

`StyleSheet.MatchRules` 保持并明确以下算法：

1. 第一遍按顺序遍历普通 Rule：`!ElseRule && IsVisible(zoom) && Matches(context)` 加入结果，并记录 `Scope` 命中；空 `Symbolizers` 也算命中。
2. 第二遍按顺序输出：第一遍命中的 Rule；以及 `ElseRule && IsVisible(zoom) && !matchedScopes.Contains(Scope)` 的 Rule。
3. ElseRule 同时有 `Filter` → 配置期/匹配期抛 `ArgumentException`（发布期优先）。
4. `Scope` 为空视为同一默认作用域；不同 Scope 的普通规则不互相抑制 ElseRule，保持 SLD FeatureTypeStyle 语义。
5. 返回顺序保持原列表顺序，不排序。

Symbolizer 级过滤由渲染循环执行：`rule.Matches(context)` 通过后，逐个判断 `symbolizer.IsVisible(zoom) && symbolizer.Matches(context)`；局部不匹配只跳过该 Symbolizer。

## 4. 解析与迁移

### 4.1 JSON

`StyleRuleStore` 保持 `styleGroups.<name>` 输入：

- `<name>` → `StyleRule.Name`；`description` → `Description`；
- `filter`/`minZoom`/`maxZoom`/`zoomUnit` → Rule 条件；
- `styles[]` → 有序 `Symbolizers`；每个 style 的 `type` 决定具体类型；
- 单个 style 的 `filter`/`minZoom`/`maxZoom`/`zoomUnit` 留在 Symbolizer，不提升到 Rule；
- `styleSheets.<id>.rules` 仍是规则 ID 列表；`StyleRuleStore` 解析后由 `LayerStore` 组装 `StyleSheet`。
- 兼容别名：`Raster` 大小写、`spriteLine`/`spriteFill` 保持现有接受范围。

`StyleRuleStore` 只做配置解析/静态校验，返回不可变 Rule；渲染循环不重新解析 JSON。

### 4.2 SLD

`SldStyleVisitor`：

- 每个 SLD `Rule` → `StyleRule`；`Name`/`Description` 留在 Rule；
- `ElseFilter` → `ElseRule`；同时有 `Filter` 拒绝；
- `MinScaleDenominator`/`MaxScaleDenominator` → `MinZoom`/`MaxZoom` + `ZoomUnit=Scale`；
- 每个 `FeatureTypeStyle` 分配 `Scope`，保留 Else 作用域；
- 每个 SLD Symbolizer → 对应 V2 Symbolizer；不支持的属性继续拒绝，不静默忽略；
- 构建完成后一次性构造不可变数组。

## 5. 渲染改造

- `IGraphicsService.Render(..., VectorStyle, ...)` → `VectorSymbolizer`；实现按 `FillSymbolizer`/`LineSymbolizer`/`TextSymbolizer`/`MarkerSymbolizer` 分派。
- `VectorLayer` 遍历 `StyleSheet.MatchRules`，再遍历 `rule.Symbolizers`；不调用 `Clone()`/`Clean()`。
- `TiledLayer`/`RasterLayer` 使用 `RasterSymbolizer`；无 Feature 的原始栅格不套用 Feature Filter。
- 表达式求值继续使用 `StyleValue<T>.Evaluate(feature, zoom, scale)`；表达式对象不写回。
- 渲染器内部不新增静态可变 `SKPaint`；按请求创建。

## 6. 发布期校验

- 将 `StyleGroupStore.ValidateStyleProperties`/`ValidateConstantProperties` 改为对 `StyleRule`/`Symbolizer` 执行，保持现有允许属性集与 Skia 常量限制。
- 错误消息格式：`styleGroups.<name>.styles[<index>].<property>` 或 `styleSheets.<id>.rules[<index>]...`，供候选快照报告。
- 动态值不在发布期求值；非法常量（负宽度、无效颜色、奇数/非正虚线、非法资源 URI scheme）继续拒绝。
- 后端能力（格式/透明度/符号类型）由 render 子任务接入；本任务不新增死数据字段。

## 7. 测试

- `StyleSheetTests`：普通多命中、ElseRule、Scope、空 Symbolizers、Rule 与 Symbolizer 两级可见性/过滤、Else+Filter 拒绝。
- `StyleRuleStoreTests`：旧 JSON 顺序、局部条件不提升、样式表组装、非法常量字段路径。
- `SldStyleVisitorTests`/`SldStore`：Rule 名称/说明、ElseFilter、尺度、Symbolizer 映射、不支持属性拒绝。
- `RenderRequestTests`/像素测试：Fill/Line/Text/Marker/Raster 绘制、alpha、叠放、并发请求不同样式不串色。
- `RasterStyleRuleTests`：栅格 opacity/hue 等动态非法值走既有专用异常。
- 全量测试确认仅既有环境失败/跳过。

## 8. 兼容与风险

- 属性名/JSON 字段保持不变；类型名变化只影响源码，旧 JSON 无需修改。
- `Clone()` 删除后，任何调用方必须改为共享不可变对象；`Layer.Clone()` 在本任务改为共享样式，不再复制规则。
- `Scope` 从 `object` 改为 `string` 会影响 SLD visitor 内部实现和测试；不允许丢失作用域语义。
- `GeometryKind` 首版保存但不消费；文档标注为元数据，避免误称已实现几何过滤。
- 渲染器改造面较大，按类型逐个替换并保持现有像素测试；不在本任务引入新的绘制能力。
