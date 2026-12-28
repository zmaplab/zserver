# 数据源连接与访问策略

`connectionProfiles` 描述数据库连接，`sources` 描述具体数据集。多个 Source 可以引用同一个 Profile：

```json
{
  "connectionProfiles": {
    "city": {
      "provider": "postgis",
      "host": "localhost",
      "port": 5432,
      "database": "maps",
      "username": "reader",
      "passwordSecretRef": "MAP_DB_PASSWORD",
      "pooling": { "enabled": true, "minPoolSize": 0, "maxPoolSize": 20 }
    }
  },
  "sources": {
    "roads": {
      "connectionProfileId": "city",
      "schema": "public",
      "tableOrView": "roads",
      "geometryColumn": "geom",
      "sourceSrid": 4326
    }
  },
  "sourceSecurity": {
    "allowedFileRoots": ["/srv/zserver/data"],
    "allowedRemoteEndpoints": ["https://tiles.example.org/wmts"]
  }
}
```

`passwordSecretRef` 指向进程环境变量的名称。旧数据源连接字符串配置仍可使用；旧图层的 `sourceTable`、`sourceSRID` 等覆盖生成独立的数据集定义。图层的 `sourceWhere` 是服务端固定过滤（例如软删除条件），会映射为运行时 `FixedFilter`；目前只接受由 `AND` 连接的字段和常量比较，不支持的 SQL 会在加载时以配置字段路径报错。请求过滤通过 `Z_FILTER` 传入，不能覆盖固定过滤；两者按 AND 组合，值通过数据库参数传递。`definitionFilter` 不属于当前配置契约。

`allowedFileRoots` 未设置时默认为进程工作目录。允许根的祖先、根目录、文件及其路径分量均不能为符号链接；GDAL 数据源仅接受本地 GeoTIFF，子数据集不受支持。部署时应确保数据目录及其祖先目录不允许不可信用户修改：路径校验和底层库打开文件不是一个原子操作。

远程 WMTS 默认拒绝所有端点，必须在 `allowedRemoteEndpoints` 中列出允许的 scheme、主机、端口和可选路径前缀。HTTP 客户端不自动重定向，响应体和解压后的能力文档限于 16 MiB。资源池按 Profile 和连接配置复用，容量达到上限且全部资源仍在使用时，新的 Profile 请求会失败，待租约释放后可重试。
