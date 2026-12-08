# V2 first-version behavior changes (research)

Evidence collected from the completed child commits `50453f5` (style),
`a519665` (source), `59ee68d` (snapshot). Selection and render changes will be
appended after those children are accepted.

## Configuration

| Area | Old behavior | V2 first-version behavior | Migration |
| --- | --- | --- | --- |
| Layer name | Unique per configuration key in practice; duplicate handling implicit | `Name` must be globally unique across ResourceGroups and ungrouped layers; candidate rejected on conflict | Rename conflicting layers |
| `styleGroups` on a Layer | Every referenced group painted cumulatively | Converted into ordered Rules of one default StyleSheet; pixels preserved | No change for equivalent configs |
| `styleSheets` / `availableStyles` / `defaultStyle` | Not supported | Optional explicit published styles; `defaultStyle` must be in `availableStyles`; cannot combine with `styleGroups` | Optional new syntax |
| Style selection | Global style name lookup, silently ignored when missing, could use unpublished group | Direct Layer: only published styles, unknown fails. Group: same-ID match per member, otherwise member default | Requests relying on global/unpublished style names now fail or fall back |
| `services` | Not enforced anywhere in the request path | Enforced as a publication whitelist (selection child) | Declare services explicitly where required; legacy empty-list handling documented per selection implementation |
| Cross-group / ungrouped references | Resolvable by name | Preserved: qualified `group:layer`, unqualified global name, ungrouped members; missing or mismatched references reject the candidate | Validate names |
| Source overrides (`sourceTable`, `sourceSRID`, …) | Mutated a shared Source instance | Each override becomes an independent logical dataset on the shared connection profile | Equivalent configs unchanged |
| `connectionProfiles` | Not supported | Optional; `sources` may reference a profile; legacy `connectionString` still accepted | Optional new syntax |
| `sourceSecurity` | Not supported | `allowedFileRoots` (defaults to process working directory) and `allowedRemoteEndpoints` (defaults to deny) | **Required** for file sources outside CWD and all remote WMTS |
| Fixed `sourceWhere` / `definitionFilter` | Free SQL fragment | Validated subset; unsupported SQL rejects the candidate with a field path | Rewrite unsupported predicates |
| SLD files | Loaded by name, cached | Content participates in the refresh fingerprint; `NamedLayer` name must match the target Layer; `UserLayer` rejected | Verify SLD NamedLayer names |

## Rendering and protocol

| Area | Old behavior | V2 first-version behavior |
| --- | --- | --- |
| Configuration refresh | Seven stores refreshed sequentially, partial generations possible | Candidate graph built and validated, then swapped atomically; failure keeps the previous version |
| Startup | Served with whatever loaded | First configuration must validate or the host fails to start; snapshots stay unready |
| Request version | Mixed | One snapshot version pinned for the whole request |
| WMTS/XYZ cache | Path from layer/params, unversioned | Instance- and version-specific directories; reclaimed after the last lease |
| Cache authorization | Cache hit before permission check | Permission checked before cache hit; cache key includes the layer identity unambiguously |
| Remote WMTS | Endpoint unrestricted, unversioned cache | Endpoint allowlist, 16 MiB response limit, no redirects, snapshot-isolated capabilities and tiles |
| Raster style | Opacity/colormap attributes accepted but unused; scale/zoom context missing | Unsupported constant attributes rejected at publication; scale/zoom context passed to raster evaluation |
| Text `rotate` | Applied as font skew | Preserved as font skew for compatibility |
| Invalid static style values | Often silently ignored or defaulted | Rejected at publication for known constants (colors, align, widths, sizes, dash arrays) |
| `IGraphicsService` / `IRasterRender` | Raster render without context | New context-aware overload required for external implementations |
| Output formats | Unknown formats silently fell back to PNG; content type could mismatch bytes | `image/png`, `image/jpeg`, `image/webp` are encoded correctly; legacy aliases (`image/png8`, `image/png; mode=8bit`, `image/jpg`) are normalized; unknown formats return `InvalidFormat` |
| WMTS/XYZ JPEG | Advertised in docs, produced PNG bytes with a JPEG content type | JPEG is encoded correctly with an opaque `BGCOLOR`/white background |
| `TRANSPARENT=false` | Ignored; output stayed transparent | Fills `BGCOLOR` or white per WMS semantics |
| Request cancellation | None | HTTP abort propagates through Orleans, services, map, layers and readers; cancelled requests release the target/readers and never write cache files |
| Backend capability errors | Broad `NotSupportedException` mapped to an internal error | Only a dedicated unsupported-effect error is a client error; other failures stay `InternalError` |


## Operational

- `docs/source-security.md` documents connection profiles and access policy.
- Allowed data directories and their ancestors must be writable only by
  trusted users; validation and library open are not atomic.
- Pre-V2 unversioned tile cache directories are not removed automatically.
- Remote content changing under the same URL between two uncached reads is an
  upstream limitation; a snapshot keeps content it already fetched.
- Request cancellation is cooperative: Orleans does not wait for the silo to
  acknowledge by default, and a response timeout surfaces as an internal
  error rather than a client cancellation.
- Raster pixel data from GDAL/COG is treated as premultiplied alpha; fully
  opaque images are unaffected, but semi-transparent sources may be darkened.
  This is a pre-existing limitation.

## Security boundaries that deployment must enforce

These are pre-existing authentication-architecture properties, not new
guarantees. The operations guide must state them explicitly:

- `GatewayBearer` trusts the `X-Userinfo` request header without a signature.
  The reverse proxy must strip and rewrite that header; the API must never be
  directly reachable by untrusted clients when this scheme is enabled.
- Orleans `RequestContext` carries the caller identity between API and silos.
  The Orleans gateway must be network-isolated; any Orleans client that can
  reach it can set those keys.
- `EnableAuthorization` only requires an authenticated principal.
  Resource-level authorization is opt-in through `PermissionApi`; when it is
  empty, resource checks allow all. A deployment that needs per-resource
  control must configure `PermissionApi`.
- Identity credentials are forwarded to the permission endpoint and never
  intentionally logged or stored in cache keys.

## Environment-limited verification

- Real PostGIS dataset validation and command timeout: no configured test
  database in this environment.
- GDAL native pool and raster reads: skipped on arm64 (x64-only managed
  packages).
- Cross-process cache locks: executed on macOS only.
