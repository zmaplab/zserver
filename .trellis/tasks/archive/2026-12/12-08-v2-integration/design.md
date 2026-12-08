# Integration and operations design

## Acceptance route

Drive WMS GetCapabilities/GetMap/GetFeatureInfo, WMTS GetCapabilities/GetTile and XYZ over existing routes through Orleans into one published snapshot. Assert protocol MIME/status/body/OGC errors, pixel order/alpha, style and service publication, member authorization, deduplication, filtering and refresh consistency. Use stable local fixtures for baseline tests; run external PostgreSQL/remote tests only where their prerequisites are available and report omissions.

## Migration guide

Add an operations document under `docs/` describing old JSON examples and equivalent new definitions, supported automatic adapters (cumulative styles and per-Layer source overrides), rejected non-equivalent cases, Services whitelist and strict direct style/name/auth behavior. Include backup of previous binary/config, candidate validation, service health/Capabilities checks, staged deployment and rollback to matching previous binary/config. The old/new runtime toggle is deliberately absent. The same guide must document the trusted-header boundary: Orleans gateway/API network isolation, gateway stripping/rewriting `X-Userinfo`, no direct client access to silos, deferred render cancellation, minimal capability-document scope and API/silo co-deployment.

## Completion

Run the full solution build and suite after child-level checks; review cross-layer data flow and security before final commit. A parent task cannot be reported complete when child acceptance or key environment-specific checks remain unverified; document explicit residual risks.
