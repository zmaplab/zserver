# Snapshot implementation plan

Prerequisites: validated style publication and Source/Profile definitions from `v2-styles` and `v2-sources`.

Initial audit: `RefreshConfigService.RefreshAsync` refreshed seven stores in
sequence; a failure could leave a mixture of generations. Stores were
registered scoped but used process-wide static caches. WMS queries layer data
through `ILayerQueryService` before rendering, so pinning had to cover the
complete operation rather than only individual store lookups.

The source task isolates remote tile and capabilities caches by dataset
identity, but WMTS/XYZ rendered-image caches previously used only layer names
and request parameters. Snapshot identity is now part of the cache path so an
endpoint or dataset change cannot serve pixels from the prior publication.

1. [x] Map existing Store reloads, DI lifetimes, request clones and config entry points; document initial and refresh failure behavior.
2. [x] Build a candidate loader/validator and legacy adapter, including all references, published styles/services, cross-group Layer name uniqueness and capability validation.
3. [x] Publish one immutable snapshot atomically with versioned request leases; retain old readers/pools until last lease closes.
4. [x] Wire startup readiness, refresh failure logging and disposal without building nested service providers or relying on HTTP Scoped lifetime.
5. [x] Add deterministic tests for invalid candidate, first boot, N/N+1 in-flight request, cancellation and old-resource disposal.
6. [x] Run targeted store/snapshot tests and `dotnet build ZServer.sln`; review, commit snapshot-owned files and archive.

## Implementation

`ConfigurationSnapshots` owns an isolated graph (grids, sources, styles, SLD,
resource groups, layers, groups and `ILayerQueryService`), builds it per
candidate, validates required resources, swaps it under a lock and reference
counts leases. `SnapshotLease` pins the graph for the whole request; old
graphs and their PostgreSQL/GDAL pools, file mappings, private snapshot files
and caches are released when the last lease exits. A failed candidate or
initial build never replaces the active version.

Refresh now hashes the configuration document plus external SLD content, is
serialized, and isolates cleanup failures from the publish result. Startup
loads and validates configuration before the host begins serving; invalid
first configuration leaves the snapshot unready.

Local COG, ShapeFile and GDAL sources use snapshot-owned private file copies so
same-path replacement cannot change data under an in-flight old version.
Remote WMTS capabilities and tile caches are separated per snapshot, while
content fetched by an old snapshot stays available to that version.

Rendered WMTS/XYZ tiles are stored under instance- and version-specific
directories. Old version directories are reclaimed after the last lease
exits; startup cleanup uses cross-process file locks to avoid deleting caches
owned by a live instance and reclaims directories whose owner lock is gone.
Slow recursive deletion runs outside the global registration lock, and shared
cache initialization can retry after failure.

## Validation

Release targeted snapshot, cache, authorization, atomic-write, SiloHost and
XYZ integration tests pass (39 passed, 1 skipped in the targeted run; the
final concurrency run added 12 cache tests). The full Release suite reported
228 passed, 2 failed, 4 skipped; both failures are pre-existing
`SocoStoreProviderTests` fixture issues (`GetConfiguration` requires an
external URI; `JsonFormate` asserts `JObject` although `Read` returns a list).
Those fixtures are assigned to `v2-integration`.

The standalone SiloHost test uses production `ConfigurationSnapshots`
registration, loads a real local COG and renders through the Orleans WMS
grain; an invalid COG prevents startup. ShapeFile provider deployment is
referenced but not exercised through the same grain render.

## Residual risks and handoffs

- Cross-Orleans caller identity is not propagated; when `PermissionApi` is
  configured, the standalone silo permission boundary denies requests until
  `v2-selection` implements secure identity transfer.
- Real PostGIS dataset validation is skipped without a configured test
  connection; PostgreSQL field checks use simulated metadata. GDAL native
  pool tests are skipped on this arm64 host.
- Cross-process cache-lock behavior was verified on macOS only; Windows and
  Linux file locking was not executed.
- Unversioned caches written by pre-V2 binaries are not deleted by the new
  cleanup; operators must remove them after all old processes stop.
- A remote endpoint changing content under the same URL between two
  uncached reads is an upstream consistency limitation, not a snapshot
  guarantee. Snapshot-isolated caches keep content once fetched.
- The last lease's own version-directory deletion is synchronous on that
  release path (no global lock); a slow filesystem can delay the releasing
  request or refresh.

Implementation commit: see the `feat(snapshot)` commit recorded in the
archive.
