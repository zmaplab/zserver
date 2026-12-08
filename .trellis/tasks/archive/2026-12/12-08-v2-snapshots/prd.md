# V2 atomic publication snapshots

## Goal

Publish complete, immutable versioned resource graphs rather than exposing independently refreshed stores (`V2/模型设计.md:899`).

## Requirements

- P1: Build a candidate from compatible old/new configuration, resolve references, compile expressions, validate styles, ownership, source capabilities, Layer `Name` global uniqueness and necessary resources before one atomic swap.
- P2: Retain the last healthy snapshot on failed refresh and report location/version; first boot without a valid candidate is unready rather than half-published.
- P3: Each render/query pins exactly one version until completion. Old reader/pool/file/HTTP resources outlive in-flight leases and are disposed once no longer referenced.
- P4: Domain/config objects are not tied to `HttpContext` or an HTTP scoped service; DI registration remains at the host boundary.

## Acceptance Criteria

- [ ] Tests cover invalid/missing reference and duplicate names across groups, failed refresh, successful N-to-N+1 swap, and a long-running N request finishing consistently after N+1 publication.
- [ ] Initial failure never publishes partial capabilities; release/disposal is correct on cancellation and failed candidate validation.
- [ ] Targeted config/store tests and review pass; snapshot-owned changes are committed separately.

## Out of Scope

Cross-process atomic distributed cutover and a runtime V1/V2 switch.
