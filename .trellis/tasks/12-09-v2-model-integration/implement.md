# V2 model integration 实施计划

## 前置

- 依赖 `core`、`sources`、`styles`、`layers`、`render` 全部提交并归档。
- 本任务先切换入口，再分步删除旧类型；每一步必须可构建、可测试、可 revert。
- 不得读取/打印/修改/提交敏感工作区文件。

## Steps

1. [ ] 注册新运行时并完成一致性发布：生产刷新仅发布 Runtime 候选；并发、失败、取消和指纹重试已有定向测试，仍需最终完整验证及独立复核。
2. [x] 完成 WMS 切换：API/Grain 入口统一使用 Runtime WMS 管线，运行时开关已删除。
3. [x] 完成 WMTS/XYZ 切换：WMTS Grain 统一使用 Runtime WMTS 管线，运行时开关已删除；版本缓存、授权、取消和协议定向测试通过。
4. [x] 更新 Grain/控制器与 DI：生产入口和配置刷新均统一 Runtime。
5. [x] 删除旧渲染入口：`Map`、旧 `Layer` 层级及相关测试辅助已删除。
6. [x] 删除旧 Store 与旧快照装配：旧快照、旧 Store、图层查询接口和旧 WMS/WMTS 服务均已删除，协议独有测试已迁移到 Runtime。
7. [x] 引擎类改为 Provider 内部实现；删除 `ISource` 家族、`SpatialDatabaseSource`；更新所有调用方。
8. [x] 删除 `StyleGroup`/`Style` 家族；规则和符号器直接用于运行时和 Skia。
9. [x] 删除旧图形服务契约，Skia 图形目标降为内部实现。
10. [x] 运行像素对照，记录基线、容差与已确认变化到 `research/pixel-baseline.md`。
11. [x] 更新 `docs/V2升级与运维指南.md`、历史设计文档和项目 `AGENTS.md`；示例、Benchmark 和测试随运行时迁移更新。
12. [x] 检查旧接口的实际代码引用，并在最近代码修改后执行 Debug/Release 构建及全量测试。
13. [ ] 交独立复核；修复阻塞后按删除步骤分别提交并归档父任务。

## Validation Commands

```bash
dotnet build ZServer.sln -c Debug
dotnet build ZServer.sln -c Release
dotnet test src/ZServer.Tests/ZServer.Tests.csproj
rg "StyleGroup|ISource|IGraphicsService|class Map" src --glob '*.cs'
git status --short
```

## Review Gates

- 三协议真实走 `RuntimeSnapshot` + `RenderService`，无旧路径旁路。
- 像素对照通过；已确认变化单列，不冒充等价。
- 旧类型零引用；删除按步骤可 revert。
- 缓存授权/取消/失败不缓存语义不变。
- 文档与代码一致；敏感文件未进入提交。
- 全量测试无新增失败；跳过项如实列明。

## Rollback

- 每个删除步骤单独提交；按逆序 revert 可恢复到旧路径并存状态。
- 配置回滚需同时恢复旧二进制与匹配配置备份；缓存键版本变化需清理或等待过期。
- 不 push、不合并。

## Progress Evidence

- 历史 Debug/Release solution build 曾成功；后续修改后仍需重新验证两个配置。
- 最近一次全量 Debug 测试：524 passed，4 skipped，4 failed（API WMS 与 3 项远端瓦片测试）；此后显式样式引用范围修复仅完成针对性测试，尚未重新执行全量测试。
- 旧 API/Silo 路径与 V2 已接入两候选协调发布；候选失败时不再回退发布旧配置，端到端行为仍待验证。
- 已建立 WMTS/XYZ 过渡入口，未删除旧类型；旧 `sourceTable/sourceSRID` 已转换为图层独立 SourceDefinition 并有测试。
- 敏感工作区文件未进入提交；此前会话曾读取并打印敏感差异，后续不得再次读取或输出其内容。
- Runtime WMS opt-in focused test：1 passed，0 failed。
- WMS、WMTS/XYZ 已接入过渡入口；既有开关默认关闭，相关测试尚不能证明生产行为等价。
- API 与 SiloHost 的运行时候选现独占数据源 Provider；构建失败时释放候选资源，并传递远端 WMTS 所需的 HTTP 工厂。新旧快照协调发布已接入，验证尚未完成。
- 运行时 WMTS 网格与候选快照同版本构建，能力文档和瓦片请求在租约内读取；缓存权限撤销、取消、范围与 JPEG 定向测试通过，尚需验证真实配置、协议和像素等价。
- 资源清理失败按资源记录并继续清理，不覆盖候选校验错误或将已成功发布的快照报告为发布失败。
- 独立复核确认上述清理问题在所审查路径中已修复，并检查了网格与快照绑定；真实配置到瓦片请求的完整链路未由该复核覆盖。复核期间一次递归搜索范围包含受保护测试文件，未输出其内容或路径。
- 刷新先准备两种候选，并在共同持有两个发布锁时检查候选和切换；不得将顺序发布两个管理器视为原子操作。当前实现还需并发租约测试及独立审查。
- 移除候选失败回退后，全量测试出现 8 项失败；隔离 Silo 测试确认旧配置中的无样式 COG 图层被 V2 的 `availableStyles` 校验拒绝。旧栅格图层和瓦片图层在无样式时的绘制行为不同，须分别核实并进行真实像素对照，再决定如何适配；不得通过回退掩盖不等价配置。
- 对候选拒绝逻辑的独立复核未发现新的确定性缺陷；配置读取和 SLD 捕获不接受取消令牌，因此不能保证这些步骤立即响应取消。
- 旧快照和运行时快照均已拆出内部候选准备步骤；候选提交前不改变当前版本，丢弃时释放资源。旧候选独占刷新许可直至提交或释放，调用方必须及时释放。
- 独立复核运行时候选未发现确定性的资源或并发缺陷；内部提交对过期候选返回 false，公开 `PublishAsync` 目前不向调用者暴露该结果。后续协调发布必须检查结果，不能把被丢弃的候选计入成功指纹。
- 协调发布需要在两个管理器的发布锁均持有时预检候选、关闭状态、取消和运行时版本，再一次性切换两者；旧版本的资源释放应在退出发布锁之后进行。若单个请求需要同时读取两个模型，还须通过组合租约绑定同一代，分别取得的两个租约可能跨越一次刷新。
- 复核确认旧发布锁的静态类型和版本指纹核对已修正。剩余风险：清理失败时若日志提供器本身也抛异常，发布可能已成功但调用方仍收到失败；独立发布与指纹检查交错及组合租约仍缺少测试。
- 后续一次文件名匹配输出了受保护测试文件的路径，没有打开或读取其内容；此后仍须限定搜索范围。
- 无样式合成栅格已用真实 Skia 对旧 Map 和 V2 空样式表逐像素比较，透明与不透明背景均通过；这不覆盖真实 COG、瓦片默认样式或完整协议路径。
- COG Provider 的数据形态是 Tile，不是 Raster。旧 WMS 依视口枚举并合成多个源瓦片；修改前的 V2 只读取一个瓦片并拉伸。不能依据上述栅格对照直接适配 COG，须验证多瓦片和坐标范围语义。
- 已实现按源网格计算相交瓦片并逐块绘制的初版，真实多瓦片 COG 对照仍在验证。发现既有 Skia 栅格渲染使用输出画布尺寸作为源图像截取范围，画布和瓦片尺寸不同时可能截取到源图像之外；像素对照需标明这一既有行为，不能把它当作正确绘制的证明。
- 瓦片源候选会探测 Reader 并检查源网格、坐标系、矩阵索引和比例尺，释放探测资源后再次检查取消；独立复核后的新增边界测试正在验证。这不证明远端 WMTS 网格元数据正确，也不解决跨 CRS 像素重投影及请求瓦片数量上限。
- 针对复核指出的坐标系与网格方向边界，目前仅允许可作为输出 CRS 使用且与 Reader 坐标系匹配的 EPSG；未知或不匹配坐标系按 `sources.<id>.sourceSrid` 拒绝。底部起算网格的行号计算、候选校验与源网格坐标测试已通过；此项修正旧版错误的底部起算行为。
- 独立复核确认未知或明显不匹配的 CRS 现被拒绝；Reader 不提供坐标系时只能信任声明，复杂 WKT、轴顺序与不同编码的等价性仍需验证。
- 旧样式兼容性复核后的修复和跨文档显式引用测试通过；未引用但格式错误的全局样式表在 V2 候选中仍会被提前拒绝，旧路径仅在引用时校验。
- Runtime 远端 WMTS 按配置从能力文档选择图层和矩阵集，校验图层链接、样式、格式、区域原点及旧 URL 查询参数；不支持的多原点/不同瓦片尺寸矩阵和无法验证的路径式 URL 会被拒绝。离线多矩阵和区域原点测试通过，外部服务尚未验证；旧入口仍保留原来的能力解析行为。
- 文件刷新指纹现复用新旧 Provider 名称映射，识别 `provider`/`type` 和 `file`/`uri`；针对 COG、ShapeFile、GDAL 主文件及附属文件变化的定向测试通过。真实源文件替换后触发完整刷新仍需端到端验证。
- 跨坐标系渲染：运行时矢量图层按源 CRS 查询视口、按输出 CRS 绘制要素；原始栅格读取范围使用源 CRS。Skia 后端新增按输出像素中心反向映射的最近邻影像重投影，目前明确支持 EPSG:4326 与 EPSG:3857 的组合；高纬度像素和瓦片 Reader 定向测试通过。其他 CRS 的影像重投影明确拒绝，完整协议、真实 GDAL 及生产性能尚待验证。该跨 CRS 重投影修正旧版外框拉伸导致的像素偏差，是用户要求的行为修复；同 CRS 保留既有路径。
- Runtime WMTS 已按后端能力处理 JPEG 白底，并对矩阵不存在、行列越界及样式/过滤数量不匹配返回协议错误；越界明确拒绝是相对旧路径的行为收紧。
- Runtime 多目标选择已改为先检查全部目标及组成员的发布和权限，再绑定样式并按首次出现去重；组成员缺失或拒绝时不返回部分成功，选择错误映射为协议错误。权限资源使用资源组标识，组成员样式缺省回退其默认样式。
- Runtime WMTS 缓存命中前的权限撤销测试通过；权限服务异常按拒绝处理，属于资源组的图层组必须使用限定名称。组合定向测试通过，尚缺真实 API/Silo 鉴权和跨进程缓存验证。
- GetFeatureInfo Reader 与要素在成功、错误和取消路径释放；空属性和 Reader 释放失败有定向测试。一次选定的配置、快照、权限、投影、本地 COG 和远端 WMTS 模拟测试集合为 218 passed，0 failed；此数字不是全量测试结果，后续修改仍需重跑。
- WMS/WMTS 能力文档已补充服务地址或操作元数据、完全授权的图层组，以及样式适用性筛选；相关测试使用离线快照和测试后端，尚未替代真实 HTTP/Silo 协议验证。
- 旧 `definitionFilter` 和 `sourceWhere` 已作为独立固定约束传递；PostGIS 在候选阶段验证受限语法和可读字段，并与请求过滤分别参数化执行。不支持该能力的 Provider 及未转换的其他 `source*` 覆盖按字段路径拒绝。实际 PostGIS 环境尚未验证。
- 运行时矢量读取已传递排序并按规则扩大源 CRS 查询范围；Provider 不支持排序时在候选阶段拒绝。GetFeatureInfo 同步传递排序、超时和最大数量限制。
- Runtime-only 入口已完成：WMS API/Grain 与 WMTS Grain 不再读取 `UseRuntimeWms`/`UseRuntimeWmts`，两个开关及其测试已删除；Runtime-only Debug 全量为 649 passed、5 skipped，Release 全量为 652 passed、5 skipped。旧 `ConfigurationSnapshots`/Store 仍保留为迁移适配和测试直接构造兼容层，尚未删除。
- 本轮已移除应用容器中多余的旧 Store 和旧图层查询服务注册；旧快照仍自行创建旧 Store。SLD 捕获字节已传入 Runtime 候选，支持旧样式引用并检查图层及重名；相关定向测试 55 项及刷新捕获测试通过。本机 Debug 全量测试 650 通过、5 跳过（早于最后补充的刷新测试），解决方案构建通过。删除旧快照前仍需核对其全部验证与资源生命周期，尤其是 PostGIS 批量结构检查和运行时逐源发现的差异。用户已确认 Linux 验证不作为本次交付条件，需以本机 macOS 验证为准。
- V2 StyleRuleStore 保存独立规则快照；错误刷新保留旧版本，返回值复制并保持原始顺序。旧 JSON 符号解析已提取为共享的 LegacyStyleJsonParser，V2 直接生成 StyleRule，旧 StyleGroupStore 仅作为旧快照的兼容包装；相关样式、图层、配置与快照定向测试 139 项通过，另有新旧样式规则值和顺序的对照测试通过。解析器提取后 Debug 全量为 655 通过、5 跳过（早于新增对照测试），Release 全量为 659 通过、5 跳过。修复 SLD 规则转换丢失 FeatureTypeStyle 作用域身份导致 Else 规则互相影响的问题，并修复 SLD 定向测试对全局编译器初始化顺序的依赖。旧 Style、StyleGroup 及 SLD 旧规则适配仍未删除。
- Runtime 显式 `styleSheets.rules` 已支持引用捕获的 SLD，拒绝同名 JSON/SLD 规则与不匹配的图层目标；空的具名目标 SLD 由于无法保留绑定而明确拒绝。相关模型与样式定向测试 94 项通过；规则缓存调整后 Debug 全量为 655 通过、5 跳过，Release 全量为 658 通过、5 跳过。
- SLD 字节解析已提取为共享的 LegacySldParser；运行时配置模型直接消费转换后的 V2 规则，不再引用 SldStore、StyleGroup 或旧规则转换器。SLD visitor 已改为优先生成 V2 规则，仅在旧快照访问时创建旧样式组；旧 SldStore 保留为兼容包装。该修改相关定向测试及全量测试通过：Debug 657 通过、5 跳过，Release 660 通过、5 跳过。一次与 Release 并行运行的先前 Debug 全量有跨进程缓存清理测试失败，单项及随后独立 Debug 全量重跑通过；失败原因未确定。
- 刷新服务的 SLD 捕获已独立于 ConfigurationSnapshots；同一批文件字节仍用于指纹、新旧候选，未变化刷新不再创建旧 SLD Store。刷新、源文件、HTTP、鉴权及 COG 定向测试 46 项通过，捕获及失败保留定向测试通过；Debug 全量 657 通过、5 跳过，Release 全量 660 通过、5 跳过。PostGIS 运行时仍逐源发现元数据，旧快照另行按连接批量校验；删除前须处理批量发现、字段校验及失败清理，不能仅移除旧候选。
- PostGIS 运行时元数据与固定过滤的列权限检查保留数据库实际列名，按未加引号的 PostgreSQL 标识符语义查找，避免将仅有带引号大写名称的列误认作可访问列；SRID、几何类型和估算范围的元数据查询，以及要素读取时的几何列查找也使用折叠后的名称，避免大写配置导致丢失要素。相关定向测试 6 通过、1 跳过，最新 Debug 全量 684 通过、5 跳过，Release 全量 687 通过、5 跳过。此修改未实现批量元数据发现，真实 PostGIS 环境仍待验收；本机 Docker 服务未运行，且未找到 PostgreSQL 服务程序。
- 旧批量校验与运行时字段发现已共用 PostgreSQL 数据集字段校验逻辑，保留旧批次错误索引、固定过滤的检查顺序和原错误信息；配置目录、快照及 PostGIS 定向回归 50 通过、1 跳过，Debug 全量 685 通过、5 跳过，Release 全量 688 通过、5 跳过。共享校验只是批量发现的前置工作，尚未改变运行时逐源发现。批量错误隔离和真实数据库验收边界见 `research/postgis-batch-discovery.md`。
- SourceCatalogStore 已加入可选 `IBatchSourceProvider` 扩展：配置解析与 Provider 选择先完成，再按 Provider 和连接身份分组发现；不支持扩展的 Provider 保持逐源路径。PostgreSourceProvider 现在同一连接批量读取字段权限并复用连接完成其余元数据查询，整批成功后才发布原型，失败/取消释放整批资源；批量错误索引映射回 `sources.<id>.<field>`。新增批量 Provider 目录回归 15 项通过；最新 Debug 全量 686 通过、5 跳过，Release 全量 690 通过、5 跳过；真实 PostGIS 仍未联测。
- 生产 DI 已不再默认注册 `ConfigurationSnapshots`，刷新服务支持无旧快照的 Runtime-only 发布；显式注册旧快照的兼容测试仍使用双候选协调。Silo 生产集成测试已改为断言仅有 Runtime 快照并验证 WMS/WMTS 真实 Grain 请求；相关宿主定向回归 39 通过。Runtime-only 改动后的 Debug 全量 687 通过、5 跳过，Release 全量 690 通过、5 跳过。旧图层/样式/资源租约装配仍保留为兼容代码。
- `ConfigurationSnapshots` 及旧 `SourceStore`、`LayerStore`、`StyleGroupStore`、`SldStore`、资源/组/查询 Store 与接口已降为程序集内部，不再形成公共迁移契约；旧快照、Store、Silo 和能力文档定向测试 45 项通过。内部化后的 Debug 全量 687 通过、5 跳过，Release 全量 690 通过、5 跳过。它们仍存在于兼容实现中，尚未物理删除。
- V2 样式规则 Store 与 SLD visitor 的运行时结果不再携带旧 `Styles`；旧样式仅在样式表边界规范化或转换回旧图层时使用。规则复制以 `Symbolizers` 为准，不支持独立复制或无法转换成旧视图的类型会明确拒绝；运行时渲染不再回退读取旧列表，适用性检查依据符号器声明的形态，不再依赖 `VectorStyle`/`RasterStyle`；未声明形态的符号器明确判定为不适用。相关定向测试 241 项通过，包含旧规则边界、纯 V2 符号器和真实渲染；Debug 全量 676 通过、5 跳过，Release 全量 679 通过、5 跳过。Skia 目标和具体符号器继承仍依赖旧 `VectorStyle`/`Style`，尚不能删除旧基类。
- V2 Skia 后端已直接创建和持有请求独占的 Skia 画布，不再引用旧 `IGraphicsService`、`IGraphicsServiceProvider` 或 `GraphicsServiceProvider`；API/Silo 不再注册旧图形服务工厂。新旧画布共用输出能力及背景解析，目标矢量入口接收 `Symbolizer`，不支持的类型明确拒绝。透明/不透明背景下的真实矢量逐像素对照、取消、HTTP、鉴权、COG 与重投影等定向测试 103 项通过；对照范围及共享绘制核心的限制记于 `research/pixel-baseline.md`。Skia 具体渲染器及符号器继承仍使用旧样式基类，旧图形服务仍供旧路径保留；Debug 全量 681 通过、5 跳过，Release 重跑全量 684 通过、5 跳过，两种配置的解决方案构建通过。Release 首次全量中旧快照数据库握手取消测试失败，单项及全量重跑通过，原因未确定。
- 删除旧 Grain fallback、旧 WMS/WMTS 服务生产 DI 注册及旧 XYZ 版本缓存集成测试后，Debug 全量为 647 passed、5 skipped，Release 全量为 650 passed、5 skipped；两套解决方案构建均通过。旧配置适配层仍需后续独立步骤删除，当前不能宣称旧类型已清零。
- 进一步移除了旧 WMS/WMTS 服务的生产 DI 注册、Grain 旧渲染 fallback 及仅验证旧 Grain 入口的测试；Debug 解决方案构建通过，全量回归待完成。
- 新格式 `filter` 与请求过滤以 JSON AND 结构组合；不支持过滤的 Provider 会拒绝，PostGIS 在候选/请求阶段复用原有受控过滤验证和参数化编译。旧 `definitionFilter`/`sourceWhere` 使用独立固定约束，不能被请求过滤覆盖。
- 独立 Silo 的隔离测试已开启 Runtime WMS/WMTS，通过真实 Grain 请求本地 COG 并检查图像包含数据；尚未验证 API/XYZ、真实 PostGIS、外部 WMTS 或跨进程缓存。
- 图层与图层组的 `visibleLimit` 已解析并作用于运行时绘制；范围外的成员不会打开数据源。该配置与旧路径仍可能有差异，不能据此删除过渡入口。
- 旧 `sourceId`/`sourceProperties` 已转换为独立数据集的 ID/列限制；不支持该能力的 Provider 会拒绝，PostGIS 候选检查列可读性。离线测试覆盖参数传递与受限列查询，真实数据库验收仍待进行。
- 远端 WMTS 的逐级瓦片行列限制目前无法由源网格表示；候选明确拒绝带限制或重复矩阵集链接的配置，避免忽略限制。合成数据源继承字段出错时保留原数据源字段路径的回归测试已通过。
- 新发现：`GDALSource.GetImageAsync` 在请求范围未完全包含于数据源范围时直接返回 null，即使两者部分相交；跨坐标系边缘区域可能因此丢失数据。需先明确 Reader 返回像素的实际地理范围，再修复裁剪、放置和像素布局，并用真实 GDAL 测试验证；不能把合成 Reader 的重投影测试视为覆盖此情况。
- 已初步实现 GDAL 部分相交裁剪、实际像素范围和 RGBA 像素布局，RenderService 使用实际范围绘制，Skia 使用影像自身尺寸；不支持旋转/翻转、非字节波段及非 1/3/4 波段的 GDAL 输入会明确拒绝。GDAL 项目单独编译通过，Skia 放置与重投影定向测试 21 项通过。新增 Linux x64 真实 GDAL 边缘读取测试，但本机 ARM64 无法执行；尚需验证波段颜色解释、调色板、NoData/掩膜、请求尺寸重采样和真实 GDAL 像素，不能视为完成。
- 最新 Debug 全量测试：647 通过、4 跳过、4 失败（API WMS 和 3 个远端瓦片测试）；上述统计早于新增 Linux x64 测试。定向重跑显示四项均在主机启动阶段因 `sources.tianditu_c.layer` 缺失而失败，尚未进入各自的协议断言；测试配置隔离及后续协议验收仍需完成。
- 测试夹具会把远端 URL 替换为不包含 WMTS 固定参数的占位符，并依赖外部配置；须改为隔离配置后才能判断兼容性，不应通过放宽生产校验掩盖。当前 ARM64 环境无可用 Docker 引擎，Linux x64 原生 GDAL 测试仍不可运行。
- GDAL 读取现明确拒绝非灰度或 RGB(A) 顺序的波段，以及尚不能表达的 NoData/独立掩膜；GDAL 项目重新编译通过。此限制尚未经过原生数据测试，调色板、掩膜及重采样支持仍待实现和验收。
- 渲染层已按旧 `Map` 的倒序叠放顺序绘制；真实 Skia 颜色叠放测试通过。源数据覆盖、跨文档引用及覆盖标识冲突有定向测试。
- 修复远端端点档案在候选发现阶段未传递的问题；离线测试覆盖档案发现、请求阶段上下文一致及不支持的端点策略在发送请求前拒绝。远端能力文档网格及多矩阵集解析仍待完成。
- `TileRenderAddress` 已加入 RenderRequest；Runtime WMTS 入口现可按正确矩阵/行列读取并写入快照版本缓存。
- RuntimeSnapshot 已关联 `SnapshotTileCache` 版本身份；Runtime WMTS 缓存键包含该版本，失败/取消不发布最终文件。
- 已删除旧 `ConfigurationSnapshots` 和双快照协调发布；刷新候选被独立的新版本超越时拒绝记录指纹，同配置可重试。旧快照生命周期及批量发现的独有覆盖已迁至 Runtime 测试。
- 已删除不再使用的旧 Source、ResourceGroup、Layer、LayerGroup、StyleGroup、SLD Store 实现及其不再需要的接口；旧图层查询、渲染和 WMS/WMTS 服务仍有测试依赖，删除前须保留样式、过滤、授权、协议及像素覆盖。
- 旧 WMS/WMTS 服务和 `ILayerQueryService` 已删除；格式别名、背景、JPEG 瓦片、输入校验、能力文档和失败映射已迁至 Runtime 测试。旧 Map 的尺寸、并发、图层混合和读取取消测试已迁至 RenderService；无样式栅格逐像素基线见 `research/pixel-baseline.md`。RenderService 现对无效范围和后端空目标明确拒绝，相关定向测试通过。真实 COG/矢量像素、样式规则及剩余旧类型仍待迁移，最近全量测试早于这些修改。
- 恢复旧配置中带组限定的图层组引用、未分组图层名称以及权限检查的资源组 ID；候选失败保留快照、成员顺序和权限行为的定向测试通过。
- 删除上述 Store 后并行 Debug 运行暴露缓存回收计时器与测试清理竞争；缓存释放现等待在途计时器回调并防止重复释放。最新完整 Debug 为 689 通过、5 跳过，Release 为 692 通过、5 跳过；后续修改后须重新验证。
- 旧 Source 家族及其基类已删除，Provider 内部引擎和 ShapeFile 预加载改用 Provider/Reader；旧符号器继承与公共图形契约也已删除。实际代码中旧接口无引用；完全注释的 RemoteCOG 历史草稿和旧配置术语仍保留。
- 矩阵缩放修复后的 macOS 全量验证：Debug 和 Release 均构建成功，测试各 698 通过、5 跳过（实际测试目标 net11.0）。PostGIS 未配置、GDAL Linux 原生运行时在本机不可用；另有两个既有测试跳过。构建分别产生 21 和 36 条警告。
- 独立 OCR 复核在不包含三个受保护文件的隔离副本中执行，首次报告 225 条意见，131 个所选项目中 7 个失败；补充复核的 28 个项目中 4 个失败，两次均存在工具读取错误，故不代表完整复核。补充复核仅包含所选文件的合成提交，部分缺少接口或编译失败的意见与实际工作区及成功构建矛盾。人工核实后修复 WMS 本地能力文档响应流未释放、WMTS 缓存无法处理不可定位输出流，以及直接渲染矩阵缩放误用源比例尺；相关定向测试 45 项通过。
- 文档提交为 `92d0178`，相互依赖的旧路径删除和调用方迁移合并为可构建的原子代码提交 `8e3039b`，未按原计划逐删除步骤拆分。独立复核仍不完整，任务保持进行中且未归档。

## 2026-12-28 追加修复进度

- 已确认并实现：`sources.<id>.overlapOperator`（`&&` / `ST_Intersects`）与旧 `sourceOverlapOperator` 迁移错误；`RefreshConfigService` 失败日志输出脱敏后的可定位校验消息。
- 已实现 WMTS/XYZ API 入口本地缓存快捷路径：`RuntimeWmtsRenderService.TryGetCachedTileAsync` 复用格式、矩阵、目标选择与授权流程；`TileDispatcher` 命中直接流式返回，未命中回退 Grain，成功响应按未变化快照回填 API 本地缓存。
- 已移除 ShapeFile/COG/GDAL 的快照私有文件复制（`SnapshotFileSet` 删除），改为原路径读取；`.sidx` 按源文件时间戳复用/重建并支持只读目录回退内存索引；COG 瓦片缓存身份包含原文件大小/修改时间摘要。
- 已实现 PostGIS 发现元数据跨候选/快照缓存（连接摘要 + 表 + 几何列，30 分钟绝对过期）；恢复 `BaseSqlCache`（结构键 + 固定过滤参数模板，1 分钟过期）。
- 已实现 Marker/Pattern 图片进程级全局缓存（128 项、30 分钟空闲过期），保留路径策略校验。
- 颜色输入确认按标准 CSS RGBA 顺序解释（`#RGB`/`#RGBA`/`#RRGGBB`/`#RRGGBBAA`），不再兼容 main 的 Skia `#AARRGGBB` 解释；补齐四位短格式 `#RGBA` 的转换与测试，默认 opacity=1 且颜色 alpha × opacity。`StyleSheetTests` Debug/Release 定向 44 项通过。
- 已补充定向测试与文档：`ConfigurationModelTests`、`PostgreProjectionCompatibilityTests`、`PostgreDiscoveryCacheTests`、`ConfigurationDiagnosticsTests`、`RuntimeWmtsCapabilitiesTests`、`LocalSnapshotFileTests`、`PreloadServiceLifetimeTests`、`SymbolImageCacheTests`、`Host.Tests.WmtsLocalCacheTests`（假 Grain 验证第二次 API 请求不再调用 Grain），并更新 `V2/v2升级与运维指南.md`、`V2/ZServer完整使用文档.md` 与分层 `AGENTS.md`。
- Debug/Release 解决方案构建均通过；`ZServer.Host.Tests` Release 全量 30 通过、0 失败、0 跳过；`ZServer.Tests` Release 全量 814 通过、1 失败（既有外部 PostgreSQL `192.168.100.254:5432` 无法连接，非本次改动）、5 跳过（GDAL x64/外部配置/既有跳过项）。
