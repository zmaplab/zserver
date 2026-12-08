# Selection implementation plan

Prerequisite: pinned publication graph from `v2-snapshots` and published style IDs from `v2-styles`.

## Initial audit

`LayerQueryService` resolved named styles from the global style-group store,
silently fell back when missing, deduplicated while expanding and left
authorization to `WmsService` afterward. `WmsService.GetFeatureInfoAsync`
queried features without the GetMap permission check and without a request
filter; controller and grain passed `null` for `info_format` and dropped
`styles`/`Z_FILTER`. `PermissionService` depended on `HttpContext`, so a
cross-process silo could not authorize. `services` was never enforced anywhere.
`GetLayersAsync` was replaced by `SelectAsync` after the two-phase fix.

1. [x] Trace `LayerQueryService`, WMS style/filter target indexing and per-protocol permission checks before editing.
2. [x] Parse original targets and validate publication/member authorization, direct strict styles, group ID matching/default fallback and request filter safety.
3. [x] Expand in order and retain only first Layer `Name` selection; keep provenance/expanded counts and preserve reverse group drawing order.
4. [x] Apply equivalent target resolution for GetMap, GetFeatureInfo, WMTS, XYZ and Capabilities, with protocol-appropriate errors and no data leaks.
5. [x] Add direct/group style, duplicate conflicting filter/style, unauthorized later duplicate and query consistency tests.
6. [x] Run targeted query/protocol tests and `dotnet build ZServer.sln`; review, commit selection-owned files and archive.

## Implementation

`SelectAsync` runs in two phases: first it resolves every original target and
group member and completes publication/service/authorization, then it binds
request-local style and filter selections. Unauthorized and non-existent
targets share one `LayerNotDefined` response so a caller cannot enumerate
layers, members or published style IDs.

`LayerSelection`/`LayerSelectionResult` carry request-local layer copies,
provenance, original target index, duplicate marker, expanded/drawn counts and
source ownership. Direct targets require an exact published style; group
members match their own published ID or fall back to their own default. WMS
styles and filters stay aligned to original targets. The winning request
filter is combined with the fixed source filter by `AND` using parameterized
values.

`services` is a publication whitelist when non-empty; empty declarations keep
legacy compatibility because existing configurations use `services: []`.

Caller identity is captured after HTTP authentication, written synchronously
into Orleans `RequestContext` for the duration of the grain call, and read by
the shared permission service. Credentials are never logged and only a SHA-256
digest of identity and resource enters the permission cache key. Failed
permission responses are not cached.

Capabilities advertise only published, service-allowed, authorized targets
using the client-requestable name (`resourceGroup:group` when the group has a
resource group). Groups with an empty SRID intersection are not advertised.

Rendering failures no longer return a zero-byte success: `Map.GetImageAsync`
throws on invalid extent, missing graphics service or empty output; WMS/WMTS
translate that into a stable `InternalError` and WMTS never writes an empty
cache entry. GetFeatureInfo validates `FEATURE_COUNT` (1–1000), `X`/`Y` bounds
and `INFO_FORMAT` (JSON only). WMS `REQUEST` matching is case-insensitive.

## Validation

- Targeted selection/capability/rendering/permission tests: 34 passed in a
  fresh local run; the implementation run reported 27 selection/permission and
  16 Release cache/selection tests plus the integration suites.
- Debug full suite: 272 passed, 2 failed, 4 skipped (278).
- Release full suite: 276 passed, 2 failed, 4 skipped (282).
- Both failures remain the pre-existing `SocoStoreProviderTests` fixtures
  (`GetConfiguration` needs an external URI; `JsonFormate` asserts `JObject`
  while `Read` returns a list). They are assigned to `v2-integration`.

## Residual risks and handoffs

- `GatewayBearer` trusts the unsigned `X-Userinfo` header and Orleans
  `RequestContext` trusts caller-supplied identity keys. Deployment must
  isolate the Orleans gateway and have the reverse proxy strip/rewrite the
  header; the operations guide must state this.
- `EnableAuthorization` requires an authenticated principal only; resource
  authorization stays opt-in through `PermissionApi` and remains open when it
  is empty, preserving legacy behavior.
- End-to-end request cancellation is deferred to `v2-render`.
- Capability documents are minimal WMS 1.1.1/WMTS 1.0.0 structures without full
  XSD validation; API and silo binaries must be upgraded together because the
  Orleans interfaces changed.
- `INFO_FORMAT` still returns GeoJSON only and capabilities advertise only
  `application/json`.
