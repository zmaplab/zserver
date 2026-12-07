# Style model design

## Current surface

Audit `src/ZMap/Style/`, `src/ZMap/VectorLayer.cs`, `src/ZMap.Renderer.SkiaSharp/`, `src/ZServer/Store/StyleGroupStore.cs` and existing dirty tests first. Existing `StyleValue<T>` and expression changes are work in progress, not an already accepted contract.

## Contracts and conversion

A Layer publishes ordered StyleSheet IDs and one default; each StyleSheet holds ordered Rules; each Rule holds ordered Symbolizers with independent local conditions. Convert each old cumulative `styleGroups[]` item into a Rule in the default composite, preserving group condition/visibility and per-style filter/visibility. Ordinary matching Rules all contribute; ElseRule applies only if no visible ordinary Rule matched. Keep compiled expressions immutable and evaluation values request-local. Config style identities and metadata remain available for diagnostics, even when several legacy groups form one default.

## Integration and risk

`v2-selection` will enforce direct Layer published-style errors and group fallback; do not implement request parsing twice here. Renderer dispatch can continue via current visitor/`IGraphicsService` while styles become declarative. Golden images and rule-hit tests are necessary because plausible code changes can alter drawing order or alpha without failing object-level unit tests. Treat untranslatable SLD constructs as errors; defer multi-pass drawing and dynamic stack syntax.
