# 修改记录

## 2026-12-03

### 内存与原生资源生命周期

- 新增基于 `IMemoryCache` 的通用 `ResourceCache<TKey, TResource>`，支持容量限制、滑动过期、资源租约和延迟释放。
- 新增共享 `MemoryMappedFileCache`，COG 和 ShapeFile 共用内存映射，避免永久持有 `MemoryMappedFile` 原生句柄。
- GDAL Dataset 改为使用带租约的资源缓存；`RasterMetadata` 不再持有或释放共享 Dataset，读取完成后归还租约。
- ShapeFile 改为缓存空间索引，读取器和文件视图在每次枚举结束后释放。
- SLD 文件加载显式释放文件流，包括 Store 刷新和 `StyledLayerDescriptor.Load(string)`。
- 远程 WMTS 显式释放 `HttpRequestMessage` 和 `HttpResponseMessage`，使用 `IHttpClientFactory`、响应头读取模式和取消令牌。
- Skia 绘制路径补充 `SKPaint`、`SKImage`、`SKShader`、`SKImageFilter` 和临时效果对象的释放。
- 符号图片改为使用带租约的 `SKImage` 缓存，最多缓存 128 项，空闲 30 分钟淘汰；绘制中的图片不会被提前释放。
- 资源填充图片改为缓存 `SKImage`，避免每个要素重复解码。

### 请求与缓存安全

- WMS GetMap 和 GetFeatureInfo 限制单边最大 4096 像素，总像素最多 16,777,216。
- WMTS 和 XYZ 缓存键加入 `style`，避免不同样式复用错误瓦片。
- WMTS 路径对图层、矩阵集等外部字符串进行安全处理；包含路径分隔符、控制字符或 `.`/`..` 的内容改用哈希段，避免非法路径和路径穿越。
- 远程 WMTS 瓦片采用临时文件写入后原子移动，避免并发请求读取到半写文件。
- PostgreSQL 基础 SQL 按数据源键缓存，最多 1024 条、绝对过期时间为 1 分钟；未设置键时直接构建。

### 样式求值与渲染

- StyleGroup 改为在请求内复用样式对象，移除每个 Feature 的深 Clone；每个 Feature 渲染完成后递归清理表达式求值状态，并通过 `finally` 保证异常时恢复。
- 组级 Filter 为 `false` 时跳过整个 StyleGroup；补充 Filter、状态清理、异常恢复和 Clone/复用结果一致性测试。
- 新增 StyleGroup 求值基准：1000 个 Feature 时，托管分配从 8,548,800 B 降至 252,800 B，耗时约降至原来的 13%，Gen1 回收从 31.25 次降为 0。

### PostgreSQL 与数据读取

- PostgreSQL 查询改为 Dapper `QueryUnbufferedAsync` 和 `IAsyncEnumerable<Feature>`，渲染过程逐要素消费。
- 每次查询只创建独立 `NpgsqlConnection`；同一连接字符串复用带容量和 TTL 的 `NpgsqlDataSource`，连接结束后归还连接池。
- FreeSql 过滤 SQL 生成改为使用当前 `PostgreSource` 的连接字符串，移除硬编码连接配置和独立错误数据源。
- ShapeFile、PostgreSQL、渲染层和 FeatureInfo 路径统一使用异步枚举。
