# V2 model render 实施计划

## 前置

- 依赖 `12-09-v2-model-core`、`sources`、`styles`、`layers` 已提交。
- 本任务替换 layers 的过渡渲染入口，但暂不切换 WMS/WMTS/XYZ 协议入口。
- 不得读取/打印/修改/提交敏感工作区文件。

## Steps

1. [x] 新增 `RenderRequest`、`RenderRequestValidator`、请求级 `RenderContext`（Target/Reader/取消/释放）。
2. [x] 新增 `IImageRenderBackend`、`IRenderTarget`、`RenderTargetDescriptor`；复用 `ImageBackendCapabilities`。
3. [x] 实现 `RenderService`：校验 → 创建 Target → 遍历 Selections → Reader/Rule/Symbolizer → Encode；异常/取消释放。
4. [x] 实现 `SkiaImageRenderBackend`/`SkiaRenderTarget`：包装现有 `IGraphicsServiceProvider`/渲染器；输出流所有权和确定性释放。
5. [ ] 在 `RuntimeSnapshotBuilder` 接入完整后端发布能力校验，留待协议/发布集成阶段。
6. [x] 新图 + 新服务完成空画布真实 Skia 编码；完整 Layer 过渡入口留待后续。
7. [ ] 固定合成数据的旧/新逐像素基线，留待真实 Layer Reader 过渡入口接入后。
8. [x] 测试编排空选择、能力拒绝、取消、目标释放、非 HTTP Skia 编码。
9. [x] Debug/Release 构建和全量测试。
10. [ ] 独立复核；修复阻塞后提交并归档。

## Validation Commands

```bash
dotnet build ZServer.sln -c Debug
dotnet build ZServer.sln -c Release
dotnet test src/ZServer.Tests/ZServer.Tests.csproj --filter "FullyQualifiedName~RenderService|FullyQualifiedName~RenderBackend|FullyQualifiedName~PixelRegression|FullyQualifiedName~Concurrency"
dotnet test src/ZServer.Tests/ZServer.Tests.csproj
```

## Review Gates

- RenderService 不引用 SkiaSharp；样式/选择不持有 SK 类型。
- 目标/Reader/流的所有权在成功/异常/取消三条路径正确。
- 像素对照通过且容差书面化；不接受只断言 HTTP/PNG 签名。
- 能力探测/发布校验/请求校验一致，不先广告后失败。
- 并发无共享画布/画笔/求值状态。

## Rollback

新旧渲染路径并存；revert 本任务提交后仍走 layers 过渡入口。integration 切换后再回滚需同时回滚 integration。

## Verification Evidence

- Debug/Release solution build：成功。
- Render 定向测试：4 passed，0 failed。
- 全量测试：461 passed，4 skipped，0 failed。
- 敏感工作区文件未读取、未修改、未提交。

## Design Deviations and Risks

- 后端契约位于 `ZMap.Rendering`，编排服务位于 `ZServer.Rendering`，避免核心库依赖宿主和 Skia。
- 当前 RenderService 已消费 RuntimeLayerSelection、SourceProvider/Reader 和 StyleSheet；完整矢量/栅格真实像素基线仍需后续把 RuntimeLayerRenderer 接入协议前的固定测试数据。
- Skia 后端包装现有 `IGraphicsService`，具体 Symbolizer 仍通过旧渲染基类适配；旧类型删除留给 integration。
- 独立复核子代理未运行，原因是模型额度限制。
