# V2 style model and legacy composition

## Goal

Complete the style evaluation and publication rules in `V2/模型设计.md:543,678-684` and `V2/样式模型详细设计.md:61-63,368-379`, starting from the existing dirty style/render/test work.

## Requirements

- S1: Retain each legacy group's filter, visibility, symbol order and individual symbol condition while converting cumulative `styleGroups` into the ordered Rules of a single default StyleSheet; publish any explicitly configured alternatives separately.
- S2: Rule and Symbolizer conditions are independent. All matching ordinary Rules draw; ElseRule only draws when no visible ordinary Rule matches. Style evaluation does not mutate shared Style or Feature state across requests.
- S3: Direct Layer style requests require a published compatible style; missing/empty style selects default; group fallback and request selection are completed in `v2-selection`.
- S4: Audit the pre-existing `StyleValue<T>`, expression, visitor, renderer and test modifications before finalizing this child. Preserve intentional behavior and flag incompatible or invalid legacy config rather than silently changing pixels.

## Acceptance Criteria

- [ ] Unit tests cover multiple matching groups, filters/visibility, per-symbol conditions, ElseRule and rule/symbol draw order, including unfiltered legacy defaults.
- [ ] Parallel evaluation of distinct request styles does not share mutable evaluated values; retained legacy tests pass.
- [ ] Invalid/unsupported style expressions or capabilities produce explicit errors, not partial output.
- [ ] Targeted build/tests and review pass; style-owned changes are committed separately.

## Out of Scope

Dynamic request-time stacking of StyleSheets, cross-Feature multi-pass rendering and label collision.
