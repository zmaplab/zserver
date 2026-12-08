# Execution plan

The parent owns planning and final integration; do not `task.py start` the parent merely to implement a child. Start each child after the latest approved plan and its own review/context gate.

1. [ ] Audit existing dirty V2 work and capture baseline build/test results without discarding changes.
2. [ ] Complete `v2-styles` and its check/commit/archive.
3. [ ] Complete `v2-sources` and its check/commit/archive.
4. [ ] Complete `v2-snapshots` after style/source contracts stabilize; check/commit/archive.
5. [ ] Complete `v2-selection` using pinned snapshots; check/commit/archive.
6. [ ] Complete `v2-render` with pixel/disposal tests; check/commit/archive.
7. [ ] Complete `v2-integration` with protocol and operations review; check/commit/archive.
8. [ ] Run `dotnet build ZServer.sln` and `dotnet test src/ZServer.Tests/ZServer.Tests.csproj`; record external-service exclusions and remaining risks.
9. [ ] Review all first-version design scenarios and compatibility guide; stage only inspected files, commit final cross-child work and archive parent.

Rollback at every child boundary is a new corrective change or a previous released binary/config backup, never a destructive reset of the user's worktree. Keep task journals and commit IDs in task artifacts.
