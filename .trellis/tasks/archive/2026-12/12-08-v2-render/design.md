# Request-owned image render design

## Execution

Retain `Map.GetImageAsync`, existing Source/Layer/Renderer flow, and `IGraphicsServiceProvider` as an initial per-request target factory. `RenderRequest` carries validated selections and immutable settings; `RenderContext` owns target, coordinate transformation, reader sessions, transient evaluation buffers and cancellation. One render pins one publication version; its target/temporary native resources are never shared between renders or attached to an HTTP Scoped service.

`Map` validates the output size itself (`RenderLimits`: positive dimensions, 4096 px per edge,
4096×4096 total pixels) so grain and background callers cannot bypass the WMS parameter checks.

## Capabilities and output

The deployed image backend declares only capabilities that are actually consumed by the request
path: supported output media types and which of them can carry transparency. Static style/effect
support is not redeclared: candidate publication validates it with the renderer's existing rules
(`StyleGroupStore`/`SldStore`), and runtime dynamic values that the renderer cannot express throw
`UnsupportedRenderingEffectException`.

Format handling is centralized in `ImageFormats`: legacy aliases (`image/png8`,
`image/png; mode=8bit`, `image/png; mode=24bit` → `image/png`; `image/jpg` → `image/jpeg`) are
normalized case-insensitively, unknown parameters are rejected. Capability checks, encoder
selection, cache extensions and the HTTP `Content-Type` all use the same normalized media type.
WMS transparent requests still require an alpha-capable format; WMTS tiles render alpha-capable
formats (png/webp) transparent and opaque formats (jpeg) on the white background, and WMTS
capabilities advertise every supported format instead of a fallback that would later be rejected.

Preserve group/layer/rule/symbol drawing order, clipping, background/alpha and image encoding. Only transfer successful output-stream ownership to the response; error/cancellation closes temporary resources, removes empty cache directories and never caches partial output.

## Integration

Host DI selects the existing backend, not a request-provided backend name. Rendering works from Grain or background call sites without `HttpContext`. A second backend factory/interface extraction and MVT-specific encoder are deferred; avoid introducing them solely to rename existing Skia objects.

Error classification: the protocol layer maps `ImageFormatNotSupportedException` to `InvalidFormat`
and `UnsupportedRenderingEffectException` to `OperationNotSupported`. Other `NotSupportedException`
instances (data source type, resource scheme, BCL limitation) and all other failures stay
`InternalError`.
