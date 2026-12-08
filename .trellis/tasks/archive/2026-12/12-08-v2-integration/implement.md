# Integration and operations

Prerequisites: all five implementation children accepted.

## Initial audit

`ApiTests.Wms` sent a GetMap request and read bytes without asserting status,
content type, body or pixels. `WMSController.GetAsync` treated GetMap-only
parameters as required, so a normal `GetCapabilities` request failed model
binding, and `WMSGrain.GetCapabilitiesAsync` returned an empty response. The
two `SocoStoreProviderTests` failed for fixture reasons, not product reasons.

## Completed

1. [x] Run WMS/WMTS/XYZ/GetFeatureInfo path tests through the actual grain boundary and record API MIME/status/body/error handling.
2. [x] Compare representative image fixtures and authorization, selection, filter, failed-refresh and concurrency scenarios across the pipeline.
3. [x] Write `docs/` migration and operations guide with equivalent config examples, rejected cases, breaking behavior and version/config rollback.
4. [x] Run `dotnet build ZServer.sln`, `dotnet test src/ZServer.Tests/ZServer.Tests.csproj`, and relevant sample-client smoke checks; report external-service or native-asset prerequisites separately.
5. [x] Complete cross-layer security/lifetime review, quality gate and targeted corrections; commit integration-owned work and archive child.
6. [x] Hand commit IDs, verification evidence and residual risks to parent for final acceptance/archive.

## Changes

- `WMSController`: only `REQUEST` is mandatory; GetMap/GetFeatureInfo
  parameters are optional so capability requests bind; WMS version normalized.
- `WMTSController`: `REQUEST` trimmed; missing or empty `VERSION` treated as
  1.0.0.
- `SocoStoreProviderTests`: deterministic local `HttpMessageHandler`; no
  external address, no committed credential (secret generated per run); covers
  success, non-2xx, empty configuration and null/empty input; `JsonFormate`
  now asserts the actual `List<JObject>` return type. The web-host dependency
  was removed.
- `CapabilitiesHttpTests`: HTTP-level assertions for WMS and WMTS
  GetCapabilities over both local and clustered paths (status, Content-Type,
  version, root element, advertised layers/styles/grid sets/operations).
- `docs/V2升级与运维指南.md` plus a `docs/README.md` navigation entry: scope,
  pre-upgrade checklist, old/new configuration examples, breaking changes,
  security and deployment preconditions, cache/disk operations, release and
  rollback without a runtime switch, verification checklist, environment
  limitations and FAQ.
- `CogTests.cs` / `CogFixtureTests.cs`: inspected and included. They are
  deterministic, use the committed `fixtures/tiny-cog.tif`, contain no
  machine paths or credentials, and pass.

## Verification

- `dotnet build ZServer.sln` (Debug) and `-c Release`: succeeded.
- Full Debug suite: 318 passed, 0 failed, 4 skipped (322).
- Full Release suite: 322 passed, 0 failed, 4 skipped (326).
- An independent rerun of the Debug suite also reported 318 passed, 0 failed,
  4 skipped.
- Targeted sets (Soco, capability HTTP, COG fixture): 16 passed.

Skipped checks are environment-bound and documented in guide section 9:

- `PostgreSnapshotLifetimeTests.ConfiguredPostgisDatasetPassesRealValidation`
  (no configured PostgreSQL test database).
- `GdalSnapshotPoolTests.ReplacementUsesPrivateFilesAndLastCloneReleasesPool`
  (GDAL managed package is x64-only on this arm64 host).
- `StyledLayerDescriptorTests.LoadFromXml` and `FunctionsTests.IntTest`
  (pre-existing placeholder skips).

## Residual risks

- Independent SiloHost cross-process HTTP path relies on existing SiloHost
  integration coverage; no new dedicated cross-process HTTP test.
- Real PostGIS, GDAL native concurrency, Windows/Linux cache locks and external
  WMTS endpoints were not executed on this host.
- Soco tests validate local signing/parsing, not a live Soco service.
- Capability documents remain minimal WMS 1.1.1 / WMTS 1.0.0 structures;
  output versions are fixed; `INFO_FORMAT` supports GeoJSON only; cancellation
  is cooperative and a silo response timeout can surface as `InternalError`.
