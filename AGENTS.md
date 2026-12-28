# PROJECT KNOWLEDGE BASE

This guide describes the V2 runtime architecture.

## OVERVIEW
ZServer is a distributed map tile server based on the Orleans Actor model, implementing OGC WMS and WMTS protocols. Each map tile maps to an Actor, enabling lock-free concurrent updates and horizontal scaling.

## STRUCTURE
```
zserver/
├── src/
│   ├── ZMap/                  # Core models, protocol types, sources and rendering contracts
│   ├── ZMap.Configuration/    # Reusable config parsing, legacy migration, source catalog and grid/style builders
│   ├── ZMap.Engine/           # Reusable runtime snapshots, layer selection, rendering and capability builders
│   ├── ZServer.API/           # ASP.NET Core host — controllers, middleware, auth
│   ├── ZServer/               # Config sources/refresh, protocol adapters, permissions, caches and Orleans integration
│   ├── ZServer.Hosting/       # Shared API/Silo composition, source providers and renderer registration
│   ├── ZServer.Interfaces/    # Orleans grain contracts — IWMSGrain, IWMTSGrain, IXyzGrain
│   ├── ZServer.Grains/        # Orleans grain implementations
│   ├── ZServer.Silo/          # Silo configuration extension
│   ├── ZServer.SiloHost/      # Standalone silo host entry
│   ├── ZServer.Tests/         # xUnit unit tests
│   ├── ZServer.Host.Tests/    # xUnit API/SiloHost integration tests
│   ├── ZMap.Renderer.SkiaSharp/ # SkiaSharp renderer
│   ├── ZMap.TileGrid/         # Tile grid math — GridSets, CRS
│   ├── ZMap.DynamicCompiler/  # Natasha-based C# dynamic compilation
│   ├── ZMap.Source.*/         # Data sources: Postgre, ShapeFile, GDAL, COG GeoTIFF, WMTS
│   ├── ZServer.Benchmark/     # BenchmarkDotNet benchmarks
│   ├── Client/                # Sample WMS client (OgcSymbologyEncoding auto-gen)
│   ├── Console/               # Console demo
│   └── Web/                   # Leaflet frontend
├── docs/                      # Chinese usage docs
├── docker-compose.yml         # Production deployment
├── ZServer.sln                # 22 projects
└── package.props              # Shared MSBuild props (net11.0, Nullable=disable)
```

## WHERE TO LOOK
| Task | Location | Notes |
|------|----------|-------|
| Add a new OGC operation | `src/ZServer/Runtime/` + `src/ZServer.Interfaces/` | Runtime protocol services and grain contracts |
| Add or move a data source implementation | `src/ZMap.Source.*/` + `src/ZServer.Hosting/` | Implement ISourceProvider/Reader against ZMap contracts and register it in the shared host composition |
| Change shared host initialization | `src/ZServer.Hosting/` | `SpatialRuntimeInitializer`, `RenderingRuntimeInitializer` and `ZServerHostingExtensions` unify NTS default SRID, encoding, fonts, dynamic compiler, Dapper naming and ZMap logging for API and SiloHost |
| Add a rendering style | `src/ZMap/Style/` + `src/ZMap.Renderer.SkiaSharp/` | Symbolizers and backend drawing |
| Change API endpoints | `src/ZServer.API/Controllers/` | WMS, WMTS, XYZ, Tools controllers |
| Configure Orleans clustering | `src/ZServer.Silo/OrleansExtensions.cs` | Silo+client registration |
| Add authentication | `src/ZServer.API/JwtBearerAuthenticationExtensions.cs` | JWT + scope-based auth |
| Modify config parsing/migration | `src/ZMap.Configuration/` | Host-independent JSON parsing, legacy JSON/SLD migration, source catalog, style/layer graph and grid set builders |
| Modify config sources/refresh | `src/ZServer/Store/` + `src/ZServer/RefreshConfigService.cs` + `src/ZServer/RuntimeSnapshotFactory.cs` | File/remote configuration providers, secret resolution, candidate snapshot construction and atomic refresh |
| Change runtime snapshot/rendering engine | `src/ZMap.Engine/Runtime/` + `src/ZMap.Engine/Rendering/` | Reusable snapshot, layer selection and rendering orchestration; `Rendering/Layers`, `Styles` and `Spatial` isolate reader branches, symbolizer evaluation and coordinate/tile resolution |
| Change reusable spatial feature queries | `src/ZMap.Engine/Query/` | Protocol-independent vector query requests, pixel/box envelopes, coordinate transforms, reader lifecycle, field projection and feature limits; WMS parameter parsing stays in ZServer |
| Change OGC capability documents | `src/ZMap.Engine/Capabilities/` | Pure WMS/WMTS capability XML builders driven by snapshot and backend capabilities |

## CODE MAP
| Symbol | Type | Location | Role |
|--------|------|----------|------|
| `RuntimeLayer` | Class | `src/ZMap/Runtime/` | Immutable published layer |
| `RuntimeSnapshot` / `RuntimeSnapshotDefinition` | Class | `src/ZMap.Engine/Runtime/` + `src/ZMap/Runtime/` | Runtime-only layer/group graph, read-only grid facade and resource lifetime; Engine-facing contracts decouple Builder and Snapshot completely from `ConfigurationModel` |
| `IRuntimeSnapshotManager` / `RuntimeSnapshots` | Interface/Class | `src/ZMap.Engine/Runtime/` | Published snapshot version, leases and atomic publication; no raw configuration format knowledge |
| `RuntimeSnapshotBuilder` | Class | `src/ZMap.Engine/Runtime/` | Builds a `RuntimeSnapshot` from Engine-facing `RuntimeSnapshotDefinition`; candidate adapter converts `ConfigurationModel` outside Engine |
| `IRuntimeSnapshotFactory` / `RuntimeSnapshotFactory` | Interface/Class | `src/ZServer/` | Builds candidate snapshots from raw JSON/SLD via `ConfigurationModelStore` and `RuntimeSnapshotBuilder` |
| `ConfigurationModelStore` | Class | `src/ZMap.Configuration/` | Reusable candidate configuration parsing and validation orchestration |
| `WmsCapabilitiesBuilder` / `WmtsCapabilitiesBuilder` | Class | `src/ZMap.Engine/Capabilities/` | Pure OGC capability document builders |
| `IWMSGrain` | Interface | `src/ZServer.Interfaces/WMS/` | WMS grain contract (GetCapabilities, GetMap, GetFeatureInfo) |
| `IWMTSGrain` | Interface | `src/ZServer.Interfaces/WMTS/` | WMTS tile grain contract |
| `IConfigurationGrain` / `ConfigurationGrain` | Interface/Class | `src/ZServer.Interfaces/Configuration/` + `src/ZServer.Grains/Configuration/` | Cluster configuration version, lightweight metadata/lease and version-keyed payload with separate persistence |
| `WMSGrain` | Class | `src/ZServer.Grains/WMS/` | WMS Orleans grain impl |
| `RenderService` | Class | `src/ZMap.Engine/Rendering/` | Request rendering pipeline: rule matching, visibility, geometry applicability and expression evaluation in Engine; `IRenderTarget` consumes evaluated symbolizers and only draws/encodes |
| `FeatureQueryService` / `SpatialQuery` / `VectorReadRequestFactory` | Class | `src/ZMap.Engine/Query/` | Shared vector spatial query execution, envelope conversion and `VectorReadRequest` construction for WMS GetFeatureInfo, WFS/REST queries, identify and selection |
| `ISourceProvider` | Interface | `src/ZMap/Source/` | Discovers sources and opens Readers |
| `WmtsSourceProvider` | Class | `src/ZMap.Source.Wmts/` | Remote WMTS source provider, capability grid parser and snapshot-isolated cache |
| `ISourceRemoteClient` | Interface | `src/ZMap/Source/` | Minimal host port for remote source HTTP requests |
| `ISourceProviderDescriptor` | Interface | `src/ZMap/Source/` | Provider identity, data kind and storage kind declared by the provider |
| `IFileSourceDependencies` | Interface | `src/ZMap/Source/` | Optional file provider contract declaring sidecar files for security/fingerprint checks |
| `ISourceProviderFactory` | Interface | `src/ZServer/` | Creates candidate-scoped source providers for API and SiloHost |
| `SourceProviderNameResolver` | Class | `src/ZMap.Configuration/` | Resolves configured provider IDs/type names against explicitly registered providers |
| `IVectorFilePreloader` | Interface | `src/ZMap/Source/` | Preloads vector files without coupling ZServer to a concrete source |
| `RuntimeLayerQueryService` | Class | `src/ZMap.Engine/Runtime/` | Published layer selection: target expansion, deduplicated batch authorization, capability publication rules, then style/filter binding |
| `RuntimeSnapshot` resource lifecycle | API | `src/ZMap.Engine/Runtime/` | Hosts attach disposable resources; releases them with the last snapshot lease |
| `ITileCache` / `FileTileCache` | Interface/Class | `src/ZServer/Caching/` | Server-side versioned tile cache; engine no longer touches disk |
| `Feature` | Class | `src/ZMap/Feature.cs` | GeoJSON Feature wrapper |
| `CSharpDynamicCompiler` | Class | `src/ZMap.DynamicCompiler/` | Runtime C# expression compilation |

## CONVENTIONS
- **net11.0** target framework, `<LangVersion>latest</LangVersion>`
- **Nullable disabled** project-wide (not nullable-aware)
- **File-scoped namespaces** (`namespace Foo;`)
- **AllowUnsafeBlocks** enabled (needed by SkiaSharp/GDAL interop)
- **InternalsVisibleTo** only for test projects (`ZServer.Tests` / `ZServer.Host.Tests`); production assemblies communicate through public contracts, and snapshot grid access uses the read-only `RuntimeGridSet` facade
- Configuration: `conf/appsettings.json` + environment variables prefixed `ZSERVER_`
- Serilog for logging, configured via `conf/serilog.json`
- Chinese comments/documentation (primary)
- GeoJSON via NetTopologySuite (NtsGeometryServices configured at startup)
- Coordinate systems: EPSG:4326 default, EPSG:3857 supported via ProjNET

## ANTI-PATTERNS (THIS PROJECT)
- **Do NOT** add `Nullable=enable` without auditing all 300+ files
- **Do NOT** remove `InternalsVisibleTo` — tests depend on it
- **Do NOT** switch from Serilog to Microsoft.Extensions.Logging directly — Serilog is deeply wired
- **Do NOT** bypass the Orleans grain layer for tile operations (use IWMSGrain, not direct DB)
- **Do NOT** add synchronous HTTP calls in grain methods — always async

## COMMANDS
```bash
# Build
dotnet build ZServer.sln

# Test
dotnet test src/ZServer.Tests/ZServer.Tests.csproj
dotnet test src/ZServer.Host.Tests/ZServer.Host.Tests.csproj

# Run API (standalone mode)
dotnet run --project src/ZServer.API --Standalone true --Port 8200

# Run API (cluster mode)
dotnet run --project src/ZServer.API --Standalone false --ClusterSiloPort 10001 --ClusterGatewayPort 20001 --Port 8100

# Run SiloHost (dedicated silo)
dotnet run --project src/ZServer.SiloHost

# Run benchmarks
dotnet run --project src/ZServer.Benchmark -c Release

# Docker
docker build -f API.Dockerfile -t zserver-api .
docker-compose up
```

## NOTES
- Orleans clustering: uses ADO.NET (PostgreSQL) for cluster membership
- Silo and client can co-host (standalone mode) or separate (cluster mode)
- `src/Client/OgcSymbologyEncoding.cs` is auto-generated (5139 lines) — do not hand-edit
- Frontend (`src/Web/`) is plain Leaflet with Parcel bundler, not integrated into the .NET build
- Dynamic compilation uses Natasha for C# expression evaluation at runtime (e.g., CQL filters)
