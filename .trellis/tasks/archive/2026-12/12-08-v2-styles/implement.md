# Style implementation plan

1. [x] Inspect all existing dirty style/render/tests diffs, staged deletion and current `dotnet build`/targeted test failures; record ownership before any edit.
2. [x] Stabilize stateless compiled expressions and `StyleValue<T>` plus symbol-specific evaluation; add missing XML docs and null/validation contracts.
3. [x] Introduce StyleSheet/Rule publication and convert cumulative legacy groups into ordered default Rules without changing pixels; reject non-equivalent cases with diagnostics.
4. [x] Cover ordinary/ElseRule, independent symbol conditions, visibility boundaries, concurrency, ordering and SLD import with focused unit/pixel tests.
5. [x] Run `dotnet test src/ZServer.Tests/ZServer.Tests.csproj --filter "FullyQualifiedName~Style"` and `dotnet build ZServer.sln`; investigate baseline failures separately.
6. [x] Apply Trellis check gate, review changed scopes, commit the inspected style-owned files and archive this child. Hand the style API and compatibility notes to `v2-snapshots`/`v2-selection`.

Validation: targeted style/raster tests 52 passed, 1 skipped; independent review
passed. The full test run passed 156, skipped 2 and retained the same 6 baseline
failures (WMTS service registration, Soco configuration and remote WMTS).
The solution build passed with the existing System.Drawing.Common NU1904 warning.
External `IGraphicsService` and `IRasterRender` implementations must implement
the new context-aware raster overloads.
Style implementation commit: `50453f5`.
