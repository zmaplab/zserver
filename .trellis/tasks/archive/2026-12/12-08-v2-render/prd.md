# V2 request-owned image rendering

## Goal

Make image render state and resources request-owned while retaining `Map.GetImageAsync` and the SkiaSharp/`IGraphicsService` path (`V2/模型设计.md:1012,1030-1070`).

## Requirements

- E1: RenderContext owns per-call target, reader sessions, temporary state and cancellation; no Layer/Source/Style stores mutable request output or resolves services from `HttpContext`.
- E2: Verify the selected image backend supports every published style effect and output format; reject unsupported combinations before publication/request instead of silently dropping effects.
- E3: Preserve group/layer/rule/symbol order, clipping, alpha and source bounds. A failed or cancelled render does not cache or return a successful partial image.
- E4: Render path works through HTTP, grain and background/no-HTTP entry points with the same snapshot and deterministic disposal.

## Acceptance Criteria

- [ ] Image tests compare relevant pixels/order/alpha against legacy fixtures and assert an unsupported format/effect is rejected.
- [ ] Concurrent/cancelled render tests verify snapshot version consistency and disposal, with no shared-canvas mutation or leaked streams.
- [ ] Targeted rendering tests and review pass; render-owned changes are committed separately.

## Out of Scope

Second image backend, eager render command lists, RenderPlan, MVT encoding.
