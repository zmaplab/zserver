# V2 first-version technical design

## Boundaries and flow

Keep API controllers and Orleans grain contracts as request entry points. The host registers factories and stores; mapping/configuration objects never resolve the container or `HttpContext`. Parse old JSON into candidate definitions, convert supported legacy forms, resolve Source/Style/Layer/Group references, validate capabilities and ownership, then atomically publish one immutable snapshot. An entry pins one snapshot, resolves and authorizes original targets, expands groups and chooses request-local LayerSelections. Source readers borrow profile resources. `Map.GetImageAsync`/`IGraphicsService` remains the first image backend adaptation point; request-scoped render resources own their disposal. GetFeatureInfo reuses publication/auth/query resolution, not the image target.

## Contract ownership

| Boundary | Owning child | Depends on |
| --- | --- | --- |
| Compiled expressions, StyleSheets/Rules and legacy composite default | `v2-styles` | existing dirty style refactor audit |
| ConnectionProfile, one-dataset Source, reader/legacy override adapter | `v2-sources` | style-independent data contracts |
| Validated read-only publication graph and version leases | `v2-snapshots` | styles, sources |
| Published Layer/Group request expansion, style/filter/permission resolution | `v2-selection` | snapshot and style contracts |
| Request-owned image pipeline and backend capability contract | `v2-render` | selection and reader contracts |
| Protocol, image and operational acceptance | `v2-integration` | all preceding children |

## Compatibility and operational decisions

Keep existing WMS/WMTS/XYZ URLs, grain access and equivalent old JSON. Preserve legacy cumulative painting by building one ordered default composite StyleSheet, while WMS `STYLES` remains one style per target. Explicit V2 semantics win on strict style validation, global Layer names, Services publication, authorization and failed candidates. Non-equivalent input fails with field-level errors and documented manual migration. No in-process V1/V2 runtime toggle: publish only after verification; retain the previous binary and matching config for rollback.

## Review boundaries

Inspect and test pre-existing dirty code before attributing it to a child commit. Each child owns a separate review/commit; changes that cross two children require documented ownership and integration tests. No child should silently generalize a later-only feature. The parent aggregates cross-child acceptance and is archived only after all child statuses and final verification are recorded.
