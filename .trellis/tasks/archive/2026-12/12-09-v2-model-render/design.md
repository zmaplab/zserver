# V2 model render 技术设计

## 1. 文件布局

```text
src/ZMap/Rendering/
├── RenderRequest.cs
├── RenderContext.cs
├── RenderService.cs
├── IImageRenderBackend.cs
├── IRenderTarget.cs
├── RenderTargetDescriptor.cs
├── RenderLimits.cs            # 复用/迁移现有
├── RenderRequestValidator.cs
└── Drawing/
    ├── FillDrawCommand.cs
    ├── LineDrawCommand.cs
    ├── TextDrawCommand.cs
    ├── MarkerDrawCommand.cs
    └── RasterDrawCommand.cs
src/ZMap.Renderer.SkiaSharp/
├── SkiaImageRenderBackend.cs
└── SkiaRenderTarget.cs
```

测试：`RenderServiceTests`、`RenderBackendTests`、`PixelRegressionTests`。

## 2. 请求模型

```csharp
public sealed record RenderRequest(
    ImmutableArray<LayerSelection> Selections,   // 已按绘制顺序排列（底层在前）
    long SnapshotVersion,
    Viewport Viewport,
    int Srid,
    Zoom? Zoom,                                  // Matrix 或 Scale，单位由 Zoom.Units 标明
    string Format,                               // 已规范化
    bool Transparent,
    string BackgroundColor,
    double PixelRatio,
    ImmutableDictionary<string, object> Environment,
    CancellationToken CancellationToken);
```

- `Selections` 由 layers 选择服务生成；`RenderService` 不再解析目标/鉴权/去重。
- 校验：`Width/Height > 0`、总像素 ≤ `RenderLimits.MaxPixels`（4096×4096）、`Format` 非空且规范化、`PixelRatio` 正有限、`Zoom` 与单位有效、`BackgroundColor` 可解析。
- 请求格式/透明与后端能力匹配；JPEG 不支持透明，WMTS/XYZ 用白色/背景色由入口决定，不在这里猜测。

## 3. 上下文与生命周期

```csharp
public sealed class RenderContext : IAsyncDisposable
{
    public RenderRequest Request { get; }
    public IRenderTarget Target { get; }
    public CoordinateTransformation Transformation { get; }
    public CancellationToken CancellationToken { get; }
    public void Track(ISourceReader reader);
    public ValueTask DisposeAsync();
}
```

- `RenderService` 创建 Target 后立即进入 `await using`；Reader 通过 `Track` 归属 Context，异常/取消时逆序释放。
- 输出流不归 Context 所有：`RenderService` 成功时把编码流交给调用方；失败/取消时释放。
- 不读取 `HttpContext`/`IServiceProvider`；入口显式传入 token、选择、环境变量。

## 4. 后端与目标

```csharp
public sealed record RenderTargetDescriptor(
    int Width, int Height, ModelExtent Extent, int Srid,
    string Format, bool Transparent, string BackgroundColor, double PixelRatio);

public interface IImageRenderBackend
{
    string Id { get; }
    ImageBackendCapabilities Capabilities { get; }
    bool CanEncode(string format, bool transparent);
    IRenderTarget CreateTarget(RenderTargetDescriptor descriptor);
}

public interface IRenderTarget : IDisposable
{
    void Draw(Geometry geometry, Symbolizer symbolizer, ExpressionContext context, CancellationToken ct);
    void DrawRaster(Envelope extent, Envelope geometry, ImageData image, RasterSymbolizer symbolizer,
        ExpressionContext context, CancellationToken ct);
    Stream Encode(string format, bool bordered, CancellationToken ct);
}
```

- 首版由 Target 内部对 `Symbolizer` 求值并调用现有渲染器；`Symbolizer`/`ExpressionContext` 后端无关，不泄漏 SK 类型。后续引入第二后端时再抽取 `Evaluated*` 参数，不把求值状态写回样式。
- `Draw` 负责将几何投影到画布坐标、裁剪、按 Symbolizer 类型分派；`DrawRaster` 处理影像范围与输出范围。
- `Encode` 返回的流必须独立于 Target 生命周期；Target dispose 后仍可读。
- `ImageBackendCapabilities` 继续使用现有 `Formats`/`TransparentFormats`；新增能力字段必须有生产消费，否则不加。

## 5. Skia 适配

```csharp
public sealed class SkiaImageRenderBackend : IImageRenderBackend
{
    public string Id => "skiasharp";
    public ImageBackendCapabilities Capabilities { get; }
    public IRenderTarget CreateTarget(RenderTargetDescriptor descriptor);
}

internal sealed class SkiaRenderTarget : IRenderTarget
{
    private readonly IGraphicsService _graphics;
    // Draw -> _graphics.Render(...Symbolizer...)
    // Encode -> _graphics.GetImage(...)
    // Dispose -> _graphics.Dispose()
}
```

- `SkiaImageRenderBackend` 启动时对每个声明格式做 1×1 编码探测；失败则从能力集合移除并记录，若关键格式不可用则拒绝启动/发布。
- `SkiaRenderTarget` 不新增静态可变 `SKPaint`；边框画笔按请求创建；编码缓冲用 `ownsData` 确定性释放；Dispose 顺序 canvas → bitmap。
- 透明/不透明背景仍由 Target 创建时按 descriptor 设置；WMS/WMTS 背景语义由入口映射到 descriptor。

## 6. RenderService

```csharp
public sealed class RenderService
{
    public RenderService(IImageRenderBackend backend, ILogger<RenderService> logger);
    public async Task<Stream> RenderAsync(RenderRequest request);
}
```

流程：

1. 校验 request；检查后端 `CanEncode`。
2. `CreateTarget`；创建 `RenderContext`。
3. 按 `Selections` 顺序（已是最底层在前）遍历：
   - Layer 不可见/超出范围 → 跳过（设计允许空选择）；
   - Vector：打开 `IVectorReader`，`await foreach` Feature；`StyleSheet.MatchRules`；对每条 Rule 的每个可见 Symbolizer 调 `Target.Draw`；
   - Raster/Tile：打开对应 Reader，读取影像/瓦片，调 `Target.DrawRaster`；
   - 必需成员失败不静默吞掉；异常向上传播。
4. `Target.Encode`；把流所有权交给调用方。
5. 释放 Context/Target/Reader；取消/异常不返回成功流。

- 不实现缓存（WMTS/XYZ 缓存仍在协议层，integration 切换时保留其版本化语义）。
- 日志记录快照版本、目标数、展开/绘制数、耗时、取消原因；不记录过滤原文/凭据。

## 7. 能力与错误

- 发布期：`RuntimeSnapshotBuilder` 用 `backend.Capabilities` 校验 Layer 声明的格式/透明组合与静态样式；`StyleRuleStore` 继续负责静态属性校验。
- 请求期：`CanEncode`/`RenderRequestValidator` 拒绝不支持格式；不支持效果用专用 `UnsupportedRenderingEffectException`；内部错误不泄露细节。
- 空输出：`Encode` 返回 null/空流 → 抛 `InvalidOperationException`；协议层映射为 `InternalError`，不缓存。
- 取消：`OperationCanceledException` 原样传播；协议层不伪装成功。

## 8. 像素基线

`PixelRegressionTests`：

- 合成 `IVectorReader`（确定几何/属性）与 `ColorRasterSource`（纯色 RGBA）。
- 场景：
  1. 两个面层，半透明叠放，验证顺序与 alpha；
  2. 线宽/虚线/端点；
  3. 文字（固定字体）与图标（内嵌 fixture）；
  4. 栅格 opacity/背景/透明；
  5. 空图层、无匹配规则。
- 同一 request 分别走旧 `Map.GetImageAsync`（旧样式/旧 Layer）与新 `RenderService`；逐像素比较：
  - 纯色/线/alpha：每通道差 ≤ 2；
  - 文字：非空像素包围盒差 ≤ 1px、覆盖率差 ≤ 5%；
  - 栅格：每通道差 ≤ 2。
- 把基线 PNG 哈希/尺寸写入 `research/pixel-baseline.md`；integration 删除旧路径前再次运行。

## 9. 测试

- `RenderServiceTests`：fake backend 记录 Draw 顺序/次数；可见性跳过；Reader 选择；异常传播；空选择；快照版本传递；非 HTTP 入口。
- `RenderBackendTests`：能力广告/探测；格式/透明拒绝；Encode 流在 Target dispose 后仍可读；取消/释放。
- `RenderServiceCancellationTests`：读取/绘制/编码阶段取消；Reader/Target 释放；不返回流。
- `ConcurrencyTests`：两个请求不同样式/背景并发，像素不串；无共享静态画笔。
- `PixelRegressionTests`：上述场景。

## 10. 兼容与风险

- `Map.GetImageAsync` 仍保留到 integration；render 任务用新图 + 新服务做对照，不删除旧路径。
- 首版 Target 内部求值；文档明确这是首版边界，不声称已实现完全后端无关的预求值命令流。
- 第二个后端未实现；fake backend 只验证契约/顺序/错误，不承诺像素一致。
- WMTS/XYZ 缓存不在 render 任务；integration 切换时保留 `SnapshotTileCache` 版本化/授权/取消语义。
- 环境限制：GDAL/PostGIS 读取按现有跳过策略；Skia 编码格式依赖本机构建，启动探测负责发现。
