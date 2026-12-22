# PostGIS 批量发现的兼容边界

- 旧快照使用参数化的集合查询一次检查同一连接上的数据集及列权限；运行时当前仍逐源建立连接并发现关系、字段、SRID、几何类型和估算范围。
- 字段与权限校验已共享，但运行时批量发现尚未实现。候选失败或取消时必须释放所有已经创建的原型、连接和其他资源，并保留可定位到数据源字段的错误。
- 当前逐源估算范围只在 `ST_EstimatedExtent` 抛出 PostgreSQL 异常时将该源的范围设为未知。批量查询必须维持这个单源失败边界，不能让一个数据集使整批失效，也不能以全部范围未知替代成功结果。
- [PostGIS 文档](https://postgis.net/docs/ST_EstimatedExtent.html)说明，缺少统计信息时现代版本返回 `NULL`，不代表所有失败都会返回 `NULL`；旧版本及部分关系类型仍需验证异常行为。
- 本机安装的 Npgsql 11 文档说明 `NpgsqlBatch.EnableErrorBarriers` 可隔离各命令的服务端错误，但显式事务中第一个错误仍会使后续命令失败。是否能在读取结果时恢复并正确对应每个数据集，需使用真实 PostGIS 环境验证；不能仅凭该选项推断完整的资源和错误语义。
- 本机未发现运行中的 PostgreSQL，Docker 服务不可用。实现和验收仍需覆盖表、视图、缺少统计信息、权限不足、取消及候选清理。
- SourceCatalogStore 现支持 `IBatchSourceProvider`：先解析并校验全部数据源定义，再按 Provider 和连接身份分组批量发现；不支持扩展契约的 Provider 继续逐源发现。批量 Provider 返回缺失结果或带数据集索引的错误时，目录映射回 `sources.<id>` 字段路径。
- PostgreSourceProvider 已实现该扩展契约：同一连接只打开一个连接，字段和列权限目录一次批量读取，随后在同一连接上完成每个数据集的关系、SRID、几何类型和估算范围查询。原型只在整批元数据成功后发布；取消或失败会释放整批新建源。
- SourceCatalogTests 覆盖了同一连接档案的批量 Provider 调用次数、顺序及结果映射；批量扩展不改变非批量 Provider 的逐源行为。
- 目录回归还覆盖了批量 Provider 报告第二个数据集 `Geometry` 错误时，错误路径映射为 `sources.buildings.Geometry`，避免把批次索引泄露为不可定位的内部错误。
