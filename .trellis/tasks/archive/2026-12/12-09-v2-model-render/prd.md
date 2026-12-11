# V2 model render

## Goal

在 layers 的运行时图上建立真正的渲染编排层：`RenderRequest` → `RenderService` → `ImageRenderBackend` → 请求级 `RenderTarget` → 图片编码。SkiaSharp 只存在于后端实现；渲染失败、取消、资源所有权与后端能力校验保持上一轮已验收语义。协议入口在 integration 任务切换，本任务用新图 + 新渲染完成像素基线。

## Background

当前渲染由 `Map.GetImageAsync` 创建 `IGraphicsService`，再遍历旧 `Layer.RenderAsync`；`IGraphicsService` 同时承担画布、绘制和编码。layers 任务虽然建立了新图与过渡渲染入口，但还没有请求模型、后端契约和统一编排。需要把“谁组织读取/规则/求值”和“谁创建画布/编码”分开，才能支持第二个后端与 MVT 之外的独立演进。

## Requirements

- R1：新增 `RenderRequest`：有序 LayerSelection、SnapshotVersion、Viewport/CRS/尺寸、MatrixLevel 或 ScaleDenominator、Format、Transparent/BackgroundColor/PixelRatio、Environment、CancellationToken；所有输入在进入渲染前校验（非有限坐标、非正尺寸、像素总数、格式、缓冲范围）。
- R2：新增请求级 `RenderContext`：持有 Request、RenderTarget、坐标转换、Reader 会话/临时资源、取消令牌；成功、异常、取消均释放目标/会话/流；不跨请求复用。
- R3：新增 `RenderService`：按选择顺序遍历 Layer，处理可见性/范围/CRS，打开 Vector/Raster/Tile Reader，匹配 StyleRule，逐 Symbolizer 求值/绘制，最后编码；不直接使用 `SKCanvas`/`SKPaint`/具体编码器。
- R4：新增 `IImageRenderBackend` 与 `IRenderTarget`：
  - 后端声明稳定 Id、输出格式、透明格式与已支持能力；按请求尺寸/背景/透明度/像素比创建目标；
  - 目标接收后端无关的几何、Symbolizer 与 `ExpressionContext`，负责投影后坐标映射、裁剪、绘制、合成与编码；
  - 首版允许目标内部求值（`Symbolizer` 是后端无关模型）；不把 SK 类型写入样式/服务/选择。
- R5：Skia 适配：`SkiaImageRenderBackend` + `SkiaRenderTarget` 包装现有 `IGraphicsServiceProvider`/`IGraphicsService`/渲染器；成功流所有权转移；异常/取消释放画布、编码缓冲、Reader；不写失败缓存。
- R6：能力校验：发布期检查声明格式/透明格式与静态样式；启动时对声明的编码格式做一次真实探测，不能编码则拒绝启动/发布；请求期拒绝不支持的格式/透明组合；错误分类保持 `InvalidFormat`/`OperationNotSupported`/`InternalError` 区分。
- R7：取消贯穿：入口 token → RenderService → Reader → 绘制/编码；Orleans/非 HTTP 入口通过显式参数传入；取消不返回成功空图。
- R8：像素基线：用固定合成数据（面/线/半透明/文字/图标/栅格）对旧 `Map.GetImageAsync` 与新 `RenderService` 做逐像素对照；容差仅抗锯齿 ≤2/通道，文字按包围盒/非空像素比例。
- R9：测试覆盖编排顺序、可见性、Reader 选择、规则/符号顺序、空图层、无匹配规则、取消/释放、并发、后端能力拒绝、非 HTTP 入口。

## Acceptance Criteria

- [ ] `RenderRequest`/`RenderContext`/`RenderService`/`IImageRenderBackend`/`IRenderTarget` 存在并被新图真实使用。
- [ ] SkiaSharp 类型不出现在 `RenderService`、选择、Layer/Style 模型中。
- [ ] 新旧像素对照通过（明确容差）；叠放/alpha/背景/图层顺序有真实像素断言。
- [ ] 取消/异常释放目标、Reader、流；取消不写缓存、不返回成功空图。
- [ ] 格式/透明能力在发布/请求期被校验；不可编码格式不会先广告后失败。
- [ ] 并发请求不共享画布/求值状态；非 HTTP 入口可用。
- [ ] `dotnet build` 与全量测试无新增失败；环境限制如实记录。
- [ ] 敏感工作区文件未被读取/修改/提交。

## Out of Scope

- 协议入口切换与旧类型删除（integration）。
- 第二个图片后端（只建立契约并用 fake backend 验证）。
- MVT、RenderPlan、多 Render Pass、延迟标注、跨瓦片纹理/虚线。
- 新绘制效果（PatternFill 对齐、真正文字旋转等）。
