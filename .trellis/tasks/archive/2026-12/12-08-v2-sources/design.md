# Source and profile design

## Resource graph

Add resolved profile identity as the physical resource key and keep dataset identity on Source. A Layer's binding references one Source plus fixed selection/filter/visibility, not a mutable connection or currently requested table. Compatible old `sourceTable` and `sourceSRID` create distinct logical dataset definitions that reference the same resolved profile, rather than mutating a shared Source instance. The adapter reports non-equivalent overrides with exact field paths.

## Read path

Reader/session factories consume immutable SourceInfo and request-local range/CRS/fields/filter/cancellation. Borrow Npgsql and other provider resources from bounded profile-owned pools, dispose in success/error/cancellation, and never query one record per feature. Distinguish fixed DefinitionFilter from a permitted request filter; validate identifiers and compile/parameterize values before SQL execution. File paths stay within allowed roots; HTTP sources use `IHttpClientFactory`, allowed endpoints, bounded responses and cancellation-aware retries.

## Coordination

`v2-snapshots` owns the final creation/publication and old-resource lifetime; this child supplies profiles, logical sources, validation and reader lease semantics. `v2-render` consumes readers through request-owned sessions. Baseline integration tests requiring PostgreSQL/native assets must be recorded as conditional rather than silently reported green.
