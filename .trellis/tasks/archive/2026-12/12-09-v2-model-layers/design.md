# V2 model layers 技术设计

## 1. 文件布局

```text
src/ZMap/
├── Layer.cs                 # 重写为不可变运行时 Layer
├── LayerGroup.cs            # 重写为不可变运行时组
├── LayerSelection.cs        # 请求级选择（从 Ogc 迁入或保留）
├── RuntimeSnapshot.cs       # 新运行时图与租约
src/ZServer/
├── Model/ConfigurationModelStore.cs
├── Runtime/RuntimeSnapshotBuilder.cs
├── Runtime/RuntimeLayerQueryService.cs
└── Runtime/RuntimeLayerRenderer.cs   # 过渡渲染入口
```

测试：`ConfigurationModelTests`、`RuntimeSnapshotTests`、`RuntimeSelectionTests`、`DataBindingTests`。

## 2. 配置模型

```csharp
public sealed class ConfigurationModel
{
    public ImmutableDictionary<string, ResourceGroupDefinition> ResourceGroups { get; }
    public SourceCatalog Sources { get; }
    public ImmutableDictionary<string, StyleSheet> StyleSheets { get; }
    public ImmutableDictionary<string, LayerDefinition> Layers { get; }
    public ImmutableDictionary<string, LayerGroupDefinition> Groups { get; }
}
```

`ConfigurationModelStore.BuildAsync(List<JObject>, CancellationToken)`：

1. 合并多个配置文档；重复资源 ID 拒绝。
2. 解析 `resourceGroups`/`styleSheets`/`styleGroups`/`sources`/`connectionProfiles`/`layers`/`layerGroups`。
3. 旧 `styleGroups`：
   - 每个命名组转成一条 `StyleRule`；
   - Layer 的 `styleGroups: [a,b]` → 默认 `StyleSheet`（ID 为 `{layer}-default` 或显式 ID），规则顺序保持；
   - `styleSheets`/`availableStyles`/`defaultStyle` 优先；不能与 `styleGroups` 组合。
4. 旧 `sourceTable/sourceSRID`：基于 `sources.<name>` 生成独立 `DatabaseSourceDefinition`，ID 形如 `{layer}__source`，共享 `ConnectionProfileId`；字段路径报 `layers.<name>.sourceTable/sourceSRID`。
5. `services` 空/缺省 = 不限制；非空 = 白名单。
6. 全局 Layer `Name` 唯一（跨组）；组引用必须存在；样式引用必须存在。
7. 失败抛 `ModelValidationException`，路径为 JSON 配置路径。

## 3. 运行时图

```csharp
public sealed class Layer
{
    public string Id { get; }
    public string Name { get; }
    public ResourceGroupDefinition ResourceGroup { get; }
    public LayerDataBinding DataBinding { get; }
    public ImmutableArray<StyleSheet> AvailableStyles { get; }
    public StyleSheet DefaultStyleSheet { get; }
    public ModelExtent? Envelope { get; }
    public VisibleLimit? VisibleLimit { get; }
    public ImmutableHashSet<ServiceType> Services { get; }
    public bool Enabled { get; }
    public SourceInfo SourceInfo { get; }
    public ISourceProvider SourceProvider { get; }
    public bool Queryable => SourceProvider.DataKind == SourceDataKind.Vector;
    public bool IsPublishedFor(ServiceType service);
}

public sealed class LayerGroup
{
    public string Id { get; }
    public string Name { get; }
    public ResourceGroupDefinition ResourceGroup { get; }
    public ImmutableArray<Layer> Layers { get; }   // 配置顺序，首项在顶层
    public ImmutableHashSet<ServiceType> Services { get; }
    public ModelExtent? Envelope { get; }
    public ImmutableArray<int> CoordinateSystems { get; }
    public bool Queryable { get; }
    public bool Opaque { get; }
    public VisibleLimit? VisibleLimit { get; }
    public bool Enabled { get; }
    public string RequestName { get; }             // 组有 ResourceGroup 时为 resourceGroup:name
}
```

- `Layer`/`LayerGroup` 不可变；无 `Clone()`；请求选择返回引用 + 选择数据。
- `Layer` 不持有 `ISource`、`StyleGroups`、`IHttpClientFactory`、`Filter`。
- `LayerGroup.Queryable`：任一成员 `Queryable && Enabled && 允许服务` 才为 true；`Opaque` 仅当所有成员都声明不透明时 true，无法证明为 false。
- `CoordinateSystems`：成员 SRID 交集；不得宣称成员不支持的 CRS。
- 组的 `RequestName`：有资源组时 `resourceGroup:name`，否则 `name`；能力文档与请求解析共用。

## 4. 快照

```csharp
public sealed class RuntimeSnapshot
{
    public long Version { get; }
    public ConfigurationModel Model { get; }
    public ImmutableDictionary<string, Layer> Layers { get; }
    public ImmutableDictionary<string, LayerGroup> Groups { get; }
    public RuntimeLayerQueryService QueryService { get; }
    public void Dispose(); // 释放 SourceCatalog/Provider/旧资源
}

public sealed class RuntimeSnapshots : IDisposable
{
    public RuntimeSnapshotLease Acquire();
    public Task PublishAsync(List<JObject> configurations, CancellationToken ct);
}
```

- 构建顺序：配置模型 → SourceCatalog（Profile/Provider/SourceInfo）→ StyleSheet 已发布对象 → Layer/Group 图 → 后端能力校验（render 接入）→ 原子替换。
- 失败：`PublishAsync` 抛错，`_current` 不变；首启无 `_current` 时 `Acquire` 抛 `Configuration is not ready`。
- 租约：引用计数；`Dispose` 递减，最后一个租约释放旧图；`RuntimeSnapshots.Dispose` 等所有租约结束后清理。
- 版本号进入日志、缓存身份、诊断；请求全程固定一个版本。

## 5. DataBinding 执行

- `DefinitionFilter` 在配置模型阶段做语法/字段校验（复用 `IRequestFilterValidator`/Provider 能力），请求过滤在鉴权后、缓存/查询前校验。
- 合并：`({fixed}) AND ({request})`，由 Provider 参数化编译；不得字符串拼接原始输入，不得让请求覆盖固定条件。
- `Fields`：首版仅用于 GetFeatureInfo 输出列裁剪；渲染读取完整字段（动态表达式依赖无法静态证明时，不做投影下推）。该边界写入文档和测试。
- `Buffers`：`FirstOrDefault(rule.VisibleLimit.IsVisible(zoom))`，缺省 0；`Size >= 0`；重叠规则 first-match；发布时记录重叠但不拒绝（保留旧配置）。
- `QueryOptions`：`MaxFeatures` 正数；`OrderBy` 只允许受控字段名/方向；`Timeout` 正数；Provider 不支持时拒绝并报告 `layers.<name>.queryOptions.*`。
- 空间范围：请求 BBOX 转 SourceInfo.SRID；Buffer 只扩大读取范围，输出仍按视口裁剪。

## 6. 选择与鉴权

`RuntimeLayerQueryService.SelectAsync`：

1. 解析原始目标（Layer 或 Group），大小写按现有协议规则；不存在/未发布/未授权统一 `LayerNotDefined`。
2. 直接 Layer：
   - `Enabled`、`IsPublishedFor(service)`、成员授权；
   - 样式参数为空 → 默认；非空必须精确匹配 `AvailableStyles`，否则错误；
   - 请求过滤按原始目标校验/保存。
3. Group：
   - 组与每个成员都满足服务/授权；
   - 样式参数为空 → 成员默认；非空 → 成员 `AvailableStyles` 同名匹配，未命中用默认；
   - 过滤按组成员应用；组本身不拥有样式。
4. 展开顺序：原始目标顺序 + 组内配置顺序；绘制时组内倒序（首项最后画）。
5. 去重：全局 Layer `Name` 首次出现；后续同名不绘制，不改变首次位置/样式/过滤；记录 `ExpandedCount`/`DrawnCount`。
6. `LayerSelection`：Layer 引用、选中 StyleSheet、请求过滤、原始目标索引、是否重复、来源；不修改 Layer。
7. 能力文档：只枚举可发布、服务允许、已授权目标；组广告可匹配的样式 ID，不广告不可请求样式；`RequestName` 用于客户端请求。

## 7. 过渡渲染

`RuntimeLayerRenderer.RenderAsync(LayerSelection, Viewport, srid, zoom, IGraphicsService, ct)`：

- 可见性（Layer/Group/VisibleLimit）→ 坐标转换 → 打开 Reader → 按 StyleSheet 匹配 Rule → 逐 Symbolizer 求值/绘制 → 栅格/瓦片直通。
- 复用现有 `IGraphicsService` 与渲染器；Render 子任务替换为 `RenderService`。
- 取消/异常释放 Reader、枚举器、流；不写缓存。

## 8. 测试

- `ConfigurationModelTests`：新旧混合、styleGroups 合成、source 覆盖共享 Profile、全局重名、组引用、样式引用、services 空值。
- `RuntimeSnapshotTests`：原子发布、失败保留、租约/旧图释放、版本固定、首启未就绪。
- `RuntimeSelectionTests`：直接/组样式、未知样式错误、组回退、去重、过滤对齐、服务白名单、未授权不泄露、能力文档 RequestName、并发选择不串。
- `DataBindingTests`：固定+请求过滤 AND、参数化、Fields 边界、Buffers first-match、QueryOptions 校验、CRS/缓冲范围。
- `RuntimeLayerRendererTests`：真实 Skia 像素、取消释放、空图失败、非 HTTP 入口。

## 9. 兼容与风险

- 旧 `LayerStore`/`Layer` 保留，避免协议入口立即切换；新图由 tests 与 render 任务消费。
- 旧 `Layer` 的 `Clone()`/请求样式字段在新模型中删除；选择结果改为引用 + 请求数据，不能写回。
- 全局重名是破坏性变更；旧配置若重名，候选发布拒绝并报告两个资源。
- `Fields` 首版不做渲染投影下推，避免动态规则缺字段；这是明确的性能边界，不是功能完成。
- `Opaque` 保守为 false；不为了广告而猜测。
- 组 `CoordinateSystems` 取交集；空交集不广告该组。
