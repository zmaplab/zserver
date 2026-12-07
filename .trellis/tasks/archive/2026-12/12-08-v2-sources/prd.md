# V2 source profiles and data binding

## Goal

Separate connection resources from logical datasets and support one Source per Layer according to `V2/模型设计.md` sections 2-5.

## Requirements

- D1: ConnectionProfile owns physical access options and resource lifetime; Source identifies one dataset and declared reading capabilities. Shared profiles reuse bounded pools; no per-Layer physical connection duplication.
- D2: Vector/raster/tile reads accept request-local range, fields, bounds, cancellation and filter options without writing to shared definitions; fixed DefinitionFilter and request filter are combined safely.
- D3: Legacy per-Layer `sourceTable`/`sourceSRID` overrides and shared source references are mapped into equivalent distinct logical datasets on a shared profile when valid; unsupported cases report exact config fields and manual migration.
- D4: Validate identifiers, predicates, paths and remote HTTP access; use parameterized SQL, `IHttpClientFactory`, async I/O and deterministic resource disposal.

## Acceptance Criteria

- [ ] Tests prove two Layers may share a profile while selecting different tables/SRID/filter without cross-request state leakage.
- [ ] Invalid source identity or unsafe predicate is rejected; no loop-per-feature DB query is introduced.
- [ ] Cancellation, failed reads and concurrent requests release reader/connection/HTTP resources and preserve bounded pool behavior.
- [ ] Targeted provider/store tests and review pass; source-owned changes are committed separately.

## Out of Scope

Multi-Source Layer, newly promised remote WFS/XYZ adapters, new raster band processing.
