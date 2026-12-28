# ZServer.API - Web API Host

## OVERVIEW
ASP.NET Core host exposing OGC WMS/WMTS and XYZ over HTTP. Controllers are thin parameter binders; WMS handlers delegate to the application-layer `IMapRequestExecutor`, while WMTS/XYZ route through `TileDispatcher`: it checks the API-local versioned cache after the same authorization/selection checks, falls back to Orleans grains on miss, and writes successful Grain responses back into the API-local cache.

## STRUCTURE
```
ZServer.API/
├── Program.cs                   # Minimal hosting, auth, CORS, health checks, Orleans, Serilog
├── Controllers/
│   ├── WMSController.cs         # /wms → WmsRequestHandler
│   ├── WMTSController.cs        # /wmts → WmtsRequestHandler
│   ├── XyzController.cs         # /xyz tile endpoint → TileDispatcher
│   └── ToolControler.cs         # Utility endpoints
├── Execution/                   # IMapRequestExecutor + Local/Orleans WMS executors
├── Handlers/                    # Wms/WmtsRequestHandler, TileDispatcher, strong HTTP request envelopes
├── Middlewares/                 # Health checks and HTTP context/trace helpers
├── Filters/                     # GlobalExceptionFilter
├── Authentication/              # JWT + token authentication handlers
├── Permission/                  # HTTP caller identity adapter
└── conf/                        # appsettings.json, serilog.json, zserver.json
```

## WHERE TO LOOK
| Task | Location | Notes |
|------|----------|-------|
| Add API endpoint | `Controllers/` | Bind HTTP parameters; delegate to a handler/service |
| Change WMS dispatch mode | `Execution/` + `Program.cs` | Composition root selects `LocalMapRequestExecutor` or `OrleansMapRequestExecutor` from `WmsCluster`; `WmsRequestHandler` only converts HTTP and writes responses |
| Change WMTS/XYZ dispatch | `Handlers/TileDispatcher.cs` | API-local cache shortcut after local authorization; cache miss and non-hit outcomes call Orleans grains |
| Add middleware | `Middlewares/` | Register in `Program.cs` |
| Change authorization | `Authentication/` + `Permission/` | Scope policies and caller identity adapters |
| Change host composition | `../ZServer.Hosting/` | Shared runtime/Provider/Renderer registration |
| Change health checks | `Middleware/ConfigurationHealthCheck.cs` + `Program.cs` | `/healthz` configuration readiness |

## INTERNAL PATTERNS
- **WMS request flow**: Controller → `WmsRequestHandler` → `IMapRequestExecutor` → either `LocalMapRequestExecutor` → `RuntimeWmsRenderService`/`RuntimeWmsFeatureInfoService`, or `OrleansMapRequestExecutor` → `IWMSGrain` → runtime services → `ZServerResponse`. The deployment mode is selected in `Program.cs`, not inside the handler.
- **WMTS/XYZ request flow**: Controllers convert parameters to `WmtsGetTileRequest`; WMTS and XYZ both call `TileDispatcher`. It first calls `RuntimeWmtsRenderService.TryGetCachedTileAsync`, which validates format/matrix/targets and performs the same authorization selection as the Grain path before reading the current snapshot's versioned local cache. On a hit it streams the file directly without Orleans; on miss/error it falls through to `IWMTSGrain`. A successful Grain tile response is written back to the API-local cache when the snapshot has not changed.
- **Tile capabilities**: `TileDispatcher` round-robins capability requests across `capabilities:{shard}` grain keys and dispatches them to `IWmtsCapabilitiesGrain`; `WmtsCapabilitiesGrain` is `[Reentrant]` and `[StatelessWorker]` so async authorization and document building do not serialize on one activation.
- **Tile scheduling**: `WMTSGrain` remains a normal non-reentrant grain per tile routing key and is the concurrency-control boundary for cache-miss rendering and cache fill: concurrent requests for the same routing key serialize through Grain, preserving cache locality and avoiding duplicate renders/cache stampedes. The API-local shortcut only serves already-cached, authorized tiles; it never bypasses the authorization check or renders locally on a miss.
- **Orleans compatibility**: Public grain interfaces keep string/dictionary parameters; `ZServer.Protocol` compatibility helpers convert them to strongly typed requests inside the app.
- **Auth**: JWT Bearer / token policies configured in `Authentication/`; disabled auth uses explicit configured handler behavior. Caller identity is propagated to grains through the shared `ZServer.Interfaces.Permission.OrleansCallerContext` protocol; API must not reference `ZServer.Grains` implementation types.
- **Error handling**: `GlobalExceptionFilter` converts unhandled exceptions to protocol-safe responses.
- **Orleans co-hosting**: `builder.Host.ConfigureSilo()` in `Program.cs` — standalone mode can co-host client and silo.
- **Content**: runtime data (fonts, shapes, SLD, conf) is copied to output and excluded from single-file bundling where configured.

## NOTES
- `Startup.cs` is no longer used; `Program.cs` delegates shared process initialization to `ZServer.Hosting` (`ZServerHostingExtensions.InitializeRuntime` / `InitializeLogging`).
- Kestrel allows large request bodies for tile rendering responses; tune via configuration and deployment limits.
