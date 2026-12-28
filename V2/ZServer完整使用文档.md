# ZServer V2 完整使用文档

本文是 ZServer V2 的部署、配置、样式、过滤和接口使用手册。示例以当前 V2 运行时为准，配置在发布前会经过候选快照校验；任意一个数据源、样式、引用或字段不合法，候选版本都会被拒绝。

本文中的路径均以容器工作目录 `/app` 或源码目录根为基准。生产环境请把示例中的密码、Token、域名、文件路径和数据库名称替换为实际值，不要直接使用示例凭据。

## 1. 服务组成和配置文件

ZServer 由 ASP.NET Core API、Orleans Silo、运行时配置快照、数据源 Provider、样式规则和 SkiaSharp 图片后端组成。单机模式把 API、Orleans Client 和 Silo 放在一个进程中；集群模式使用 PostgreSQL 保存 Orleans 集群成员和提醒服务状态。

主要服务地址如下：

| 地址 | 方法 | 用途 |
| --- | --- | --- |
| `/healthz` | GET | 进程健康检查，不要求配置快照可用 |
| `/readyz` | GET | 配置就绪检查；首次配置加载失败时不会就绪 |
| `/wms?request=GetCapabilities` | GET | WMS 1.1.1 能力文档 |
| `/wms?request=GetMap...` | GET | WMS 地图渲染 |
| `/wms?request=GetFeatureInfo...` | GET | WMS 要素查询 |
| `/wmts?request=GetCapabilities` | GET | WMTS 1.0.0 能力文档 |
| `/wmts?...` | GET | WMTS 瓦片 |
| `/xyz/{layers}?z=...&x=...&y=...` | GET | XYZ 瓦片 |
| `/api/v1.0/tools/crs_authority` | POST | WKT 坐标系查询 |

常用文件：

| 文件 | 作用 |
| --- | --- |
| `conf/appsettings.json` | API、认证、Orleans、配置源和 OpenTelemetry 配置 |
| `conf/zserver.json` | 数据源、样式、资源组、图层组、图层和安全策略 |
| `conf/serilog.json` | Serilog 日志配置 |
| `sld/` | 外部 SLD 文件目录；SLD 内容参与配置快照指纹 |
| `cache/` | 瓦片缓存和数据源内部缓存 |
| `shapes/`、`data/` | ShapeFile、COG 或 GDAL 文件，必须位于允许根目录内 |

V2 的协议入口使用 `RuntimeSnapshot`。配置刷新过程是：

```text
读取配置
  → 解析数据源和安全策略
  → 发现数据源元数据
  → 解析样式和 SLD
  → 构建图层/图层组
  → 校验全部引用和渲染能力
  → 原子发布 RuntimeSnapshot
```

候选版本失败时保留当前版本。首次启动没有成功发布的快照时，服务不会报告为就绪。

配置格式解析与快照发布相互隔离：`RuntimeSnapshotFactory` 负责将 JSON/SLD 构建为 `ConfigurationModel` 和 `RuntimeSnapshot`，`IRuntimeSnapshotManager` 只负责版本、租约和原子发布。

集群模式下通过 `ConfigurationGrain` 协调唯一配置版本和管理权租约：只有一个节点读取配置文件与 SLD；管理节点先构建并校验候选快照，集群版本提交成功后再发布本地快照，若本地提交失败则保留旧快照并标记未应用集群版本（`UnappliedClusterConfigurationVersion`），其它节点从集群获取同一版本后构建本地快照；管理权租约可通过 `ConfigurationManagerLeaseSeconds` 配置。

WMS 的部署执行模式由 API 组合根选择：`WmsCluster=false` 使用 `LocalMapRequestExecutor` 直接调用本地 Runtime 服务，`WmsCluster=true` 使用 `OrleansMapRequestExecutor` 调用 `IWMSGrain`。WMTS/XYZ 不存在与 WMS 对称的本地直连路径：即使 `standalone=true` 或 API 与 Silo 同进程部署，请求也始终经过 `TileDispatcher` 进入 `IWMTSGrain` / `IWmtsCapabilitiesGrain`。`WMTSGrain` 作为同一瓦片路由键的串行并发控制边界，用于避免重复渲染和缓存击穿，并保持单机与集群的调度语义一致。

## 2. Docker 部署

### 2.1 构建镜像

仓库根目录的 `Dockerfile` 使用 .NET 11 SDK 编译，并使用 .NET 11 ASP.NET Runtime 运行：

```bash
docker build -t zserver:v2 .
```

启动镜像前准备目录：

```text
deploy/
├── docker-compose.yml
├── conf/
│   ├── appsettings.json
│   ├── zserver.json
│   └── serilog.json
├── data/
├── shapes/
├── sld/
├── fonts/
└── cache/
```

容器内建议挂载到：

```text
/app/conf
/app/data
/app/shapes
/app/sld
/app/fonts
/app/cache
```

### 2.2 最小单机 Docker Compose

下面的部署运行一个 PostGIS 和一个 ZServer API。ZServer 使用单机 Orleans 模式，因此不要求 Orleans 集群数据库；PostGIS 仍然用于地图数据。

`docker-compose.yml`：

```yaml
services:
  postgis:
    image: postgis/postgis:16-3.4
    container_name: zserver-postgis
    restart: unless-stopped
    environment:
      POSTGRES_DB: maps
      POSTGRES_USER: zserver
      POSTGRES_PASSWORD: change-this-password
    volumes:
      - postgis-data:/var/lib/postgresql/data
    healthcheck:
      test: ["CMD-SHELL", "pg_isready -U zserver -d maps"]
      interval: 10s
      timeout: 5s
      retries: 10

  zserver:
    build:
      context: ..
      dockerfile: Dockerfile
    image: zserver:v2
    container_name: zserver-api
    restart: unless-stopped
    depends_on:
      postgis:
        condition: service_healthy
    ports:
      - "8200:8200"
    environment:
      ASPNETCORE_URLS: http://+:8200
      ZSERVER_Port: "8200"
      ZSERVER_Standalone: "true"
      ZSERVER_EnableAuthorization: "false"
      CITY_DB_PASSWORD: change-this-password
      TZ: Asia/Shanghai
    volumes:
      - ./conf:/app/conf:ro
      - ./data:/app/data:ro
      - ./shapes:/app/shapes:ro
      - ./sld:/app/sld:ro
      - ./fonts:/app/Fonts:ro
      - ./cache:/app/cache
    healthcheck:
      test: ["CMD-SHELL", "wget -q -O - http://127.0.0.1:8200/healthz >/dev/null"]
      interval: 10s
      timeout: 5s
      retries: 12

volumes:
  postgis-data:
```

对应的 `conf/appsettings.json`：

```json
{
  "standalone": true,
  "EnableAuthorization": false,
  "AuthenticationSchemes": "Token",
  "tokens": [
    "development-token"
  ],
  "apiName": "zserver-api",
  "config": {
    "provider": "file",
    "address": "conf/zserver.json"
  },
  "orleans": {
    "invariant": "Npgsql",
    "siloName": "zserver",
    "clusterId": "zserver",
    "serviceId": "zserver",
    "gatewayPort": 41113,
    "siloPort": 31113,
    "dashboard": false
  }
}
```

对应的 `conf/zserver.json`：

```json
{
  "sourceSecurity": {
    "allowedFileRoots": [
      "/app/data",
      "/app/shapes"
    ]
  },
  "connectionProfiles": {
    "city": {
      "provider": "postgis",
      "host": "postgis",
      "port": 5432,
      "database": "maps",
      "username": "zserver",
      "passwordSecretRef": "CITY_DB_PASSWORD",
      "pooling": {
        "enabled": true,
        "minPoolSize": 0,
        "maxPoolSize": 20
      },
      "connectionTimeout": 15,
      "commandTimeout": 30,
      "sslMode": "Prefer"
    }
  },
  "sources": {
    "roads": {
      "provider": "postgis",
      "profile": "city",
      "schema": "public",
      "tableOrView": "roads",
      "geometryColumn": "geom",
      "idColumn": "id",
      "sourceSrid": 4326
    }
  },
  "styleGroups": {
    "roads-style": {
      "styles": [
        {
          "type": "fill",
          "color": "#d9e8f5",
          "opacity": 0.75
        },
        {
          "type": "line",
          "color": "#3d6f99",
          "width": 1,
          "opacity": 1
        }
      ]
    }
  },
  "resourceGroups": {
    "city": {
      "name": "city",
      "description": "城市数据"
    }
  },
  "layers": {
    "roads": {
      "resourceGroup": "city",
      "source": "roads",
      "sourceWhere": "enabled = true",
      "fields": [
        "id",
        "name",
        "enabled",
        "geom"
      ],
      "maxFeatures": 100000,
      "orderBy": "id asc",
      "timeout": 30,
      "styleGroups": [
        "roads-style"
      ],
      "services": [
        "WMS",
        "WMTS"
      ],
      "enabled": true
    }
  }
}
```

启动和验证：

```bash
docker compose up -d
docker compose logs -f zserver

curl -i http://127.0.0.1:8200/healthz
curl -i http://127.0.0.1:8200/readyz
curl "http://127.0.0.1:8200/wms?request=GetCapabilities"
```

Token 认证时请求头应使用：

```bash
curl -H "Authorization: Bearer development-token" \
  "http://127.0.0.1:8200/wms?request=GetCapabilities"
```

### 2.3 使用已发布镜像

如果已经有镜像，可以把 Compose 中的 `build` 替换为：

```yaml
image: your-registry.example.com/zserver:v2
```

镜像的入口脚本会执行字体缓存刷新，然后启动 `dotnet zapi.dll`。如果设置了 `CONFIG_SOURCE`，入口脚本会把该文件中的 `${ENV_NAME}` 替换为容器环境变量，再生成 `/app/conf/appsettings.json`：

```yaml
environment:
  CONFIG_SOURCE: /app/conf/appsettings.template.json
  CITY_DB_PASSWORD: change-this-password
```

模板示例：

```json
{
  "standalone": true,
  "config": {
    "provider": "file",
    "address": "conf/zserver.json"
  },
  "orleans": {
    "connectionString": "Host=${ORLEANS_DB_HOST};Database=${ORLEANS_DB_NAME};Username=${ORLEANS_DB_USER};Password=${ORLEANS_DB_PASSWORD}"
  }
}
```

`${NAME}` 替换功能只处理名称符合 `[A-Za-z_][A-Za-z0-9_]*` 的环境变量。不要把包含密码的生成后文件提交到代码仓库。

### 2.4 集群模式

集群模式设置：

```json
{
  "standalone": false,
  "orleans": {
    "connectionString": "Host=orleans-db;Port=5432;Database=orleans;Username=orleans;Password=change-this-password",
    "invariant": "Npgsql",
    "siloName": "zserver-node-1",
    "clusterId": "zserver-prod",
    "serviceId": "zserver",
    "gatewayPort": 20001,
    "siloPort": 10001,
    "dashboard": false
  }
}
```

集群数据库需要允许 ZServer 执行仓库中的 `Npgsql.sql` 初始化脚本。每个节点的 `clusterId`、`serviceId` 和 Orleans 数据库必须一致；`siloName`、`siloPort`、`gatewayPort` 和 `HOST_IP` 必须按节点区分。

`ConfigurationGrain` 通过命名存储 `ConfigurationStorage` 持久化配置版本、配置内容和管理权租约。集群模式下该存储使用 ADO.NET Grain Storage，数据写入 `OrleansStorage` 表并依赖 `OrleansQuery` 中的 `WriteToStorageKey`、`ReadFromStorageKey`、`ClearStorageKey` 和 `DeleteStorageKey` 查询；`Npgsql.sql` 可重复执行，已有集群数据库升级时重新执行该脚本即可幂等迁移并补齐缺失查询。单机模式使用内存存储，进程重启后配置版本和租约重置。

集群部署注意事项：

1. API 和 Silo 必须使用同一版本的 `ZServer.Interfaces`、Grain 和配置。
2. Orleans `siloPort`、`gatewayPort` 只能对受信任的内部网络开放。
3. `HOST_IP` 应设置为其他节点可访问的容器或主机地址。
4. 新旧版本不能滚动混入同一个 Orleans 集群。
5. 独立 `ZServer.SiloHost` 也必须拥有相同的 `conf/zserver.json`、`sourceSecurity`、字体、SLD 和权限配置。

## 3. `appsettings.json` 完整配置

下面是应用主配置的完整参考。没有使用的认证方案可以删除；`EnableAuthorization=false` 时 API 不要求认证。

```json
{
  "standalone": true,
  "EnableAuthorization": false,
  "AuthenticationSchemes": "Token",
  "tokens": [
    "replace-with-a-long-random-token"
  ],
  "apiName": "zserver-api",
  "GatewayBearer": {
    "Name": "X-Userinfo",
    "Issuer": "",
    "Audience": ""
  },
  "JwtBearer": {
    "Authority": "https://identity.example.com",
    "RequireHttpsMetadata": true,
    "ValidateAudience": true,
    "ValidateIssuer": true,
    "ValidIssuer": "https://identity.example.com",
    "ValidateLifetime": true,
    "KeyPath": ""
  },
  "permissionApi": "",
  "config": {
    "provider": "file",
    "address": "conf/zserver.json",
    "appId": "",
    "appSecret": ""
  },
  "OpenTelemetry": {
    "Endpoint": "",
    "ApiKey": "",
    "SamplerProbability": 0.5,
    "Namespace": ""
  },
  "WmsCluster": true,
  "ConfigurationCacheTtl": 10,
  "orleans": {
    "connectionString": "Host=orleans-db;Port=5432;Database=orleans;Username=orleans;Password=replace-me",
    "invariant": "Npgsql",
    "siloName": "zserver-node-1",
    "clusterId": "zserver-prod",
    "serviceId": "zserver",
    "gatewayPort": 20001,
    "siloPort": 10001,
    "dashboard": false
  }
}
```

### 3.1 主机和端口

| 字段 | 类型 | 说明 |
| --- | --- | --- |
| `standalone` | bool | `true` 使用本地 Orleans；`false` 使用 ADO.NET 集群 |
| `WmsCluster` | bool | 仅选择 WMS 的执行器：`true` 通过 `IWMSGrain`，`false` 在 API 内直接调用 Runtime 服务。生产集群通常保持 `true`；WMTS/XYZ 始终通过 Orleans Grain |
| `orleans.siloName` | string | 当前 Silo 名称；集群内应唯一 |
| `orleans.clusterId` | string | Orleans 集群 ID；同一集群一致 |
| `orleans.serviceId` | string | Orleans 服务 ID；同一服务一致 |
| `orleans.gatewayPort` | int | Orleans Client gateway 端口 |
| `orleans.siloPort` | int | Silo 内部通信端口 |
| `orleans.dashboard` | bool | 是否启用 Dashboard；只建议在受保护网络启用 |
| `orleans.invariant` | string | 当前集群 Provider 使用 `Npgsql` |
| `orleans.connectionString` | string | `standalone=false` 时的 Orleans PostgreSQL 连接 |

命令行和环境变量可以覆盖主机配置。常用环境变量如下：

| 环境变量 | 对应配置 | 示例 |
| --- | --- | --- |
| `ASPNETCORE_URLS` | Kestrel 监听地址 | `http://+:8200` |
| `ZSERVER_Port` | HTTP 端口 | `8200` |
| `ZSERVER_Standalone` | `standalone` | `true` |
| `ZSERVER_EnableAuthorization` | `EnableAuthorization` | `true` |
| `ZSERVER_ClusterConnectionString` | `orleans.connectionString` | PostgreSQL 连接串 |
| `ZSERVER_ClusterInvariant` | `orleans.invariant` | `Npgsql` |
| `ZSERVER_ClusterSiloName` | `orleans.siloName` | `zserver-node-1` |
| `ZSERVER_ClusterId` | `orleans.clusterId` | `zserver-prod` |
| `ZSERVER_ClusterServiceId` | `orleans.serviceId` | `zserver` |
| `ZSERVER_ClusterSiloPort` | `orleans.siloPort` | `10001` |
| `ZSERVER_ClusterGatewayPort` | `orleans.gatewayPort` | `20001` |
| `ZSERVER_ClusterDashboard` | `orleans.dashboard` | `false` |
| `ZSERVER_HOST_IP` | Orleans 广播地址 | `10.0.0.12` |
| `ZSERVER_LOG_PATH` | 默认日志文件路径 | `/var/log/zserver/zserver.log` |
| `ZSERVER_OpenTelemetry__Endpoint` | `OpenTelemetry.Endpoint` | OTLP gRPC 地址 |

ASP.NET Core 环境变量使用双下划线表示 JSON 层级，例如：

```bash
ZSERVER_OpenTelemetry__Endpoint=http://otel-collector:4317
ZSERVER_orleans__connectionString='Host=orleans-db;Database=orleans;...'
```

### 3.2 认证和授权

`EnableAuthorization=false` 时所有 API 请求通过默认授权策略。

启用 Token 认证：

```json
{
  "EnableAuthorization": true,
  "AuthenticationSchemes": "Token",
  "tokens": [
    "replace-with-a-long-random-token"
  ],
  "apiName": "zserver-api"
}
```

请求：

```bash
curl -H "Authorization: Bearer replace-with-a-long-random-token" \
  "http://localhost:8200/wms?request=GetCapabilities"
```

启用 JWT：

```json
{
  "EnableAuthorization": true,
  "AuthenticationSchemes": "JwtBearer",
  "apiName": "zserver-api",
  "JwtBearer": {
    "Authority": "https://identity.example.com",
    "RequireHttpsMetadata": true,
    "ValidateAudience": true,
    "ValidateIssuer": true,
    "ValidIssuer": "https://identity.example.com",
    "ValidateLifetime": true
  }
}
```

JWT 必须包含 `scope=zserver-api`。多个 scope 使用空格分隔，服务会拆成多个独立的 `scope` Claim。

启用网关身份头：

```json
{
  "EnableAuthorization": true,
  "AuthenticationSchemes": "GatewayBearer",
  "apiName": "zserver-api",
  "GatewayBearer": {
    "Name": "X-Userinfo",
    "Issuer": "https://identity.example.com",
    "Audience": "zserver-api"
  }
}
```

`GatewayBearer` 信任反向代理写入的 `X-Userinfo`。代理必须先删除客户端原始请求中的同名 Header，再写入认证后的值。API 不能直接暴露给不可信客户端。

旧示例中的 `GatewayJwtBearer` 节名称不会被当前认证注册代码读取，请使用 `GatewayBearer`。

`permissionApi` 用于资源级授权：

```json
{
  "EnableAuthorization": true,
  "AuthenticationSchemes": "JwtBearer",
  "permissionApi": "http://permission-service:8080/api/check"
}
```

当 `permissionApi` 为空时，资源授权检查放行；如果需要按图层或图层组隔离，必须配置并保护该服务。

### 3.3 配置来源

文件模式：

```json
{
  "config": {
    "provider": "file",
    "address": "conf/zserver.json"
  }
}
```

`provider` 不是 `socodb` 时都会按文件模式处理。`address` 为空时默认使用 `conf/zserver.json`。

SocoDB 模式：

```json
{
  "config": {
    "provider": "socodb",
    "address": "https://soco.example.com/api/v1.0/tables/config/data",
    "appId": "replace-me",
    "appSecret": "replace-me"
  }
}
```

SocoDB 请求会使用 `AppId`、`Nonce`、`Timestamp` 和 HMAC-SHA1 `Sign` 请求头。`appSecret` 是 Base64 密钥。`address1` 是历史示例字段，当前实现不读取它。

### 3.4 OpenTelemetry 和日志

当 `OpenTelemetry.Endpoint` 非空时启用 ASP.NET Core、HttpClient、运行时指标和 Trace 的 OTLP gRPC 导出：

```json
{
  "OpenTelemetry": {
    "Endpoint": "http://otel-collector:4317",
    "ApiKey": "replace-me",
    "SamplerProbability": 0.1,
    "Namespace": "maps"
  }
}
```

`SamplerProbability` 范围为 0 到 1。日志优先读取 `conf/serilog.json` 的 `Serilog` 节；没有该节时写控制台和默认日志文件。

## 4. `zserver.json` 完整结构

`zserver.json` 的顶层字段：

| 字段 | 类型 | 说明 |
| --- | --- | --- |
| `sourceSecurity` | object | 文件根目录和远程端点白名单 |
| `connectionProfiles` | object | PostGIS 结构化连接档案 |
| `remoteEndpointProfiles` | object | 远程 WMTS HTTP 档案 |
| `sources` | object | 数据源定义 |
| `styleGroups` | object | 兼容旧配置的样式规则 |
| `styleSheets` | object | V2 样式表，按规则顺序组合 |
| `resourceGroups` | object | 资源组 |
| `layerGroups` | object | 图层组 |
| `layers` | object | 图层 |
| `gridSets` | object | 自定义网格配置入口；使用前必须在目标版本测试 |

下面是覆盖主要字段的 JSONC 参考模板。它包含占位路径和远程端点，不能在未替换占位值时直接作为生产配置使用。

```jsonc
{
  "sourceSecurity": {
    "allowedFileRoots": [
      "/app/data",
      "/app/shapes",
      "/app/sld"
    ],
    "allowedRemoteEndpoints": [
      "https://tiles.example.com/wmts",
      "https://tiles.example.com/base"
    ]
  },

  "connectionProfiles": {
    "postgis-main": {
      "provider": "postgis",
      "host": "postgis",
      "port": 5432,
      "database": "maps",
      "username": "zserver",
      "passwordSecretRef": "CITY_DB_PASSWORD",
      "connectionTimeout": 15,
      "commandTimeout": 30,
      "sslMode": "Prefer",
      "pooling": {
        "enabled": true,
        "minPoolSize": 0,
        "maxPoolSize": 30
      },
      "options": {}
    }
  },

  "remoteEndpointProfiles": {
    "basemap": {
      "baseUri": "https://tiles.example.com/wmts",
      "retryPolicy": {
        "maxAttempts": 1,
        "initialDelay": 0,
        "retryNotFound": false
      },
      "cachePolicy": {
        "enabled": false
      },
      "proxy": "",
      "headers": {}
    }
  },

  "sources": {
    "roads": {
      "provider": "postgis",
      "profile": "postgis-main",
      "name": "道路",
      "schema": "public",
      "tableOrView": "roads",
      "geometryColumn": "geom",
      "idColumn": "id",
      "properties": [
        "id",
        "name",
        "class"
      ],
      "sourceSrid": 4326
    },
    "boundaries": {
      "provider": "shapefile",
      "name": "行政区",
      "file": "/app/shapes/boundaries.shp",
      "format": "shapefile",
      "encoding": "UTF-8",
      "sourceSrid": 4326
    },
    "orthophoto": {
      "provider": "cog",
      "name": "正射影像",
      "file": "/app/data/orthophoto.tif",
      "format": "cog",
      "sourceSrid": 3857
    },
    "gdal-raster": {
      "provider": "gdal",
      "name": "GeoTIFF",
      "file": "/app/data/raster.tif",
      "format": "geotiff",
      "sourceSrid": 3857
    },
    "remote-basemap": {
      "provider": "wmts",
      "name": "远程底图",
      "endpointProfileId": "basemap",
      "protocol": "wmts",
      "layer": "basemap",
      "style": "default",
      "matrixSet": "EPSG3857",
      "format": "image/png",
      "sourceSrid": 3857
    },
    "legacy-remote": {
      "provider": "wmts",
      "url": "https://tiles.example.com/wmts?SERVICE=WMTS&REQUEST=GetTile&VERSION=1.0.0&LAYER=basemap&STYLE=default&TILEMATRIXSET=EPSG3857&FORMAT=image/png&TILEMATRIX={0}&TILEROW={1}&TILECOL={2}",
      "layer": "basemap",
      "style": "default",
      "matrixSet": "EPSG3857",
      "format": "image/png",
      "sourceSrid": 3857
    }
  },

  "styleGroups": {
    "roads-base": {
      "description": "道路面和边界",
      "minZoom": 100,
      "maxZoom": 1000000,
      "zoomUnit": "scale",
      "styles": [
        {
          "type": "fill",
          "color": "#d9e8f5",
          "opacity": 0.75,
          "antialias": true,
          "geometryApplicability": ["Polygon"]
        },
        {
          "type": "line",
          "color": "#3d6f99",
          "opacity": 1,
          "width": 1,
          "lineCap": "Round",
          "lineJoin": "Round",
          "dashArray": [4, 2],
          "dashOffset": 0,
          "blur": 0,
          "geometryApplicability": ["Line", "Polygon"]
        }
      ]
    },
    "roads-labels": {
      "styles": [
        {
          "type": "text",
          "label": "{{ feature[\"name\"]?.ToString() ?? \"\" }}",
          "color": "#202020",
          "opacity": 1,
          "font": ["Source Han Sans SC", "SimSun"],
          "size": 12,
          "align": "Center",
          "rotate": 0,
          "transform": "None",
          "offset": [0, 0],
          "backgroundColor": "#ffffff",
          "backgroundOpacity": 0.8,
          "outlineSize": 2,
          "geometryApplicability": ["Line", "Polygon"]
        }
      ]
    },
    "important-roads": {
      "filter": "{{ feature[\"class\"]?.ToString() == \"primary\" }}",
      "styles": [
        {
          "type": "line",
          "color": "{{ feature[\"class\"]?.ToString() == \"primary\" ? \"#d94841\" : \"#777777\" }}",
          "width": "{{ feature[\"class\"]?.ToString() == \"primary\" ? 3 : 1 }}",
          "opacity": 1
        }
      ]
    },
    "point-symbols": {
      "styles": [
        {
          "type": "symbol",
          "size": "{{ feature[\"importance\"] == null ? 12 : (int)feature[\"importance\"] }}",
          "uri": "file:///app/data/marker.png",
          "geometryApplicability": ["Point", "Collection"]
        }
      ]
    },
    "resource-fill": {
      "styles": [
        {
          "type": "fill",
          "resource": "shape://times",
          "color": "#808080",
          "opacity": 0.25
        }
      ]
    },
    "raster-default": {
      "styles": [
        {
          "type": "Raster",
          "opacity": 1,
          "hueRotate": 0,
          "brightnessMin": 0,
          "brightnessMax": 1,
          "saturation": 0,
          "contrast": 0
        }
      ]
    }
  },

  "styleSheets": {
    "roads-day": {
      "name": "道路日间",
      "description": "道路基础面、边界、标签",
      "rules": [
        "roads-base",
        "roads-labels"
      ]
    },
    "roads-highlight": {
      "name": "道路高亮",
      "rules": [
        "roads-base",
        "important-roads",
        "roads-labels"
      ]
    },
    "raster-day": {
      "name": "影像",
      "rules": [
        "raster-default"
      ]
    }
  },

  "resourceGroups": {
    "city": {
      "name": "city",
      "description": "城市数据",
      "authorizationResourceId": "city"
    }
  },

  "layerGroups": {
    "transport": {
      "name": "交通图层",
      "resourceGroup": "city",
      "authorizationResourceId": "transport",
      "layers": [
        "roads"
      ],
      "services": ["WMS", "WMTS"],
      "enabled": true,
      "visibleLimit": {
        "units": "scale",
        "min": 100,
        "max": 1000000
      }
    }
  },

  "layers": {
    "roads": {
      "name": "roads",
      "resourceGroup": "city",
      "authorizationResourceId": "roads",
      "source": "roads",
      "sourceWhere": "enabled = true AND class <> 'closed'",
      "fields": ["id", "name", "class", "enabled", "geom"],
      "maxFeatures": 100000,
      "orderBy": "id asc",
      "timeout": 30,
      "buffers": [
        {
          "minZoom": 100,
          "maxZoom": 1000000,
          "zoomUnit": "scale",
          "size": 32
        }
      ],
      "extent": [100, 20, 120, 40],
      "visibleLimit": {
        "units": "scale",
        "min": 100,
        "max": 1000000
      },
      "availableStyles": ["roads-day", "roads-highlight"],
      "defaultStyle": "roads-day",
      "services": ["WMS", "WMTS"],
      "enabled": true
    },
    "boundaries": {
      "resourceGroup": "city",
      "source": "boundaries",
      "availableStyles": ["roads-day"],
      "defaultStyle": "roads-day",
      "services": ["WMS"],
      "enabled": true
    },
    "orthophoto": {
      "resourceGroup": "city",
      "source": "orthophoto",
      "availableStyles": ["raster-day"],
      "defaultStyle": "raster-day",
      "services": ["WMS", "WMTS"],
      "enabled": true
    },
    "remote-basemap": {
      "resourceGroup": "city",
      "source": "remote-basemap",
      "styleGroups": [],
      "services": ["WMTS"],
      "enabled": true
    }
  }
}
```

### 4.1 JSON 字段大小写

配置字段使用 camelCase。当前解析器对部分旧数据源字段提供兼容别名，例如：

| 规范字段 | 兼容别名 |
| --- | --- |
| `profile` | `connectionProfileId` |
| `tableOrView` | `table` |
| `geometryColumn` | `geometry` |
| `idColumn` | `id` |
| `sourceSrid` | `srid` |
| `file` | `uri` |
| `url` | `uri` |

新配置建议只使用规范字段。

### 4.2 自定义 `gridSets`

V2 默认提供内置网格集，也可以通过 `gridSets` 覆盖或新增同名网格。字段如下：

| 字段 | 类型 | 说明 |
| --- | --- | --- |
| `SRID` | int | 必须是当前 ProjNET 支持的 SRID |
| `Extent` | number[4] | `[minX, maxX, minY, maxY]` |
| `AlignTopLeft` | bool | 是否按左上角对齐 |
| `Levels` | int? | 级别数量；设置后由工厂自动生成分辨率 |
| `PixelSize` | number? | 像素大小，未设置时使用默认值 |
| `MetersPerUnit` | number? | 每坐标单位对应的米数 |
| `TileSize` | int[1]/int[2]? | 一个数字表示正方形瓦片，两个数字表示宽高 |
| `YCoordinateFirst` | bool | Y 坐标方向设置 |
| `Resolutions` | number[] | 不设置 `Levels` 时使用的分辨率数组 |
| `ScaleDenominators` | number[] | 不设置 `Levels` 时使用的比例尺数组 |

示例：

```json
{
  "gridSets": {
    "CUSTOM_4326": {
      "SRID": 4326,
      "Extent": [-180, 180, -90, 90],
      "AlignTopLeft": true,
      "Levels": 10,
      "PixelSize": 0.00028,
      "MetersPerUnit": 111319.49079327358,
      "TileSize": [256, 256],
      "YCoordinateFirst": false
    },
    "CUSTOM_3857_EXPLICIT": {
      "SRID": 3857,
      "Extent": [-20037508.3427892, 20037508.3427892, -20037508.3427892, 20037508.3427892],
      "AlignTopLeft": true,
      "PixelSize": 0.00028,
      "MetersPerUnit": 1,
      "TileSize": [256],
      "YCoordinateFirst": false,
      "Resolutions": [156543.033928, 78271.516964, 39135.758482],
      "ScaleDenominators": [559082264.028, 279541132.014, 139770566.007]
    }
  }
}
```

`Levels` 与 `Resolutions`/`ScaleDenominators` 应选择一种生成方式。重复的自定义网格名称会拒绝候选；同名自定义网格会覆盖内置网格。

## 5. 数据源配置

### 5.1 PostGIS

推荐使用 `connectionProfiles`，密码通过环境变量解析：

```json
{
  "connectionProfiles": {
    "main-db": {
      "provider": "postgis",
      "host": "postgis",
      "port": 5432,
      "database": "maps",
      "username": "reader",
      "passwordSecretRef": "MAPS_DB_PASSWORD",
      "connectionTimeout": 15,
      "commandTimeout": 60,
      "sslMode": "Require",
      "pooling": {
        "enabled": true,
        "minPoolSize": 0,
        "maxPoolSize": 40
      }
    }
  },
  "sources": {
    "buildings": {
      "provider": "postgis",
      "profile": "main-db",
      "schema": "public",
      "tableOrView": "buildings",
      "geometryColumn": "geom",
      "idColumn": "id",
      "properties": ["id", "name", "height", "kind"],
      "sourceSrid": 4326
    }
  }
}
```

字段说明：

| 字段 | 必填 | 说明 |
| --- | --- | --- |
| `provider` | 是 | `postgis` 或 `postgresql` |
| `profile` | 与 `connectionString` 二选一 | 连接档案 ID |
| `connectionString` | 与 `profile` 二选一 | 旧配置兼容方式，不建议生产使用 |
| `name` | 否 | 数据源显示名称，默认使用 ID |
| `schema` | 否 | PostgreSQL schema |
| `tableOrView` | 是 | 表或视图；也可以写 `schema.table` |
| `geometryColumn` | 否 | 几何列，Provider 默认使用 `geom` |
| `idColumn` | 使用 `properties` 时必填 | 要素 ID 列 |
| `properties` | 否 | 读取字段白名单；不配置则读取默认字段集合 |
| `sourceSrid` | 推荐 | 数据源 SRID，必须大于 0 |
| `overlapOperator` | 否 | 空间相交判定算子，仅支持 `&&`（默认）或 `ST_Intersects`；旧图层字段 `sourceOverlapOperator` 会报错并提示迁移到这里 |

`connectionProfiles` 字段：

| 字段 | 说明 |
| --- | --- |
| `provider` | 当前只能是 `postgis` 或 `postgresql` |
| `host`、`port`、`database`、`username` | 数据库连接信息 |
| `passwordSecretRef` | 环境变量名称，不是密码本身 |
| `connectionTimeout` | 秒 |
| `commandTimeout` | 秒 |
| `sslMode` | `Disable`、`Allow`、`Prefer`、`Require`、`VerifyCA`、`VerifyFull` |
| `pooling.enabled` | 是否启用连接池 |
| `pooling.minPoolSize` | 最小连接数，不能小于 0 |
| `pooling.maxPoolSize` | 最大连接数，必须大于 0 且不小于最小值 |
| `options` | 首版拒绝 Provider 专属选项，保持为空对象 |

### 5.2 ShapeFile

```json
{
  "sources": {
    "districts": {
      "provider": "shapefile",
      "name": "行政区",
      "file": "/app/shapes/districts.shp",
      "format": "shapefile",
      "encoding": "UTF-8",
      "sourceSrid": 4326
    }
  }
}
```

必须同时存在并且位于允许根目录下：

```text
districts.shp
districts.dbf
districts.shx
districts.prj
```

ShapeFile Provider 首版不支持请求过滤、字段投影和排序。图层可以设置 `maxFeatures` 和 `timeout`，但 `fields`、`orderBy` 和 `Z_FILTER` 不应用于 ShapeFile。

### 5.3 COG GeoTIFF

```json
{
  "sources": {
    "satellite": {
      "provider": "cog",
      "name": "卫星影像",
      "file": "/app/data/satellite.tif",
      "format": "cog",
      "sourceSrid": 3857
    }
  }
}
```

COG 必须是 `.tif` 或 `.tiff`，并且能够被当前 TIFF 解析器读取。它作为 Tile 数据源读取内部矩阵；图层通常使用 `Raster` 样式或无样式影像直通配置。

### 5.4 GDAL GeoTIFF

> **默认宿主装配说明**：当前 `ZMap.Source.GDAL` 使用仅提供 Linux x64 原生运行时的 GDAL 包，因此未包含在默认 `SourceProviderFactory` 中。需要在部署中使用 GDAL 时，请显式引用 `ZMap.Source.GDAL` 项目，并通过自定义 `ISourceProviderFactory` 注册 `GdalSourceProvider`；配置文件语法与本节示例保持一致。


```json
{
  "sources": {
    "gdal-raster": {
      "provider": "gdal",
      "name": "GDAL 影像",
      "file": "/app/data/raster.tif",
      "format": "geotiff",
      "sourceSrid": 3857
    }
  }
}
```

GDAL 首版只接受本地 `.tif`/`.tiff`，`format` 可以是 `gdal`、`geotiff`、`tif` 或 `tiff`。`.prj`、`.aux.xml`、`.ovr`、`.msk` 等关联文件也必须符合文件白名单。

GDAL 读取首版不支持通过配置选择波段或重采样算法：

```json
{
  "bands": [1, 2, 3],
  "resampling": "bilinear"
}
```

上面的请求或配置字段会被拒绝。

### 5.5 远程 WMTS

推荐使用端点档案：

```json
{
  "sourceSecurity": {
    "allowedRemoteEndpoints": [
      "https://tiles.example.com/wmts"
    ]
  },
  "remoteEndpointProfiles": {
    "remote-wmts": {
      "baseUri": "https://tiles.example.com/wmts",
      "connectTimeout": 10,
      "requestTimeout": 30,
      "maxConnectionsPerServer": 16,
      "retryPolicy": {
        "maxAttempts": 2,
        "initialDelay": 200,
        "retryNotFound": false
      },
      "cachePolicy": {
        "enabled": true,
        "ttl": 300
      },
      "headers": {
        "User-Agent": "ZServer/2"
      }
    }
  },
  "sources": {
    "remote": {
      "provider": "wmts",
      "endpointProfileId": "remote-wmts",
      "protocol": "wmts",
      "layer": "basemap",
      "style": "default",
      "matrixSet": "EPSG3857",
      "format": "image/png",
      "sourceSrid": 3857
    }
  }
}
```

远程端点档案字段：

| 字段 | 说明 |
| --- | --- |
| `baseUri` | 必须是绝对 HTTP/HTTPS 地址 |
| `authentication.scheme` | 认证方案名称 |
| `authentication.secretRef` | 密钥引用；具体 Header 生成方式由部署扩展提供 |
| `connectTimeout`、`requestTimeout` | 秒 |
| `maxConnectionsPerServer` | 每个服务器的最大连接数 |
| `retryPolicy.maxAttempts` | 至少为 1 |
| `retryPolicy.initialDelay` | 毫秒 |
| `retryPolicy.retryNotFound` | 是否对 404 重试 |
| `cachePolicy.enabled` | 是否缓存远端数据 |
| `cachePolicy.ttl` | 秒 |
| `proxy` | 代理配置字符串 |
| `headers` | 固定请求头 |

首版远程数据源只支持 WMTS。WMS 和 XYZ 协议值会被候选校验拒绝。远程 WMTS 能力文档必须能够验证图层、样式、格式、矩阵集、矩阵原点和瓦片大小。

虽然 `remoteEndpointProfiles` 模型保留了认证、代理、超时、重试、缓存和固定请求头字段，但首版 WMTS Provider 只接受默认值：不能配置认证、非空 Header、代理、连接/请求超时、重试次数、404 重试或远程响应缓存。填写这些非默认值会在候选阶段拒绝，避免配置被静默忽略。

### 5.6 `sourceSecurity`

```json
{
  "sourceSecurity": {
    "allowedFileRoots": [
      "/app/data",
      "/app/shapes",
      "/app/sld"
    ],
    "allowedRemoteEndpoints": [
      "https://tiles.example.com/wmts",
      "https://tiles.example.com/base/"
    ]
  }
}
```

规则：

- `allowedFileRoots` 必须是绝对路径，至少配置一个。
- 文件根目录、祖先目录和数据文件不能使用不受信的符号链接。
- ShapeFile 的 `.shp`、`.dbf`、`.shx`、`.prj` 必须一起位于允许范围内。
- 未配置 `allowedRemoteEndpoints` 时，显式 V2 配置默认拒绝全部远程 WMTS。
- 端点按 scheme、主机、端口和路径前缀匹配。
- URL 中不能包含用户名和密码。
- `sourceSecurity` 出现多次时使用最后一个对象，生产配置只保留一个。

## 6. 样式系统

### 6.1 样式组织

旧配置直接使用 `styleGroups`：

```json
{
  "styleGroups": {
    "roads": {
      "styles": [
        {"type": "line", "color": "#666666", "width": 2}
      ]
    }
  },
  "layers": {
    "roads": {
      "source": "roads",
      "styleGroups": ["roads"]
    }
  }
}
```

V2 会把图层的 `styleGroups` 顺序转换为一个默认 StyleSheet。需要让调用方选择多个样式时，使用：

```json
{
  "styleSheets": {
    "day": {
      "name": "日间",
      "rules": ["roads-base", "roads-label"]
    },
    "night": {
      "name": "夜间",
      "rules": ["roads-night", "roads-label"]
    }
  },
  "layers": {
    "roads": {
      "source": "roads",
      "availableStyles": ["day", "night"],
      "defaultStyle": "day"
    }
  }
}
```

`availableStyles` 必须非空，`defaultStyle` 必须属于 `availableStyles`。使用 `availableStyles` 时不能同时设置非空 `styleGroups`。

### 6.2 所有样式共用字段

以下字段可以出现在规则级或符号器级：

| 字段 | 类型 | 说明 |
| --- | --- | --- |
| `type` | string | `fill`、`line`、`text`、`symbol`、`Raster` |
| `filter` | bool/string | `true`、`false` 或 `{{ C#表达式 }}` |
| `minZoom` | number | 最小可见边界，半开范围 |
| `maxZoom` | number | 最大可见边界，半开范围 |
| `zoomUnit` | string | `scale` 或 `matrix`；旧样式默认 `scale` |
| `geometryApplicability` | string/array | `Point`、`Line`、`Polygon`、`Collection`，可组合 |

例如：

```json
{
  "type": "line",
  "filter": "{{ feature[\"class\"]?.ToString() == \"primary\" }}",
  "minZoom": 100,
  "maxZoom": 500000,
  "zoomUnit": "scale",
  "geometryApplicability": ["Line", "Polygon"],
  "color": "#c0392b",
  "width": 3
}
```

### 6.3 Fill 面填充

可配置字段：

| 字段 | 类型 | 说明 |
| --- | --- | --- |
| `color` | string | 填充颜色，按标准 RGBA 规则解析：`#RGB`、`#RGBA`、`#RRGGBB`、`#RRGGBBAA` 或常用颜色名；颜色 alpha 与 `opacity` 相乘 |
| `opacity` | number | 0 到 1 |
| `antialias` | bool | 是否抗锯齿，默认 true |
| `translate` | number[2] | 当前后端不支持非零平移 |
| `translateAnchor` | string | 平移锚点；当前仅保存兼容字段 |
| `resource` | absolute URI | `file:///...` 图片或 `shape://times` 资源 |
| `pattern` | string | Sprite 纹理入口，首版渲染后端不支持实际 Sprite 绘制 |

普通面填充：

```json
{
  "type": "fill",
  "color": "#66aaff",
  "opacity": 0.6,
  "antialias": true
}
```

文件纹理填充：

```json
{
  "type": "fill",
  "resource": "file:///app/data/water.png",
  "color": "#ffffff",
  "opacity": 0.8
}
```

交叉线填充：

```json
{
  "type": "fill",
  "resource": "shape://times",
  "color": "#555555",
  "opacity": 0.25
}
```

`resource` 使用本地文件时必须通过 `sourceSecurity.allowedFileRoots`。非法颜色、超出范围的透明度或不存在的文件会在候选阶段拒绝。

### 6.4 Line 线

| 字段 | 类型 | 说明 |
| --- | --- | --- |
| `color` | string | 线颜色 |
| `opacity` | number | 0 到 1 |
| `width` | number | 非负线宽 |
| `dashArray` | number[] | 必须是偶数个正数 |
| `dashOffset` | number | 虚线偏移 |
| `lineCap` | string | Skia 支持的线帽，例如 `Butt`、`Round`、`Square` |
| `lineJoin` | string | Skia 支持的连接，例如 `Miter`、`Round`、`Bevel` |
| `blur` | number | 模糊半径 |
| `translate` | number[] | 非零平移不支持 |
| `translateAnchor` | string | 兼容字段 |
| `gapWidth` | number | 非零值不支持 |
| `offset` | number | 非零值不支持 |
| `gradient` | number | 非零值不支持 |
| `pattern` | string | 常量纹理不支持 |

```json
{
  "type": "line",
  "color": "#4d4d4d",
  "opacity": 0.9,
  "width": 2,
  "lineCap": "Round",
  "lineJoin": "Round",
  "dashArray": [8, 4],
  "dashOffset": 0,
  "blur": 0
}
```

### 6.5 Text 文字

| 字段 | 类型 | 说明 |
| --- | --- | --- |
| `label` | string | 标签表达式；也兼容旧字段 `property` |
| `property` | string | 与 `label` 二选一，表示标签表达式 |
| `font` | string[] | 字体候选列表，当前使用第一个可用字体 |
| `size` | number | 正数，默认 14 |
| `color` | string | 文字颜色 |
| `opacity` | number | 文字透明度 |
| `align` | string | `Left`、`Center`、`Right` |
| `rotate` | number | 当前以 Skia 字体 SkewX 处理 |
| `transform` | string | `None`、`Lowercase`、`Uppercase` |
| `offset` | number[2] | 像素偏移 |
| `backgroundColor` | string | 文字背景/描边颜色 |
| `backgroundOpacity` | number | 背景透明度 |
| `outlineSize` | number | 背景描边大小 |
| `translate` | number[] | 非零平移不支持 |
| `radius` | number | 非零值不支持 |
| `radiusColor` | string | 非空值不支持 |
| `radiusOpacity` | number | 非空值不支持 |
| `weight` | string | 非空值不支持 |
| `style` | string | 非空值不支持 |

```json
{
  "type": "text",
  "label": "{{ feature[\"name\"]?.ToString() ?? \"未命名\" }}",
  "font": ["Source Han Sans SC", "SimSun"],
  "size": 14,
  "color": "#222222",
  "opacity": 1,
  "align": "Center",
  "transform": "None",
  "offset": [0, -4],
  "backgroundColor": "#ffffff",
  "backgroundOpacity": 0.75,
  "outlineSize": 2
}
```

### 6.6 Symbol 点符号

| 字段 | 类型 | 说明 |
| --- | --- | --- |
| `size` | number | 正数，默认 14 |
| `uri` | absolute URI | 当前只支持 `file:///...` 图片 |
| `opacity` | number | 符号透明度 |
| `rotation` | number | 当前非零旋转不支持 |

```json
{
  "type": "symbol",
  "size": 18,
  "uri": "file:///app/data/marker.png",
  "opacity": 1,
  "geometryApplicability": ["Point"]
}
```

图片路径必须位于 `allowedFileRoots`。没有 `uri` 时使用默认白色方块图片。

### 6.7 Raster 栅格

```json
{
  "type": "Raster",
  "opacity": 0.9,
  "hueRotate": 0,
  "brightnessMin": 0,
  "brightnessMax": 1,
  "saturation": 0,
  "contrast": 0
}
```

当前首版 Skia 后端只接受中性值：

| 字段 | 可用值 |
| --- | --- |
| `opacity` | 0 到 1 |
| `hueRotate` | 0 |
| `brightnessMin` | 0 |
| `brightnessMax` | 1 |
| `saturation` | 0 |
| `contrast` | 0 |

非中性色彩调整会在渲染时报告不支持。

### 6.8 Sprite 样式

`spriteFill` 和 `spriteLine` 保留了旧 JSON 解析入口，但当前首版渲染器明确拒绝 Sprite 样式。不要把它们用于生产配置。`fill.pattern` 生成的 Sprite 规则也有同样限制。

它们的配置字段分别是：

```json
{
  "type": "spriteFill",
  "opacity": 0.5,
  "color": "#ffffff",
  "translate": [0, 0],
  "translateAnchor": "Map",
  "pattern": "file:///app/data/pattern.png",
  "uri": "file:///app/data/pattern.png"
}
```

```json
{
  "type": "spriteLine",
  "opacity": 1,
  "width": 2,
  "color": "#ffffff",
  "dashArray": [4, 2],
  "dashOffset": 0,
  "lineJoin": "Round",
  "lineCap": "Round",
  "translate": [0, 0],
  "translateAnchor": "Map",
  "gapWidth": 0,
  "offset": 0,
  "blur": 0,
  "gradient": 0,
  "pattern": "file:///app/data/pattern.png",
  "uri": "file:///app/data/pattern.png"
}
```

这些字段用于说明旧配置映射，当前渲染器仍会返回不支持错误。

## 7. 动态脚本

ZServer 没有独立的 `scripts` 顶层配置。动态脚本嵌在样式属性或 `filter` 中，格式是完整字符串包裹的双大括号：

```text
{{ C#表达式 }}
```

普通 JSON 值会被当作常量；只有字符串整体符合 `{{...}}` 才会编译为 C# 表达式。

脚本编译为带返回值的表达式，常用上下文：

| 变量 | 类型 | 说明 |
| --- | --- | --- |
| `feature` | `ZMap.Feature` | 当前空间要素 |
| `context` | `ExpressionContext` | 当前表达式上下文 |
| `context.Feature` | `Feature` | 当前要素 |
| `context.Zoom` | `double?` | 当前矩阵级别或缩放值 |
| `context.Scale` | `double?` | 当前比例尺 |

要素属性通过索引器读取：

```json
{
  "type": "text",
  "label": "{{ feature[\"name\"]?.ToString() ?? \"\" }}"
}
```

数值表达式：

```json
{
  "type": "line",
  "width": "{{ feature[\"class\"]?.ToString() == \"motorway\" ? 4 : 1 }}",
  "opacity": "{{ context.Scale.HasValue && context.Scale.Value < 50000 ? 1.0f : 0.6f }}"
}
```

布尔过滤：

```json
{
  "type": "fill",
  "filter": "{{ feature[\"status\"]?.ToString() == \"active\" }}",
  "color": "#66aaff"
}
```

数组表达式：

```json
{
  "type": "line",
  "dashArray": "{{ feature[\"important\"]?.ToString() == \"true\" ? new float[] { 8, 2 } : new float[] { 2, 2 } }}"
}
```

注意：

- 表达式结果必须能转换为属性声明的类型。
- 字段不存在时通常得到 `null`；对可能为空的属性使用 `?.` 和 `??`。
- 表达式异常不会把原始脚本和字段值返回给 HTTP 客户端，会被转换为样式求值错误。
- 动态脚本在候选加载或首次求值时编译；脚本编译失败会阻止配置发布或使请求失败。
- 不要在表达式中执行文件、网络、数据库或进程操作。表达式适合做属性计算和样式选择。
- `feature.GetAttributes()` 可以读取属性字典，但建议使用 `feature["field"]`。

## 8. 过滤

ZServer 有三种过滤层级，不要混用。

### 8.1 样式规则过滤

样式组或符号器的 `filter` 是 C# 布尔表达式：

```json
{
  "styleGroups": {
    "highway-highlight": {
      "filter": "{{ feature[\"class\"]?.ToString() == \"motorway\" }}",
      "styles": [
        {
          "type": "line",
          "color": "#ff0000",
          "width": 4
        }
      ]
    }
  }
}
```

规则过滤返回 `false` 时整条规则不绘制。符号器过滤只影响该符号器。

### 8.2 图层固定过滤

图层的 `sourceWhere` 是服务端固定过滤，只支持 PostGIS，语法是由 `AND` 连接的简单参数化比较：

```json
{
  "layers": {
    "roads": {
      "source": "roads",
      "sourceWhere": "enabled = true AND class <> 'closed'"
    }
  }
}
```

支持的比较符号：

```text
=  <>  !=  <  <=  >  >=
```

值支持：

```text
'字符串'
123
12.5
true
false
```

示例：

```text
status = 'published' AND level >= 2 AND visible = true
```

不支持：

```text
name LIKE 'A%'
id IN (1, 2, 3)
status = 'a' OR status = 'b'
ST_Intersects(...)
```

不要把用户输入拼入 `sourceWhere`。配置发布时会检查字段是否存在且可读取，查询时以参数形式执行。

### 8.3 请求过滤 `Z_FILTER`

PostGIS 请求过滤使用 JSON 对象，不是 SQL 字符串：

```json
{
  "field": "class",
  "operator": "Equal",
  "value": "primary"
}
```

支持的操作符：

| 操作符 | 示例 | 说明 |
| --- | --- | --- |
| `Equal`、`Equals`、`Eq` | `{"field":"level","operator":"Equal","value":2}` | 等于 |
| `NotEqual` | `...` | 不等于 |
| `GreaterThan` | `...` | 大于 |
| `GreaterThanOrEqual` | `...` | 大于等于 |
| `LessThan` | `...` | 小于 |
| `LessThanOrEqual` | `...` | 小于等于 |
| `Contains` | `{"field":"name","operator":"Contains","value":"湖"}` | 字符串包含 |
| `Any` | `{"field":"class","operator":"Any","value":["primary","secondary"]}` | IN |
| `NotAny` | `...` | NOT IN |
| `Range` | `{"field":"height","operator":"Range","value":[10,20]}` | `>= 10 AND < 20` |

复合条件：

```json
{
  "logic": "and",
  "filters": [
    {
      "field": "class",
      "operator": "Any",
      "value": ["primary", "secondary"]
    },
    {
      "logic": "or",
      "filters": [
        {
          "field": "status",
          "operator": "Equal",
          "value": "active"
        },
        {
          "field": "status",
          "operator": "Equal",
          "value": "planned"
        }
      ]
    }
  ]
}
```

限制：

- 最大递归深度为 16。
- 参数数量最多为 256。
- 字段名必须是安全标识符，且必须是数据源发现到的可读字段。
- 图层设置 `fields` 后，请求过滤只能使用该字段白名单中的字段。
- 过滤由 Provider 参数化编译，不能写 SQL 片段。
- ShapeFile 首版不支持请求过滤。

URL 编码示例：

```bash
FILTER='{"field":"class","operator":"Equal","value":"primary"}'
curl --get "http://localhost:8200/wms" \
  --data-urlencode "request=GetMap" \
  --data-urlencode "layers=roads" \
  --data-urlencode "styles=roads-day" \
  --data-urlencode "srs=EPSG:4326" \
  --data-urlencode "bbox=100,20,120,40" \
  --data-urlencode "width=1024" \
  --data-urlencode "height=768" \
  --data-urlencode "format=image/png" \
  --data-urlencode "Z_FILTER=${FILTER}"
```

WMS 多图层请求按图层顺序传递过滤器；WMTS/XYZ 多图层请求使用分号分隔每个图层的 JSON 过滤器：

```text
Z_FILTER={"field":"class","operator":"Equal","value":"primary"};{"field":"status","operator":"Equal","value":"active"}
```

## 9. 图层、图层组和可见范围

### 9.1 图层字段

| 字段 | 说明 |
| --- | --- |
| `name` | 必须与配置键相同；图层名称全局唯一 |
| `resourceGroup` | 资源组 ID；未指定时使用默认组 |
| `authorizationResourceId` / `authorizationId` | 资源级授权 ID |
| `source` | `sources` 中的数据源 ID |
| `sourceWhere` | PostGIS 固定过滤 |
| `fields` | 字段读取白名单 |
| `maxFeatures` | 单次读取最大要素数，必须大于 0 |
| `orderBy` | 受控字段列表和 `asc`/`desc`，例如 `id asc,name desc` |
| `timeout` | Reader 查询超时，秒 |
| `buffers` | 按可见范围配置的像素缓冲 |
| `extent` | `[minX, minY, maxX, maxY]` |
| `visibleLimit` | `{ "units": "scale" 或 "matrix", "min": ..., "max": ... }` |
| `availableStyles` | 发布的 StyleSheet ID 列表 |
| `defaultStyle` | 默认 StyleSheet ID |
| `services` | `WMS`、`WMTS`、`XYZ` 白名单；空数组或省略表示不限制 |
| `enabled` | 是否发布，默认 true |

图层的 `filter` 和 `definitionFilter` 不允许写在图层配置中。请求过滤使用 `Z_FILTER`；固定数据过滤使用 `sourceWhere`。

缓冲示例：

```json
{
  "buffers": [
    {
      "minZoom": 100,
      "maxZoom": 100000,
      "zoomUnit": "scale",
      "size": 32
    },
    {
      "minZoom": 0,
      "maxZoom": 20,
      "zoomUnit": "matrix",
      "size": 8
    }
  ]
}
```

规则按配置顺序匹配，第一个匹配的缓冲规则生效。范围边界必须是非负数，`min` 必须小于 `max`。

### 9.2 图层组字段

```json
{
  "layerGroups": {
    "transport": {
      "name": "交通",
      "resourceGroup": "city",
      "authorizationResourceId": "transport",
      "layers": ["roads", "railways"],
      "services": ["WMS", "WMTS"],
      "enabled": true,
      "visibleLimit": {
        "units": "scale",
        "min": 100,
        "max": 1000000
      }
    }
  }
}
```

图层组 `layers` 至少包含一个成员。成员可以使用裸图层名，也可以使用 `resourceGroup:layer` 限定引用。图层组成员缺失、资源组不匹配或授权失败时，候选或请求会失败，不会静默跳过。

### 9.3 服务白名单

```json
{
  "layers": {
    "roads": {
      "services": ["WMS"]
    }
  },
  "layerGroups": {
    "transport": {
      "services": ["WMS", "WMTS"]
    }
  }
}
```

`services` 省略或设置为 `[]` 表示不限制。设置非空数组后，只发布列出的服务。WMTS 和 XYZ 使用同一个瓦片服务选择能力。

## 10. API 使用

### 10.1 能力文档

```bash
curl -H "Authorization: Bearer ${ZSERVER_TOKEN}" \
  "http://localhost:8200/wms?request=GetCapabilities"

curl -H "Authorization: Bearer ${ZSERVER_TOKEN}" \
  "http://localhost:8200/wmts?request=GetCapabilities"
```

WMS 首版输出 1.1.1，WMTS 首版输出 1.0.0。能力文档只包含已启用、服务允许、样式可用、数据源能力匹配且当前调用者有权访问的对象。

### 10.2 WMS GetMap

```bash
curl --get "http://localhost:8200/wms" \
  --data-urlencode "request=GetMap" \
  --data-urlencode "layers=roads" \
  --data-urlencode "styles=roads-day" \
  --data-urlencode "srs=EPSG:4326" \
  --data-urlencode "bbox=100,20,120,40" \
  --data-urlencode "width=1024" \
  --data-urlencode "height=768" \
  --data-urlencode "format=image/png" \
  --data-urlencode "transparent=true" \
  --data-urlencode "INFO_FORMAT=application/json"
```

支持的图片格式：

```text
image/png
image/jpeg
image/webp
```

别名 `image/jpg`、`image/png8` 和指定 8bit/24bit PNG 模式会归一化为标准媒体类型。未知格式和未知参数返回 `InvalidFormat`。JPEG 不能与 `TRANSPARENT=true` 一起使用。

### 10.3 WMS GetFeatureInfo

```bash
curl --get "http://localhost:8200/wms" \
  --data-urlencode "request=GetFeatureInfo" \
  --data-urlencode "layers=roads" \
  --data-urlencode "styles=roads-day" \
  --data-urlencode "srs=EPSG:4326" \
  --data-urlencode "bbox=100,20,120,40" \
  --data-urlencode "width=1024" \
  --data-urlencode "height=768" \
  --data-urlencode "x=512" \
  --data-urlencode "y=384" \
  --data-urlencode "featureCount=10" \
  --data-urlencode "INFO_FORMAT=application/json"
```

首版支持 `application/json` 和 GeoJSON 形式的要素信息。`styles` 和 `Z_FILTER` 会参与同一图层选择。

### 10.4 WMTS GetTile

```bash
curl -o tile.png \
  "http://localhost:8200/wmts?request=GetTile&layer=roads&style=roads-day&format=image/png&tileMatrixSet=EPSG:4326&tileMatrix=0&tileRow=0&tileCol=0"
```

WMTS 参数：

| 参数 | 说明 |
| --- | --- |
| `layer` | 图层或图层组名称 |
| `style` | 样式 ID |
| `format` | `image/png`、`image/jpeg` 或 `image/webp` |
| `tileMatrixSet` | 网格集名称 |
| `tileMatrix` | 矩阵名称 |
| `tileRow`、`tileCol` | 行列号 |
| `Z_FILTER` | 受控 JSON 过滤 |
| `bordered` | 是否绘制调试边框 |

### 10.5 XYZ

```bash
curl -o tile.png \
  "http://localhost:8200/xyz/roads?z=5&x=10&y=12&format=image/png&tileMatrixSet=3857&style=roads-day"
```

XYZ 默认使用 `EPSG:3857`，`tileMatrixSet` 只需填写 `3857` 或其他已发布网格集后缀。

### 10.6 CRS 工具

```bash
curl -X POST \
  -H "Content-Type: text/plain" \
  --data 'GEOGCS["WGS 84",DATUM["WGS_1984"]]' \
  "http://localhost:8200/api/v1.0/tools/crs_authority"
```

## 11. 错误码和排查

| 错误码 | 说明 | 常见原因 |
| --- | --- | --- |
| `LayerNotDefined` | 目标不可请求 | 图层不存在、未启用、服务白名单不允许、无权限或图层组成员不可用 |
| `StyleNotDefined` | 样式未发布 | `style` 不在图层 `availableStyles` 中 |
| `InvalidFormat` | 输出格式不支持 | 格式不是后端能力允许的类型，或 JPEG 请求透明 |
| `FilterDefinedError` | 过滤器无效 | JSON 错误、字段不存在、操作符不支持、ShapeFile 使用了过滤 |
| `InvalidCRS` | 坐标系不支持 | 请求 SRID 与数据源/网格集不匹配 |
| `TileMatrixSetNotDefined` | 网格集不存在 | `tileMatrixSet` 拼写错误或数据源没有该网格 |
| `TileMatrixNotDefined` | 矩阵不存在 | `tileMatrix` 不在能力文档中 |
| `TileOutOfRange` | 行列越界 | `tileRow` 或 `tileCol` 超出矩阵大小 |
| `InternalError` | 服务内部错误 | 数据源、渲染器、超时或原生库异常 |

常见排查顺序：

1. 查看 `/healthz` 和 `/readyz`。
2. 查看启动日志中的第一个 `ModelValidationException`。
3. 确认 `sources` 的 Provider、文件路径、数据库表和 SRID。
4. 确认 `sourceSecurity` 白名单和容器挂载路径。
5. 获取 WMS/WMTS GetCapabilities，确认图层和样式是否被发布。
6. 用默认样式、PNG、最小范围请求验证，再逐项增加动态脚本和过滤。
7. 确认外部 PostGIS、GDAL、WMTS 和权限服务的网络连通性。

## 12. 配置刷新、缓存和磁盘

文件配置会由后台服务周期性读取。修改 `conf/zserver.json` 或 SLD 后，下一次配置指纹变化会构建新快照。活动请求继续持有旧快照，新请求使用新快照。

刷新不会覆盖当前有效版本的条件：

- JSON 语法错误；
- 数据源发现失败；
- 文件不在白名单；
- 样式类型或常量非法；
- 图层、样式、资源组或 SLD 引用不存在；
- 远程 WMTS 能力文档与配置不一致；
- 固定过滤字段不存在或语法不支持。

V2 瓦片缓存目录使用快照版本隔离：

```text
cache/wmts/versions/<instance>/<snapshot-version>/
```

- API 的 WMTS/XYZ 入口先按当前快照检查本地缓存，命中前执行与 Grain 相同的格式、矩阵、图层选择和授权检查；命中后直接返回文件，不进入 Orleans。未命中时仍走 Grain，成功响应会回填 API 本地缓存。
- 升级或配置刷新后，旧版本缓存不会被新快照直接复用。旧快照最后一个请求释放后，系统会尝试回收对应目录。
- 本地 ShapeFile、COG 和 GDAL 文件直接读取原路径，不建立私有副本；文件变化立即影响活动快照读取，后续刷新发布会生成新快照。ShapeFile `.sidx` 和 COG 瓦片缓存按原文件路径复用，COG 缓存身份包含文件大小和修改时间摘要。
- PostGIS 发现元数据只针对配置中声明的数据源，并在进程内跨快照缓存 30 分钟；未变化的数据源刷新时不会重复连库，新增或定义变更的数据源才会发现。
- Pattern/Marker 图片使用进程级全局缓存（128 项、空闲 30 分钟过期），访问前仍按当前 `sourceSecurity` 校验路径。

## 13. 不支持或容易误配的字段

以下字段不能作为 V2 首版的可用配置：

| 字段/功能 | 处理 |
| --- | --- |
| `layers.filter` | 候选拒绝；请求过滤使用 `Z_FILTER` |
| `layers.definitionFilter` | 候选拒绝；固定过滤使用 `sourceWhere` |
| `layers.sourceOverlapOperator` | 候选拒绝并提示迁移到 `sources.<id>.overlapOperator`（`&&` 或 `ST_Intersects`） |
| `remote source protocol = wms` | 首版拒绝，只支持 WMTS |
| GDAL `bands` / `resampling` | 首版不支持 |
| ShapeFile 请求过滤、字段投影、排序 | 首版不支持 |
| 非零 `translate`、`gapWidth`、`offset`、`gradient` | 渲染器拒绝 |
| `spriteFill`、`spriteLine` | 首版渲染器拒绝 |
| Raster 非中性颜色调整 | 首版渲染器拒绝 |
| Text 非空 `weight`、`style`、`radius` | 首版渲染器拒绝 |
| `connectionProfiles.*.options` | 首版拒绝 Provider 专属连接选项 |
| 递归图层组、多 Source 图层、MVT | 当前版本未实现 |

## 14. 生产部署检查清单

- [ ] 镜像、配置、SLD、字体、数据文件和缓存使用独立版本目录。
- [ ] `conf/appsettings.json` 不包含真实密码和长期 Token。
- [ ] 数据库密码使用 `passwordSecretRef` 和容器环境变量。
- [ ] `sourceSecurity.allowedFileRoots` 是绝对路径，且只包含受信目录。
- [ ] 所有远程 WMTS 都在 `allowedRemoteEndpoints` 中。
- [ ] API、Silo 和 `ZServer.Interfaces` 使用同一个版本。
- [ ] Orleans gateway 和 silo 端口未对公网开放。
- [ ] 反向代理已删除客户端自带的 `X-Userinfo`。
- [ ] `EnableAuthorization` 和 `PermissionApi` 符合实际权限要求。
- [ ] `/healthz` 返回 200，`/readyz` 返回就绪。
- [ ] WMS/WMTS GetCapabilities 中包含预期图层和样式。
- [ ] 代表性 WMS、GetFeatureInfo、WMTS 和 XYZ 请求通过。
- [ ] 允许身份和拒绝身份都已验证。
- [ ] PostGIS、GDAL 原生库、远程 WMTS 和跨平台文件锁已在目标环境验证。
- [ ] 已备份旧二进制、旧配置、SLD、部署脚本和旧缓存。

