# Request selection design

## Resolution

Parse original WMS targets and corresponding style/filter parameters without losing their indices. Pin a snapshot, resolve service publication, verify group and each member's authorization, apply direct-style strictness or group same-ID/default fallback, and create request-local selections. Expand ordered group members in target order, then deduplicate on globally unique Layer `Name`: the first selection retains its drawing position, style, filter, query arguments and provenance. Later duplicates still undergo target/member validation but do not render. Keep both expanded and final counts for diagnostics.

## Protocol and filter boundaries

For topmost-first LayerGroup config, execute drawing in reverse retained order; no dictionary/HashSet may reorder the first occurrences. Combine fixed DefinitionFilter and the winning request filter with AND after validation. GetFeatureInfo uses the same published/auth/filter resolution, then query-specific hit logic. Capabilities must only advertise authorized and actually supported targets. WMS styles align with original request targets, not the post-expansion list.

## Integration

Keep controller URLs and Orleans grain calls. Propagate protocol errors for unknown direct styles, unsupported CRS, bad selection and unauthorized members without leaking existence through pixels, response details or Capabilities. Cache identity includes selected style/filter/version and, when needed, authorization context.
