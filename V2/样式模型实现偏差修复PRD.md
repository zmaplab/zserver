# V2 样式模型实现偏差修复 PRD

> 状态：Draft  
> 基线：当前工作区 `feat/v2-first-version` 分支代码  
> 对照文档：[样式模型详细设计](./样式模型详细设计.md)、[模型设计](./模型设计.md)  
> 本文只描述样式模型与渲染契约的修复需求，不直接规定具体类名或重构步骤。

## 1. 结论

当前项目已经完成 V2 样式模型的主要骨架和基本渲染路径，但尚未完成《样式模型详细设计.md》。`StyleSheet → StyleRule → Symbolizer`、规则和符号器的有序执行、图层多样式选择、基本 Fill/Line/Text/Marker/Raster 渲染、无状态表达式求值和运行时快照已经存在；规则 Else 语义、可见范围、旧配置迁移身份、几何约束、资源安全、动态值校验和后端边界仍存在实现偏差。

本 PRD 的目标是把这些偏差收敛为可验证的 V2 契约，使配置发布阶段、请求选择阶段和实际绘制阶段对同一套样式语义给出一致结果。

## 2. 已符合设计的能力

以下能力已经在当前代码中具备基本实现，不作为本次偏差修复的主要目标：

| 能力 | 当前状态 | 依据 |
|---|---|---|
| 样式对象关系 | 已有 `StyleSheet`、`StyleRule` 和五类主要符号器 | `src/ZMap/Style/` |
| 列表顺序 | Rule 和 Symbolizer 按配置顺序遍历 | `StyleSheet.MatchRules`、`RenderService` |
| Rule 与 Symbolizer 条件分层 | Rule 条件控制规则，Symbolizer 条件控制自身绘制 | `RenderService` |
| 普通 Rule 多命中 | 普通 Rule 可以同时命中并全部绘制 | `StyleSheet.MatchRules` |
| 图层样式选择 | 直接请求严格校验；组请求按成员样式 ID 匹配并回退默认样式 | `RuntimeLayerQueryService` |
| 表达式无共享求值状态 | 表达式保存编译函数，不保存当前 Feature 或上次结果 | `StyleValue`、`CSharpExpressionCompiler` |
| 请求上下文 | 已区分 `ExpressionContext.Zoom` 和 `Scale` | `ExpressionContext`、`RenderService` |
| 基本符号绘制 | 实色填充、受控资源填充、线、文字、文件图标和栅格透明度有路径 | Skia renderer |
| 部分不支持能力拒绝 | Sprite、线偏移、线间隔、渐变、文字圆角和栅格非默认调色等已有拒绝路径 | Parser 与 Skia renderer |
| 快照原子发布 | `IRuntimeSnapshotManager` / `RuntimeSnapshots` 支持已构建候选的版本检查、租约和原子发布 | `src/ZMap.Engine/Runtime/` |
| 未开放能力 | MVT、碰撞布局、跨瓦片连续性、原始波段调色等没有被当作已支持能力 | V2 设计与当前 API |

## 3. 已确认的实现偏差

### 3.1 规则语义与可见范围

| 编号 | 优先级 | 偏差 | 证据与影响 |
|---|---|---|---|
| SM-01 | P1 | 核心 V2 StyleSheet 和 SLD 迁移规则共用按 `Scope` 触发的实现，未明确区分两种契约 | `StyleSheet.cs:47-70` 使用 `scopes`；普通 JSON 不会设置 Scope，因此通常没有影响。SLD 导入器为每个 `FeatureTypeStyle` 设置一个内部 Scope，用来保留 SLD 的 ElseFilter 分组语义；当多个 Scope 被合并到一个 V2 StyleSheet 时，它与详细设计要求的 StyleSheet 全局 Else 语义产生冲突。 |
| SM-02 | 已调整 | 几何适用性已从 `StyleRule.GeometryKind` 下沉到 Symbolizer 级 | 当前契约使用可空、可组合的 Symbolizer 几何适用性；未配置时不约束，Rule 不再承担几何类型限制。 |
| SM-03 | P0 | 样式 Rule 和 Symbolizer 仍使用旧的 `MinZoom/MaxZoom/ZoomUnit` 哨兵语义，没有使用 V2 的可选边界 | `StyleRule`、`Symbolizer` 实现 `IVisibleLimit`；`VisibleLimitExtensions` 把 `<=0` 当作无界。旧 JSON 的 StyleGroup 在缺少 `maxZoom` 时默认写入 `20`，导致默认规则在值大于等于 20 时不可见。 |
| SM-04 | P1 | ElseRule 携带 Filter 在请求匹配时才拒绝，未在候选快照发布阶段拒绝 | `StyleSheet.MatchRules` 在运行时抛出异常。错误配置可以进入已构建模型，直到请求绘制才失败。 |

### 3.2 StyleSheet 身份与旧配置迁移

| 编号 | 优先级 | 偏差 | 证据与影响 |
|---|---|---|---|
| SM-05 | P0 | 旧 `StyleGroup` 的身份和描述主要被降为 Rule，不能满足“命名 StyleGroup 迁移为 StyleSheet”契约 | `LegacyStyleJsonParser` 将 StyleGroup 创建为 `StyleRule`；`ConfigurationModelStore.BuildStyleSheets` 把多个组直接合并到 `${layer.Name}-default`，StyleSheet 的 Name 使用 Layer 名称，Description 设为 null。样式身份和说明可能丢失。 |
| SM-06 | P1 | 多个旧 StyleGroup 合并为一个默认 StyleSheet 时没有保留表级元数据和迁移诊断 | `BuildStyleSheets` 只保留有序 Rule，没有记录哪些旧组组成了该表，也没有要求或生成明确的表级 Name/Description。后续能力文档、图例和迁移检查无法追溯来源。 |
| SM-07 | P1 | SLD 的 UserStyle/FeatureTypeStyle 元数据没有完整进入 StyleSheet；部分 SLD 不支持语义也没有在统一发布诊断中体现 | `SldStyleVisitor` 只生成 Rule；`LegacySldParser` 主要按 SLD Name 建索引。UserStyle 名称、说明和 FeatureTypeStyle 元数据没有成为 StyleSheet 的完整身份。 |
| SM-08 | P1 | SLD TextSymbolizer 在没有转换配置时默认设置为 Lowercase，可能改变原始标签内容 | `src/ZMap/SLD/TextSymbolizer.cs:67` 把 `Transform` 默认设置为 `Lowercase`；详细设计要求默认 Transform 为 None。 |

### 3.3 不可变性与表达式值

| 编号 | 优先级 | 偏差 | 证据与影响 |
|---|---|---|---|
| SM-09 | P1 | StyleSheet、StyleRule、Symbolizer 被标记为不可变，但核心属性仍为 `set`，StyleSheet 构造还会修改传入 Rule 的 Symbolizers | `StyleRule` 和各 Symbolizer 属性可写；`StyleSheet.ConvertRules` 在 `rule.Symbolizers.IsDefault` 时直接修改外部对象。运行时快照无法仅靠类型约束保证样式定义不会被外部修改。 |
| SM-10 | P1 | 动态表达式返回的数组和 List 没有防御性复制 | `ConstantStyleValue` 对常量集合复制，但 `CompiledStyleValue<T>` 直接返回求值结果。动态 Font、DashArray、Offset 等引用集合可能被求值调用方或表达式共享修改。 |
| SM-11 | P1 | 表达式异常、字段不存在、类型错误、非法数值和资源错误没有统一分类、限量记录和样式定位信息 | `StyleValue.Evaluate` 直接返回或抛出；`RenderService` 没有附加 StyleSheet、Rule、属性和 Feature 标识后再记录。错误难以诊断，部分后端错误只在绘制时暴露。 |

### 3.4 符号器与渲染后端

| 编号 | 优先级 | 偏差 | 证据与影响 |
|---|---|---|---|
| SM-12 | P1 | Fill 的动态 Pattern 可以被解析，但 `FillRenderer` 不检查也不拒绝，会静默退化为纯色填充 | `LegacyStyleJsonParser` 对模板 Pattern 放行；`FillRenderer` 只读取 Color/Opacity，不处理 Pattern。详细设计要求未支持效果明确拒绝。 |
| SM-13 | P1 | 颜色透明度没有按“颜色 alpha × Opacity”相乘 | `ColorUtility.GetColor` 使用 `color.WithAlpha(opacity * 255)`，会覆盖颜色本身的 alpha。`#RRGGBBAA` 与 Opacity 叠加时输出错误。 |
| SM-14 | P1 | 动态值的运行时范围校验不完整 | Line 宽度、Text/Marker 尺寸、DashOffset、Blur 和部分枚举动态值没有统一有限性、范围和枚举定义校验；静态配置校验不能替代动态值校验。 |
| SM-15 | P1 | 资源加载不是受控资源加载器边界 | `ResourceFillRenderer` 和 `SymbolRenderer` 直接使用 `File.Exists`、`SKBitmap.Decode` 和文件路径，未统一执行允许根目录、资源身份、权限、缓存版本和快照生命周期约束。动态 URI 还可能在请求绘制时直接访问文件。 |
| SM-16 | P1 | 当前 `IRenderTarget.Draw` 接收原始 Symbolizer 和 ExpressionContext，后端仍负责表达式求值，尚未形成设计要求的后端无关已求值绘制参数边界 | `RenderService` 调用 `Target.Draw(geometry, symbolizer, expression, ...)`；Skia renderer 内部执行属性求值。增加第二个图片后端时会重复实现样式语义和错误校验。 |
| SM-17 | P1 | 样式发布阶段没有按选定图片后端统一核验已发布样式和资源 | `RuntimeStyleCompatibility` 只检查 Vector/Raster 数据形态；后端能力、资源格式和静态属性组合主要在请求绘制时检查。不可用样式可能进入能力文档或候选快照，直到请求才失败。 |
| SM-19 | P1 | PostgreSQL 请求过滤器在 Provider 内部重复实现了 DynamicFilter 的语法和 SQL 编译逻辑 | `PostgreSource.ValidateRequestFilter` 和实际查询都调用自有 `CompileRequestFilter`；FreeSql DynamicFilter 目前没有成为过滤转换和合法性判断的唯一实现，导致过滤 DSL 与 ORM 语义可能分叉。 |
| SM-18 | P0 | `RuntimeLayer.AuthorizationResourceId` 使用 ResourceGroup 身份代替 Layer 身份，且授权流程没有统一表达父级继承与资源独立授权 | 当前 Layer 授权调用以 `kind=layer` 检查 ResourceGroup 资源身份，同组 Layer 无法独立授权；直接 Layer、LayerGroup 和能力文档路径也没有统一执行 `ResourceGroup → 子资源` 的授权层级。 |

## 4. 产品目标

完成后应满足以下用户可观察行为：

1. 同一个 Feature 在一个 StyleSheet 中只要命中任意一条可见普通 Rule，就不会执行 ElseRule；普通 Rule 是否包含可绘制 Symbolizer 不改变命中结果。
2. Rule 和 Symbolizer 的可见范围使用统一的半开区间 `[MinValue, MaxValue)`；缺少边界表示无界，旧配置的 `0` 只在迁移适配层解释。
3. 旧 StyleGroup、显式 StyleSheet 和 SLD 导入后的 StyleSheet 都有稳定 ID、名称、说明和来源诊断，迁移不会静默丢失样式身份。
4. 已发布快照中的样式定义不能被请求、表达式结果或外部调用修改；并发请求选择不同样式时不互相污染。
5. 未开放属性在发布阶段或动态求值阶段明确拒绝，不能被后端静默忽略。
6. 颜色、图片和栅格透明度按照统一 alpha 规则合成，颜色自身 alpha 不会被覆盖。
7. 资源只能通过受控资源加载边界访问，资源错误包含可定位的样式上下文，但不向 HTTP 客户端泄露脚本、文件路径、数据或秘钥。
8. 图片后端只消费统一的绘制参数和后端能力声明，不重复解释样式表达式和迁移语义。
9. ResourceGroup、Layer、LayerGroup 使用独立授权身份；父级拒绝阻断子资源，子资源仍可单独拒绝。
10. 请求过滤使用 Provider 的统一过滤转换路径；PostgreSQL 由 FreeSql DynamicFilter 判断过滤语法和 SQL 转换合法性。

## 5. 功能需求

### FR-1 统一 Rule 命中与 ElseRule

- `StyleSheet` 先按顺序求值全部普通 Rule 的可见性、几何约束和 Filter。
- 任意普通 Rule 命中时，所有 ElseRule 均不命中。
- 没有普通 Rule 命中时，按 Rule 列表顺序执行满足可见性和几何约束的 ElseRule。
- 空 Symbolizer 列表的普通 Rule 仍然算命中。
- Symbolizer 自身 Filter 或 VisibleLimit 被跳过时，不改变 Rule 命中结果。
- ElseRule 不得配置普通 Filter；该错误必须在候选快照发布阶段报告。
- `Scope` 只能作为 SLD 迁移边界内的内部信息，不能成为普通 V2 配置的业务字段。核心 V2 StyleSheet 使用全局 Else 语义；若 SLD 的 FeatureTypeStyle 需要独立 Else 作用域，应在导入阶段拆成独立 StyleSheet，或明确记录并验证保留 Scope 的兼容映射。

### FR-2 Symbolizer 几何适用性

- 几何适用性属于 Symbolizer，不属于 `StyleRule`。
- Symbolizer 使用可空、可组合的 `GeometryApplicability`。
- `GeometryApplicability` 支持 Point、Line、Polygon、Collection；为空表示不约束。
- Rule 级匹配不因几何类型改变；Symbolizer 绘制前检查自身的几何适用性。
- 一个 Rule 内的不同 Symbolizer 可以声明不同几何适用性。
- Multi*、GeometryCollection、Polygon 洞和代表点处理必须有明确测试，不得依赖字符串名称猜测。
- 不支持的几何类型应在发布阶段拒绝，当前后端无法绘制的几何不得静默跳过。

### FR-3 VisibleLimit 迁移

- StyleRule 和 Symbolizer 使用与 Layer 相同的 V2 VisibleLimit 值域：单位、可选 MinValue、可选 MaxValue。
- 静态配置要求边界有限、非负且 `MinValue < MaxValue`。
- 缺失边界不得转换为 `20`、`0` 或其他有限默认上限。
- 旧 JSON 的 `MinZoom/MaxZoom/ZoomUnit` 通过单独适配器转换；旧 `0` 的无界含义只在适配器内处理。
- Matrix 与 Scale 不得混用。没有可验证转换时，发布或请求必须产生明确错误。
- 对恰好等于 MinValue、MaxValue 的输入增加边界测试，固定半开区间行为。

### FR-4 StyleSheet 身份和迁移

- 显式 `styleSheets` 的 ID、Name、Description 必须原样保留并参与能力文档。
- 旧配置只有一个 StyleGroup 时，迁移器应提供确定的 StyleSheet 身份映射，并保留 StyleGroup 的名称和说明。
- 旧配置有多个 StyleGroup 且合并为一个默认 StyleSheet 时，必须：
  - 使用稳定的合成 StyleSheet ID；
  - 为合成表生成明确的 Name/Description；
  - 为每个 Rule 保留来源 StyleGroup ID、名称和说明；
  - 在候选快照诊断中记录合并关系。
- 不允许把多个旧组的描述静默丢弃，也不允许把一个旧组误发布为可独立请求的 StyleSheet。
- SLD Rule 名称和说明进入 StyleRule；SLD UserStyle/FeatureTypeStyle 的样式身份进入 StyleSheet 或在导入诊断中明确说明无法保留。
- SLD 未支持的属性、LabelPlacement、Halo、Graphic 和外部资源必须统一报告。

### FR-5 不可变样式快照

- StyleSheet、StyleRule、Symbolizer 和其集合在构造完成后不可通过公共属性修改。
- 构造函数必须复制或冻结输入集合，不能通过规范化过程修改调用方传入对象。
- 动态表达式返回的数组、List 和其他可变引用值必须复制后交给调用方，或者改用不可变值类型。
- 请求级求值状态只能存在于 ExpressionContext 或请求级 EvaluationBuffer，不得写回样式定义。
- 保留配置快照复用，不要求每个 Feature 克隆整套样式。

### FR-6 属性校验和错误诊断

- 发布阶段完成静态值、属性组合、资源存在性、后端能力和数据形态校验。
- 动态值求值阶段完成范围、有限性、枚举、颜色和资源协议校验。
- 错误至少包含 SnapshotVersion、StyleSheet ID、Rule ID、Symbolizer 类型、属性名和错误类别。
- 日志必须限量；对外协议错误只返回稳定错误代码和安全说明，不返回原始脚本、完整文件路径、Feature 属性或秘钥。
- `null`、字段缺失、类型错误、非法值和表达式异常保持不同错误类别。
- 不支持的属性组合不得被静默忽略；如果能力只在某个后端支持，发布阶段应按后端选择明确处理。

### FR-7 透明度与资源

- 所有颜色绘制计算 `symbolizerOpacity × colorAlpha`。
- 图片和像元绘制计算 `symbolizerOpacity × sourceAlpha`，并统一预乘 alpha 约定。
- 引入或明确受控资源加载器边界，统一处理：
  - 资源 ID 或受控 URI；
  - 本地允许根目录；
  - 远程协议/主机、大小、超时和 MIME；
  - 权限范围与缓存键；
  - 快照/请求生命周期和原生句柄释放。
- Marker 缺少 URI 的白色占位行为继续保留，但资源非法、缺失或解码失败必须按契约区分。

### FR-8 后端边界

- 样式表达式和公共属性的求值应在渲染编排层或统一评估层完成。
- `IRenderTarget` 接收后端无关的、已求值的 Fill/Line/Text/Marker/Raster 参数；不得要求每个后端解释 `StyleValue`。
- 后端声明格式、透明背景、符号效果和资源格式能力。
- 候选快照发布时按已选后端核验样式；请求阶段只核验请求相关的动态能力。
- 后端不读取配置 Store、不访问 Source、不改变 StyleSheet，也不持有跨请求的可变求值状态。

### FR-9 分层授权与独立资源身份

- ResourceGroup、Layer、LayerGroup 必须拥有相互独立的稳定授权资源身份；协议 `RequestName` 只用于请求解析和发布，不替代授权身份。
- ResourceGroup 权限是父级读取权限。没有父级权限时，其下 Layer 和 LayerGroup 均不可访问。
- ResourceGroup 权限不能替代 Layer 或 LayerGroup 自身权限；Layer 和 LayerGroup 可以单独拒绝。
- 直接请求 Layer 时，按 `ResourceGroup → Layer` 顺序授权。
- 请求 LayerGroup 时，按 `ResourceGroup → LayerGroup → 每个成员的 ResourceGroup → 每个成员 Layer` 顺序授权。
- 组成员授权必须使用成员 Layer 的身份，不能使用所属 ResourceGroup 身份代替。
- 授权必须早于样式解析、Source 打开、能力文档发布和共享缓存访问；任一必需成员被拒绝时，整个 LayerGroup 请求失败且不泄露成员身份。
- 旧配置的授权标识通过兼容适配层转换，不能改变 V2 中三类资源身份相互独立的契约。

### FR-10 Provider 请求过滤转换

- 请求过滤的外部 JSON 结构转换为 Provider 使用的受控过滤模型，不能由查询执行路径和验证路径分别维护两套语法。
- PostgreSQL Provider 使用 FreeSql DynamicFilter 作为请求过滤的语法解析和 SQL 转换实现；验证与执行必须复用同一转换路径。
- Provider 仍负责字段白名单、字段读取权限、请求体大小、嵌套深度、条件数量、超时和最大要素数等资源与安全策略。
- 固定 `FixedFilter`（旧配置字段 `sourceWhere`）与请求过滤 `Z_FILTER` 按结构化 AND 合并，最终使用参数化查询；禁止拼接用户提供的字段、操作符或值。`definitionFilter` 不属于当前配置契约。
- FreeSql 无法解析或转换的过滤、字段不允许访问或超过 Provider 资源限制时，统一返回受控的过滤错误。

## 6. 非功能需求

- 同一 SnapshotVersion 内的并发请求不能共享可变样式或请求资源。
- 配置刷新失败继续保留上一版快照。
- 请求取消、渲染异常和编码异常必须释放 Reader、RenderTarget、图片、字体和输出流。
- 样式错误日志不得泄露租户脚本、数据字段内容、秘钥或未授权资源身份。
- 现有未开放能力继续明确失败，不因为修复模型而默认实现 Pattern、Halo、Collision、MVT 或原始栅格 ColorMap。
- 兼容旧配置时应保留可解释的像素行为；无法保持等价时必须输出迁移诊断并阻止无提示发布。

## 7. 验收标准

### 7.1 规则与范围

- 两条普通 Rule 同时命中时两条都绘制，任何 ElseRule 都不绘制。
- 普通 Rule 未命中时 ElseRule 按列表顺序绘制。
- 空 Symbolizer 的普通 Rule 可以抑制 ElseRule。
- Rule 的局部 Symbolizer Filter 不影响其他 Symbolizer，也不影响 ElseRule 判定。
- Symbolizer 几何适用性不匹配时跳过该 Symbolizer，Rule 仍保持命中；未配置几何适用性时保持原有不约束行为。
- Scale/Matrix 的无界、单边界、恰好 Min/Max 和单位不匹配都有测试。

### 7.2 迁移与发布

- 单个旧 StyleGroup 的名称、说明和 ID 映射可在生成的 StyleSheet 与诊断中追溯。
- 多个旧 StyleGroup 合成默认 StyleSheet 时，所有来源组均可追溯，说明不丢失。
- SLD Rule 名称/说明、ElseFilter、ScaleDenominator 和不支持元素均有对应测试。
- 旧配置缺少 `maxZoom` 时不会产生隐式 `20` 上限。
- 不支持的动态 Pattern、动态尺寸、动态枚举和非法透明度在求值时明确失败。

### 7.3 并发、资源和像素

- 两个并发请求使用同一 StyleSheet 但不同 Feature，动态颜色、DashArray、Font 和 Offset 不互相污染。
- 修改构造输入集合或求值返回集合不会改变已发布样式。
- `#RRGGBBAA` 与 Opacity 叠加的输出 alpha 符合乘法规则。
- 资源越过允许根目录、使用非允许协议、缺失或解码失败时均被拒绝。
- 图像测试检查实际像素、alpha 和图层叠放；仅 HTTP 200、PNG 签名或非空流不能作为通过条件。

### 7.4 后端契约

- Recording backend 能接收已求值的通用绘制参数，不需要调用 `StyleValue.Evaluate`。
- Skia backend 对现有 Fill、Line、Text、Marker、Raster 的像素结果保持基线。
- 后端能力不足时在发布或请求阶段返回明确错误，不生成残缺图片。

### 7.5 授权

- ResourceGroup 被拒绝时，直接 Layer、LayerGroup 和能力文档中的子资源均不可见。
- ResourceGroup 允许但 Layer 被拒绝时，同组其他 Layer 仍可独立访问。
- ResourceGroup 和 Layer 权限都允许但 LayerGroup 自身被拒绝时，不能通过展开组访问成员。
- LayerGroup 自身允许但任一必需成员的 ResourceGroup 或 Layer 被拒绝时，整个组请求失败。
- 直接 Layer、LayerGroup、WMS、WMTS、GetFeatureInfo 和能力文档使用同一资源身份和授权顺序。

### 7.6 请求过滤

- 合法的请求过滤能转换为参数化 SQL 并与固定 `FixedFilter` 取 AND 交集；旧 `sourceWhere` 的固定约束不能被请求过滤覆盖。
- FreeSql 不支持的操作符、字段权限不足、嵌套或条件数量超限均被明确拒绝。
- 验证路径和实际读取路径使用同一过滤转换语义，不出现“验证通过但执行失败”或两者结果不同。
- 请求过滤不能通过字段名、操作符或值注入 SQL，也不能绕过 Layer 固定过滤。

## 8. 建议实施顺序

1. 先修复 SM-01、SM-02、SM-03、SM-04、SM-18，建立规则、几何、可见范围和分层授权的契约测试。
2. 再修复 SM-05 至 SM-08，完成旧 JSON/SLD 到 StyleSheet 的身份和元数据迁移。
3. 再收紧 SM-09 至 SM-11，固定快照不可变性、集合隔离和错误诊断。
4. 修复 SM-12 至 SM-15，统一动态值校验、alpha 合成和资源加载边界。
5. 处理 SM-19，统一 PostgreSQL DynamicFilter 转换和请求过滤策略。
6. 最后处理 SM-16、SM-17，提取后端无关绘制参数并在发布阶段执行后端能力验证。
7. 每个阶段都保留旧配置回归样例，并在最后执行完整测试和像素验收。

## 9. 当前验证记录

已运行与样式、快照、规则选择和栅格规则相关的测试筛选，共 149 个测试全部通过。测试输出包含现有 NuGet 安全告警、若干过时 API 告警和 `StyleRule.Clone()` 过时告警；这些告警不改变本次偏差结论。

现有测试通过只能证明当前实现内部自洽，不能证明其满足详细设计。例如现有测试 `V2RulesMatchByScopeAndKeepSymbolizers` 验证的是按 Scope 触发 ElseRule 的旧行为，因此需要在修复 SM-01 时同步改写为 StyleSheet 全局 Else 语义测试。
