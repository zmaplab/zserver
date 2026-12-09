# V2 model core 实施计划

## 前置

- 父任务：`12-09-v2-model-refactor`。
- 本任务只新增模型与测试，不修改生产调用链。
- 不得读取/打印/修改/提交敏感工作区文件。

## Steps

1. [x] 新建 `src/ZMap/Model/` 下的值类型：`ModelExtent`、`VisibleLimit`、`VisibleLimitUnits`、`ModelValidationException`。
2. [x] 新建资源与连接模型：`ResourceGroupDefinition`、`PoolingOptions`、`ConnectionProfileDefinition`、`RemoteAuthentication`、`RemoteRetryPolicy`、`RemoteCachePolicy`、`RemoteEndpointProfileDefinition`。
3. [x] 新建 Source 模型：`SourceDefinition`、`DatabaseSourceDefinition`、`FileSourceDefinition`、`RemoteSourceProtocol`、`RemoteSourceDefinition`、`SourceField`、`SourceGeometryType`、`SourceInfo`。
4. [x] 新建绑定与图层模型：`BufferRule`、`QueryOptions`、`LayerDataBinding`、`LayerDefinition`、`LayerGroupDefinition`。
5. [x] 实现 `ModelValidation` 的全部校验方法与图级校验。
6. [x] 添加 XML 文档注释：类职责、参数约束、返回值、异常、字段语义。
7. [x] 新增 `ModelCoreTests`，覆盖成功/失败分支、字段路径、不可变性、半开区间、全局重名与组引用。
8. [x] 运行 `dotnet build ZServer.sln -c Debug` 与定向测试；再运行全量测试确认无新增失败。
9. [x] 记录验证证据与残留风险到本文件，交独立复核。

## Validation Evidence

- `dotnet build src/ZMap/ZMap.csproj -c Debug`：成功，0 warning / 0 error。
- `dotnet build ZServer.sln -c Debug`：成功，仅 2 条既有 `System.Drawing.Common` NU1904 漏洞公告警告。
- `dotnet test --filter "FullyQualifiedName~ModelCoreTests"`：110 passed，0 failed（复核前 40，复核后补充失败分支与反射约束）。
- `dotnet test src/ZServer.Tests/ZServer.Tests.csproj`：428 passed，4 skipped，0 failed；跳过项为既有 GDAL/PostGIS/SLD/Function 环境占位。
- 新增文件只位于 `src/ZMap/Model/` 与 `src/ZServer.Tests/ModelCoreTests.cs`；未修改 `Layer`、`SourceStore`、`Map`、`StyleGroup` 等生产路径。

## Review Fixes

1. `RemoteEndpointProfileDefinition`/`RemoteAuthentication` 增加脱敏 `ToString()`：不再输出 `SecretRef`、代理凭据、基地址用户信息/查询串；请求头仅输出数量。原自动记录文本会把这些值写进日志。
2. `ModelValidation.ValidateUniqueLayerNames` 的重复名称错误改为指向后出现图层的真实配置路径 `layers.<id>.name`，消息包含冲突的既有图层 ID，避免用发布名冒充配置键且满足“报告冲突的两个资源”。
3. `RemoteCachePolicy.Ttl` 仅在 `Enabled` 时校验，关闭缓存时忽略历史零值，符合“关闭时忽略”的契约。
4. 补充 `SourceGeometryType`、`ServiceType` 的 `Enum.IsDefined` 校验，避免非法枚举值进入候选快照。
5. 测试补充连接/端点/源/发现结果/绑定/图层/图层组/可见范围的失败分支、成功分支、字段路径、缓存开关、脱敏与反射级不可变/依赖约束。

## Design Deviations

1. 定义类型实现为 `sealed record` + `init` 属性，而不是位置记录/显式构造函数；集合属性全部使用 `ImmutableArray`/`ImmutableHashSet`/`ImmutableDictionary`，因此没有可写集合，也不提供 `Clone()`。调用方在转换边界用集合表达式/`ToImmutableArray()` 复制；`with` 表达式供 Store 与测试构造变体。
2. `ConnectionProfileDefinition.Provider` 只校验非空；`postgis`/`postgresql` 白名单与 Provider 注册表绑定，留给 sources 子任务，避免核心模型绑定具体驱动。
3. `SslMode` 允许为空（交给驱动默认值），非空时只接受 `Disable/Allow/Prefer/Require/VerifyCA/VerifyFull`。
4. `ValidateSourceInfo` 与 `ValidateLayerDataBinding` 增加可选 `path` 参数，便于上层用 `layers.<id>.dataBinding` 等真实配置路径报告错误；单参数调用仍可用。
5. `ConnectionProfileDefinition.ToString()` 手动脱敏，避免记录自动生成的文本包含 `PasswordSecretRef` 值。
6. `VisibleLimit.MaxValue` 校验要求大于零（而非仅非负），避免旧配置的 `0=无界` 哨兵被静默解释为空可见范围；`MinValue` 允许 0，半开区间语义仍为 `[min,max)`。

## Residual Risks

- 记录类型的结构相等性对 `ImmutableArray` 使用底层数组引用比较；首版不使用定义对象做字典键/相等判断，若后续需要应显式比较标识。
- `Enum.IsDefined`、端口/池边界只覆盖首版契约；Provider 专属选项（如 Npgsql 超时字符串）仍由 sources 校验。
- `SourceInfo.Format` 被要求非空，而 V2 概念表标记为可选；本任务按“发现结果必须可诊断”处理，若后续 Provider 确实无法发现格式，应由 sources 任务放宽并记录。
- `LayerDataBinding.ToString()` 仍包含 `DefinitionFilter` 原文；异常消息已保证不含过滤器，但直接记录模型对象时调用方需自行判断过滤器敏感性。
- 真实 PostGIS、GDAL、跨进程缓存锁和外部服务未在本任务验证，依赖既有跳过策略。

## Review Gates

- 类型与设计文档一致；没有把运行时资源塞进定义模型。
- 校验错误可定位到字段路径；没有泄露凭据。
- 集合确实不可变。
- 不修改旧生产路径。

## Rollback

本任务只新增文件；如有问题直接 revert 本任务提交即可。
