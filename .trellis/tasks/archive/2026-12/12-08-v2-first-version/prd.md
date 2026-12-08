# V2 first-version migration

## Goal

Deliver the first-version behavior explicitly committed in `V2/模型设计.md` and `V2/样式模型详细设计.md`: a versioned, safe mapping model that preserves existing clients where the V2 contract does not require a change.

## Background

The confirmed user requirements supersede this task's initial placeholder. Existing dirty changes to styles, renderers, tests and V2 design documents belonged to this work and were inspected before use. Existing WMS/WMTS/XYZ URLs and the Orleans grain boundary remain. V2-specific rules take precedence over legacy behavior; otherwise compatible legacy JSON and publicly observable behavior were migrated. No in-process old/new runtime switch is required.

## Requirements

- R1: Implement the documented "first-version" Source/ConnectionProfile, Layer/DataBinding, ordered LayerGroup, StyleSheet/Rule, atomic snapshot, request-selection and request-owned image rendering semantics, without claiming deferred features are complete.
- R2: Migrate legacy cumulative `styleGroups` to one ordered composite default StyleSheet; do not accept runtime composition of several StyleSheets. WMS `STYLES` selects one style per requested target.
- R3: Resolve each request target and every group member with published-style, service and authorization rules; deduplicate expanded Layers by globally unique `Name` with first occurrence winning; preserve original request-target alignment and diagnostics.
- R4: Keep existing endpoint routes and equivalent old JSON input through an adapter; reject impossible/invalid conversions with actionable diagnostics and documented manual migration.
- R5: Cover WMS GetMap/GetFeatureInfo, WMTS and XYZ behavior with independent tests of responses, pixels, cancellation, concurrency, invalid configuration and atomic refresh. Distinguish external-service-dependent unrun checks from passes.
- R6: Deliver per-child checks, review and commits, then an overall build/test, operations compatibility and rollback guide, integration review and Trellis archive. Do not discard pre-existing work or commit it without inspection.

## Child deliverables

1. `12-08-v2-styles`: style semantics and existing work-in-progress. Archived; commit `50453f5`.
2. `12-08-v2-sources`: profiles, data binding, readers and legacy source overrides. Archived; commit `a519665`.
3. `12-08-v2-snapshots`: candidate validation and atomic publication. Archived; commit `59ee68d`.
4. `12-08-v2-selection`: ordered request expansion, style/filter selection and authorization. Archived; commit `5ceb18b`.
5. `12-08-v2-render`: request ownership and backend capability validation. Archived; commit `7af7fc1`.
6. `12-08-v2-integration`: protocol/pixel/concurrency acceptance and operations guide. Archived; commit `95438d4`.

## Acceptance Criteria

- [x] Every child independently meets its PRD and is reviewed and committed.
- [x] `dotnet build ZServer.sln` and `dotnet test src/ZServer.Tests/ZServer.Tests.csproj` pass, or any unavailable environment-dependent checks are explicitly reported rather than marked passed.
- [x] Existing public URLs still work with equivalent migrated configurations; intentional incompatibilities and rollback steps are documented.
- [x] Unchanged/deferred behavior is not presented as implemented; all first-version V2 design acceptance scenarios relevant to this release have evidence.
- [x] Final integration review and task archive record the resulting commits and any residual gaps.

## Final verification

- `dotnet build ZServer.sln` Debug and Release: succeeded (only the existing
  `System.Drawing.Common` NU1904 advisory and pre-existing obsolete-API
  warnings).
- Full Debug suite: 318 passed, 0 failed, 4 skipped (322).
- Full Release suite: 322 passed, 0 failed, 4 skipped (326).
- Independent Debug rerun by the orchestrator: 318 passed, 0 failed,
  4 skipped.
- Skipped checks are environment-bound and listed below rather than reported
  as passing.

## Intentional incompatibilities

Published in `docs/V2升级与运维指南.md`:

- Direct layer style selection accepts only published styles; the old global
  style-name fallback no longer resolves.
- Layer names must be globally unique across resource groups.
- A non-empty `services` list is a hard whitelist; omitted or empty keeps legacy
  unrestricted behavior.
- Output formats are limited to backend-supported canonical types with known
  aliases normalized; unknown formats and parameters return `InvalidFormat`.
- `TRANSPARENT=false` now fills `BGCOLOR`/white; WMTS/XYZ JPEG uses an opaque
  white background.
- Capability documents advertise only authorized, published targets.
- API and silo binaries must be upgraded together because Orleans interfaces
  changed.
- External `IGraphicsService`/`IRasterRender` implementations must implement the
  new context overloads for background and deterministic cancellation.
- Configuration refresh is atomic; a failed candidate keeps the previous
  version.

## Residual gaps (not claimed as verified)

- Real PostGIS dataset validation and command timeout: no configured test
  database.
- GDAL native pool and concurrent raster reads: the managed package is x64-only
  on this arm64 host.
- Cross-process cache locks executed on macOS only.
- External WMTS endpoints and a live Soco service were not exercised.
- Capability documents are minimal WMS 1.1.1 / WMTS 1.0.0 structures without
  full XSD validation; output versions are fixed; `INFO_FORMAT` supports
  GeoJSON only.
- Cancellation is cooperative; a silo response timeout can surface as
  `InternalError`.
- Raster pixel upload assumes premultiplied alpha, so semi-transparent
  GDAL/COG imagery may darken (pre-existing).
- Caller identity trusts the Orleans `RequestContext` and, for
  `GatewayBearer`, the unsigned `X-Userinfo` header. Deployment must isolate
  the gateway and rewrite the header; this is documented, not enforced by code.

## Out of Scope

MVT; dynamic multi-StyleSheet stacking; recursive Layer trees; multi-Source
Layers; a second image backend; deferred multi-pass/cross-tile labeling or
speculative remote providers.
