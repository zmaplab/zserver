# V2 模型重构实施计划

## 前置

- 基线分支：`feat/v2-first-version`，HEAD `c455756`（行为版 V2 已完成）。
- 不读取、不打印、不修改、不提交：`src/ZServer.API/conf/appsettings.json`、`src/ZServer.API/conf/zserver.json`、`src/ZServer.Tests/PostgreSourceTests.cs`。
- 每个子任务开始前先运行 `dotnet test` 基线，记录既有失败；不得把环境失败算作本任务回归。

## 执行顺序

1. [ ] `v2-model-core`：模型类型 + 校验 + 单元测试，不接线。
2. [ ] `v2-model-sources`：Profile 运行时、Provider/Reader、SourceInfo、Store 映射、旧 Source 适配。
3. [ ] `v2-model-styles`：StyleSheet/StyleRule/Symbolizer、规则语义、渲染器、旧样式/SLD 适配。
4. [ ] `v2-model-layers`：Layer/LayerGroup/DataBinding、快照图、Fields/Buffers、选择与鉴权。
5. [ ] `v2-model-render`：RenderRequest/Context/Service、后端/目标契约、Skia 适配、能力校验、像素基线。
6. [ ] `v2-model-integration`：协议切换、旧类型删除、像素对照、文档、全量验证。
7. [ ] 父任务最终复核：跨层安全/生命周期、提交链、归档、会话记录。

## 每个子任务的完成定义

- 实现已写入代码，生产路径真实使用（core 除外）。
- 针对性测试通过；Debug/Release 构建通过。
- 独立 `trellis-check` 复核；阻塞项已修复或有书面理由。
- 只提交本任务文件；敏感/无关文件不进入提交。
- 更新 `implement.md` 记录证据、残留风险；归档子任务。

## 验收命令

```bash
dotnet build ZServer.sln -c Debug
dotnet build ZServer.sln -c Release
dotnet test src/ZServer.Tests/ZServer.Tests.csproj
```

环境限制（真实 PostGIS、arm64 GDAL、跨进程锁、外部服务）必须在报告中标注为未验证，不得声称通过。

## 集成验收清单

- [ ] WMS GetCapabilities/GetMap/GetFeatureInfo、WMTS GetCapabilities/GetTile、XYZ 全部走新模型。
- [ ] 旧 JSON 等价配置发布成功；无法等价项报字段路径。
- [ ] 旧/新像素对照通过（明确容差）。
- [ ] `rg "StyleGroup|ISource|IGraphicsService|class Map" src --glob '*.cs'` 只命中允许的兼容/删除清单，最终为零。
- [ ] API 与 Silo 同版本部署说明、回滚步骤、弃用配置清单已更新。
- [ ] 全量构建/测试通过；skipped 项与环境依赖已列明。

## 回滚点

- 子任务提交即回滚点。
- 删除旧类型前必须完成像素对照；删除提交单独成一次，便于 revert。
- 不 push、不合并；由用户确认后另行处理。
