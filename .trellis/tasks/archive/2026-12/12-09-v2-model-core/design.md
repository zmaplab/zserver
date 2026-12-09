# V2 model core 技术设计

## 1. 文件布局

```text
src/ZMap/Model/
├── ModelExtent.cs
├── VisibleLimit.cs
├── ResourceGroupDefinition.cs
├── ConnectionProfileDefinition.cs
├── RemoteEndpointProfileDefinition.cs
├── SourceDefinition.cs
├── SourceInfo.cs
├── LayerDataBinding.cs
├── LayerDefinition.cs
├── LayerGroupDefinition.cs
├── ModelValidationException.cs
└── ModelValidation.cs
```

测试：`src/ZServer.Tests/ModelCoreTests.cs`。

## 2. 类型契约

### 2.1 基础值

```csharp
public readonly record struct ModelExtent(double MinX, double MinY, double MaxX, double MaxY);

public enum VisibleLimitUnits { Scale = 0, Matrix = 1 }

public readonly record struct VisibleLimit(VisibleLimitUnits Units, double? MinValue, double? MaxValue)
{
    public bool IsVisible(double current);
    public static VisibleLimit Unbounded(VisibleLimitUnits units);
}
```

- `IsVisible` 使用半开区间：`(MinValue ?? -∞) <= current < (MaxValue ?? +∞)`。
- `VisibleLimit` 构造不抛异常；校验由 `ModelValidation.ValidateVisibleLimit` 执行，便于配置解析时集中报错。
- `ModelExtent` 校验：四个值有限、`MinX < MaxX`、`MinY < MaxY`。

### 2.2 连接配置

```csharp
public sealed record PoolingOptions(bool Enabled = true, int? MinPoolSize = null, int? MaxPoolSize = null);

public sealed record ConnectionProfileDefinition(
    string Id,
    string Provider,
    string Host,
    int Port,
    string Database,
    string Username,
    string PasswordSecretRef,
    PoolingOptions Pooling,
    TimeSpan? ConnectionTimeout,
    TimeSpan? CommandTimeout,
    string SslMode,
    ImmutableDictionary<string, string> Options);
```

- `Provider` 首版允许 `postgis`/`postgresql`（大小写不敏感），后续 Provider 注册表可扩展，但模型不绑定驱动类型。
- `SslMode` 允许 `Disable`/`Allow`/`Prefer`/`Require`/`VerifyCA`/`VerifyFull`。
- `Options` 只允许非空键/值；Provider 专属白名单在 sources 子任务校验。
- 不提供 `Password` 属性；`ToString()` 不包含任何凭据值。

```csharp
public sealed record RemoteAuthentication(string Scheme, string SecretRef);
public sealed record RemoteRetryPolicy(int MaxAttempts, TimeSpan InitialDelay, bool RetryNotFound = false);
public sealed record RemoteCachePolicy(bool Enabled, TimeSpan? Ttl);

public sealed record RemoteEndpointProfileDefinition(
    string Id,
    Uri BaseUri,
    RemoteAuthentication Authentication,
    TimeSpan? ConnectTimeout,
    TimeSpan? RequestTimeout,
    int? MaxConnectionsPerServer,
    RemoteRetryPolicy RetryPolicy,
    string Proxy,
    RemoteCachePolicy CachePolicy,
    ImmutableDictionary<string, string> Headers);
```

- `BaseUri` 必须是绝对 `http`/`https` URI。
- 超时与 `MaxConnectionsPerServer` 为正。
- Headers 键非空、值不含 CR/LF；允许名单由 sources 校验。

### 2.3 Source 定义

```csharp
public abstract record SourceDefinition(string Id, string Name);

public sealed record DatabaseSourceDefinition(
    string Id, string Name, string ConnectionProfileId,
    string Schema, string TableOrView, string GeometryColumn, string IdColumn, int? SourceSrid)
    : SourceDefinition(Id, Name);

public sealed record FileSourceDefinition(
    string Id, string Name, string Uri, string Format,
    string LayerName, string Encoding, int? SourceSrid)
    : SourceDefinition(Id, Name);

public enum RemoteSourceProtocol { Wmts, Wms, Xyz }

public sealed record RemoteSourceDefinition(
    string Id, string Name, string EndpointProfileId, RemoteSourceProtocol Protocol,
    string Layer, string Style, string MatrixSet, string Format, int? SourceSrid)
    : SourceDefinition(Id, Name);
```

- 定位必需字段按 Provider 类型校验；不是所有字段都必填。
- `DatabaseSourceDefinition.TableOrView` 必填；`Schema`/`GeometryColumn`/`IdColumn` 可空。
- `FileSourceDefinition.Uri`/`Format` 必填；`LayerName` 用于容器格式。
- `RemoteSourceDefinition.EndpointProfileId`/`Protocol` 必填；WMTS 要求 `Layer`/`Style`/`MatrixSet`/`Format`，WMS 要求 `Layer`/`Format` 且至少一个 CRS（首版用 `SourceSrid`），XYZ 要求 `Format`。首版实际 Provider 只注册 WMTS，其余在 sources 任务明确拒绝。
- `SourceSrid` 为正整数（若提供）。

### 2.4 SourceInfo

```csharp
public enum SourceGeometryType { Unknown, Point, LineString, Polygon, MultiPoint, MultiLineString, MultiPolygon, GeometryCollection }

public sealed record SourceField(string Name, string Type, bool Readable);

public sealed record SourceInfo(
    int? Srid,
    ModelExtent? Extent,
    SourceGeometryType? GeometryType,
    ImmutableArray<SourceField> Fields,
    string Format,
    string GridSet,
    int? Bands);
```

- 字段名唯一、非空；`Bands` 正数。
- `Srid` 与 `Extent` 可空，表示 Provider 无法发现；不能把缺失当成 0。
- 显式配置与发现结果冲突的规则在 sources 任务实现；core 只提供类型。

### 2.5 LayerDataBinding 与 Layer

```csharp
public sealed record BufferRule(VisibleLimit VisibleLimit, double Size);

public sealed record QueryOptions(int? MaxFeatures, string OrderBy, TimeSpan? Timeout);

public sealed record LayerDataBinding(
    string SourceId,
    string DefinitionFilter,
    ImmutableArray<string> Fields,
    ImmutableArray<BufferRule> Buffers,
    QueryOptions QueryOptions);

public sealed record LayerDefinition(
    string Id,
    string Name,
    string ResourceGroupId,
    LayerDataBinding DataBinding,
    ImmutableArray<string> AvailableStyles,
    string DefaultStyleSheetId,
    ModelExtent? Envelope,
    VisibleLimit? VisibleLimit,
    ImmutableHashSet<ServiceType> Services,
    bool Enabled);

public sealed record LayerGroupDefinition(
    string Id,
    string Name,
    string ResourceGroupId,
    ImmutableArray<string> LayerIds,
    ImmutableHashSet<ServiceType> Services,
    ModelExtent? Envelope,
    ImmutableArray<int> CoordinateSystems,
    bool? Queryable,
    bool? Opaque,
    VisibleLimit? VisibleLimit,
    bool Enabled);
```

- `LayerDefinition.AvailableStyles` 非空、无空项、无重复；`DefaultStyleSheetId` 必须属于列表。
- `LayerDataBinding.Fields` 无空项、无重复；`Buffers` 每条 `Size >= 0` 且规则有效；`MaxFeatures` 正数；`Timeout` 正数；`DefinitionFilter` 可为空。
- `LayerGroupDefinition.LayerIds` 非空、无空项；允许重复（请求级按 Name 首次出现去重），但校验层不把重复当错误，保留旧配置兼容。
- `Services` 空集合表示不限制（旧配置语义），显式非空才是白名单。
- `Enabled` 默认由调用方显式给出，不在模型层猜测旧配置缺省。

## 3. 校验与错误

```csharp
public sealed class ModelValidationException : Exception
{
    public string Path { get; }
    public string Code { get; }
}

public static class ModelValidation
{
    public static void ValidateResourceGroup(ResourceGroupDefinition value);
    public static void ValidateConnectionProfile(ConnectionProfileDefinition value);
    public static void ValidateRemoteEndpointProfile(RemoteEndpointProfileDefinition value);
    public static void ValidateSource(SourceDefinition value);
    public static void ValidateSourceInfo(SourceInfo value);
    public static void ValidateLayerDataBinding(LayerDataBinding value);
    public static void ValidateLayer(LayerDefinition value);
    public static void ValidateLayerGroup(LayerGroupDefinition value);
    public static void ValidateVisibleLimit(VisibleLimit value, string path);
    public static void ValidateUniqueLayerNames(IEnumerable<LayerDefinition> layers);
    public static void ValidateLayerGroupReferences(IEnumerable<LayerGroupDefinition> groups, IEnumerable<LayerDefinition> layers);
}
```

- `Path` 使用配置路径，不拼用户输入值；`Code` 使用稳定短码（如 `required`、`range`、`duplicate`、`invalid`）。
- 校验失败立即抛第一个错误（配置加载可定位）；批量错误收集不在首版范围。
- 异常消息不包含密码、完整连接串或过滤器原文。

## 4. 不可变性

- 所有集合字段声明为 `ImmutableArray<T>`/`ImmutableHashSet<T>`/`ImmutableDictionary<TKey,TValue>`。
- 构造函数接收 `IEnumerable<T>` 时调用 `ToImmutableArray()`/`ToImmutableHashSet()` 复制；调用方后续修改原集合不影响模型。
- `ModelExtent`/`VisibleLimit` 为值类型；`LayerDataBinding` 等记录只持有不可变引用。
- 不实现 `Clone()`；不可变对象直接共享。

## 5. 测试

`ModelCoreTests`：

- 成功构造每个定义并通过校验。
- 每个失败分支断言 `ModelValidationException.Path` 与 `Code`。
- `VisibleLimit` 半开区间：min 包含、max 不包含、单边/双边无界。
- 集合不可变：传入 `List` 后修改，模型内容不变；`ImmutableArray` 不可写。
- 全局 Layer 名称重复被 `ValidateUniqueLayerNames` 拒绝。
- 组引用不存在 Layer 被 `ValidateLayerGroupReferences` 拒绝。
- `ConnectionProfileDefinition` 无 `Password` 属性；`ToString()` 不含密码值（用反射/字符串断言）。

## 6. 兼容与风险

- 只新增文件，不改旧类型；现有 300+ 文件不受影响。
- `ServiceType` 复用现有枚举，不新建重复类型。
- `ModelExtent` 与 NTS `Envelope` 的转换由后续 Provider/渲染边界完成，避免模型依赖可变几何对象。
- 若实现中发现设计字段需要调整（例如 RemoteSource 的 WMS 参数），在 `implement.md` 记录理由并同步父设计，不静默改语义。
