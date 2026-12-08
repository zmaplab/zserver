# V2 first-version reading map

The authoritative product contracts are `V2/模型设计.md` and `V2/样式模型详细设计.md`. They exceed Trellis's per-file injection limit; this file is an index of decisions, not a substitute for reading the relevant full sections before coding or review. User-confirmed scope is in the parent `prd.md`.

| Child | Model design sections | Style design sections | Mandatory boundary |
| --- | --- | --- | --- |
| `v2-styles` | 5 (published styles), 7 (Rules/expressions), 12 (migration order), 17 (legacy) | 2 (rule matching), 9 (draw modes), 14-15 (legacy matrix) | Legacy cumulative `styleGroups` becomes one ordered composite default; no dynamic stacking |
| `v2-sources` | 2.2-2.5 (profiles/dataset/readers), 3 (SourceInfo), 4 (DataBinding), 17 (legacy) | 7 (raster limitations) | One logical dataset per Source, shared bounded profile, safe per-request filtering and disposal |
| `v2-snapshots` | 8 (candidate graph), 15 (lifecycle/errors), 16 (acceptance) | 14 (migration) | All required resources validated before atomic publication; old leases live through active requests |
| `v2-selection` | 5 (published styles), 6 (groups/order), 9.1 (selection), 14 (protocol) | 2, 9 | Original target alignment, direct strict style, group fallback, member auth, first-name-wins dedup |
| `v2-render` | 9.2-9.5 (context/backend/DI), 12 (incremental order), 16 (images) | 9 (draw order), 15 (pixel tests) | Keep `Map.GetImageAsync`/`IGraphicsService`; request owns target/readers/streams; no second backend now |
| `v2-integration` | 14-17 (operations, errors, scenarios and migration) | 14-15 | Keep WMS/WMTS/XYZ URLs; report intentional breaks, unsupported cases and incomplete external checks |

In particular, `V2/模型设计.md:543` defines direct style validation, `:578` topmost-first group order and first-name-wins dedup, `:627` group style fallback, `:899` atomic snapshots, `:951` original target provenance and filter ownership, `:1012` request rendering, and `:1287` migration. `V2/样式模型详细设计.md:61-63` defines ordinary/ElseRule behavior and `:368-379` the legacy conversion. Both docs distinguish "first-version" from deferred/under-review behavior.

Existing worktree changes to style/render/tests and untracked V2 docs belong to this effort but have not yet passed acceptance; inspect their diffs before modifying or committing. One child owns each independent implementation and verification. Explicit V2 decisions supersede legacy behavior; all other old JSON/protocol behavior is preserved via equivalent migration. Release uses previous binary/config backup rather than a new runtime V1/V2 switch.
