# 像素对照记录

## Skia 目标与旧图形服务边界

- 测试：`RenderServiceTests.SkiaTargetMatchesRecordedVectorPixels` 和 `SkiaTargetDrawsVectorSymbolizerWithExpectedPixels`。
- 数据：EPSG:4326，范围 `[0, 0, 10, 10]`，32×32 像素，范围 `[2, 2, 8, 8]` 的合成面，纯色 `#c73412`。
- 场景：透明背景及不透明背景 `0x112233`；对全部像素的 RGBA 值逐一比较，容差为 0。另独立检查面中心颜色和透明背景。
- 结果：本机 macOS ARM64 定向测试通过，以上两个背景场景的像素完全一致。删除旧调用依赖前，对旧输出的逐行 RGBA 字节计算 SHA-256 并保存在测试中，后续对运行时全部像素验证摘要。
- 限制：旧图形服务入口与新目标最终调用同一个 Skia 绘制核心，因此对照验证的是目标创建、背景、绘制入口和编码边界；它不是独立的旧渲染管线基线，也不能证明完整协议像素等价。

线、文字、栅格、图层组合、真实 PostGIS 和本机原生 GDAL 的完整新旧像素等价仍需分别验证。现有本机原生 GDAL 测试因仓库仅打包 Linux 运行时而跳过。

## 多瓦片 COG 基线

- `CogFixtureTests.MultiTileRenderingMatchesRecordedPixels` 使用仓库 `tiny-cog.tif`，在 EPSG:3857 下分别渲染完整范围 `[0,0,512,512]` 和裁剪范围 `[64,64,448,448]`，输出均为 512×512。
- 删除旧 Map 调用前，两场景在本机已对旧输出和运行时输出逐像素比较，红、绿瓦片均参与；随后记录旧输出逐行 RGBA 字节的 SHA-256，现由运行时测试比对完整像素摘要并确认两种颜色均可见。
- 基线依赖测试 fixture 与当前 Skia 输出；渲染器、fixture 或平台变化时，须先调查像素差异，不能直接更新摘要。

## 无样式栅格背景基线

- 使用 EPSG:4326、32×32 合成红色栅格和空样式表，旧 Map 与运行时输出曾逐像素比较。
- 删除旧入口依赖前，额外验证旧输出每个像素：透明背景为 RGBA `(0,0,0,0)`，不透明背景 `0x112233` 为 `(17,34,51,255)`；两个场景均通过。
- `RenderRequestTests.StylelessRasterMatchesRecordedPixels` 保留这些逐像素断言并验证数据源被读取一次；此基线只覆盖无样式时的背景行为。
