# V2 layer selection and authorization

## Goal

Produce authorized, ordered request-local LayerSelections from published Layers and LayerGroups (`V2/模型设计.md:543,578,627,951`).

## Requirements

- Q1: Preserve ordered group membership and topmost-first display rule; expand targets in request order, validate all targets and members, and keep only the first selection for each globally unique Layer `Name`.
- Q2: For a direct Layer, explicit unknown/unpublished styles fail. A group applies a requested style by published ID to matching members and defaults the others; blank style uses each member's default. WMS styles/filters remain aligned to original targets even after deduplication.
- Q3: Preserve the winning occurrence's style, request filter and position; combine its filter with fixed DefinitionFilter by AND. Original provenance and expanded versus final counts remain available for diagnostics.
- Q4: GetMap, GetFeatureInfo, WMTS, XYZ and capabilities use the same publication and member-authorization rules; do not leak an inaccessible member through pixels, attributes or errors.

## Acceptance Criteria

- [ ] Request tests cover repeated Layer across targets and inside groups, conflicting styles/filters, reverse drawing order and authorization on a later duplicate before dedup.
- [ ] Direct unknown style fails; group partial/zero style match uses documented fallback; empty style uses defaults.
- [ ] Concurrent requests never mutate shared Layer/Source selection state; protocol-specific errors are asserted.
- [ ] Targeted query/protocol tests and review pass; selection-owned changes are committed separately.

## Out of Scope

Configurable group-to-member style-ID remapping and a recursive Layer tree.
