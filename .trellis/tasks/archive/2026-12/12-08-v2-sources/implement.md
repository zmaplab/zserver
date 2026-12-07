# Source implementation plan

Pre-implementation audit: `PostgreSource.BuildBaseSql()` omits `FROM` when
`Properties` is populated; its SQL cache is keyed only by mutable `Key`, and
the current predicate sanitizer is not a parameterized SQL parser. Cover these
paths when implementing dataset identity and query validation.

Prerequisite: style contracts stable enough for candidate validation; source work is otherwise independent.

1. [x] Inspect `SourceStore`, provider/connection usage and the old per-Layer override config examples; capture baseline tests.
2. [x] Define profile identity, bounded resource ownership, one-dataset SourceInfo and cancellable reader contracts without making Source mutable per request.
3. [x] Adapt legacy `sourceTable`/`sourceSRID` into independent dataset identities sharing the profile; report invalid conversions.
4. [x] Validate database identifier/predicate safety, file paths and remote HTTP boundary; use `IHttpClientFactory` and parameterized values.
5. [x] Add shared-profile/different-table, invalid-filter, disposal/cancellation and concurrency tests; state external PostgreSQL fixture requirements.
6. [x] Run `dotnet test src/ZServer.Tests/ZServer.Tests.csproj --filter "FullyQualifiedName~Source"` and `dotnet build ZServer.sln`, then review, commit source-owned files and archive.

Implementation commit: `a519665`. Independent review passed; source/cache
checks passed 30 tests and the GDAL policy regression passed one test. The
solution build passed. The full suite passed 177, skipped 2 and failed 5
(external WMTS and existing Soco configuration/assertion dependencies).
Real PostgreSQL integration and native GDAL concurrent pool stress could not
be verified in this environment. Allowed source directories and their
ancestors must remain trusted because path validation and library file opens
cannot be made atomic by the current provider APIs.
Cross-store publication and versioned rendered-image caches are handed to
snapshots; request-to-reader cancellation is handed to render. Assembly-level
test parallelism is disabled until static store isolation is addressed.
