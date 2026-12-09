# V2 model render 实施计划

## 前置

- 依赖 `12-09-v2-model-core`、`sources`、`styles`、`layers` 已提交。
- 本任务替换 layers 的过渡渲染入口，但暂不切换 WMS/WMTS/XYZ 协议入口。
- 不得读取/打印/修改/提交敏感工作区文件。

## Steps

1. [ ] 新增 `RenderRequest`、`RenderRequestValidator`、请求级 `RenderContext`（Target/Reader/取消/释放）。
2. [ ] 新增 `IImageRenderBackend`、`IRenderTarget`、`RenderTargetDescriptor`、绘制命令/参数类型；复用 `ImageBackendCapabilities`。
3. [ ] 实现 `RenderService`：校验 → 创建 Target → 遍历 Selections → Reader/Rule/Symbolizer → Encode；异常/取消释放。
4. [ ] 实现 `SkiaImageRenderBackend`/`SkiaRenderTarget`：包装现有 `IGraphicsServiceProvider`/渲染器；启动探测格式；输出流所有权；确定性释放。
5. [ ] 在 `RuntimeSnapshotBuilder` 接入后端能力：校验 Layer 格式/透明组合与静态样式；不可编码格式不发布/不广告。
6. [ ] 替换 layers 过渡渲染入口为 `RenderService`；确保新图 + 新服务可完成真实 Skia 渲染。
7. [ ] 建立 `PixelRegressionTests`：固定合成数据、旧/新路径逐像素对照、容差与基线记录。
8. [ ] 测试：编排顺序、可见性、Reader 选择、取消/释放、并发、能力拒绝、非 HTTP 入口、空图/无匹配规则。
9. [ ] 运行定向测试、Debug/Release 构建、全量测试；记录环境限制。
10. [ ] 交独立复核；修复阻塞后提交并归档。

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
