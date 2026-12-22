# ZMap - Core Mapping Library

ZMap contains the V2 configuration and runtime models, source and rendering contracts, OGC types, styles, spatial operations and feature model.

- `Model/` defines configuration models; `Runtime/` contains immutable runtime layers.
- `Source/` defines `ISourceProvider` and vector, raster and tile Readers. Provider implementations live in `ZMap.Source.*`.
- `Style/` contains style rules and symbolizers; `SLD/` contains the SLD model.
- `Rendering/` defines the image backend contract. Skia drawing lives in `ZMap.Renderer.SkiaSharp`.
- `Ogc/`, `Infrastructure/` and `Indexing/` contain protocol types and spatial helpers.
- `Feature` wraps NetTopologySuite geometries. The server's runtime protocol services and `RenderService` live in `ZServer`.

Preserve snapshot ownership, cancellation and resource disposal when changing source or rendering contracts.
