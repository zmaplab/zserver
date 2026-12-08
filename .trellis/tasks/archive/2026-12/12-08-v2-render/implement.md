# Render implementation plan and verification record

Prerequisites: source readers, snapshot leases and request LayerSelections.

Initial audit: `Map.GetImageAsync` creates and disposes a graphics service per
call, but the `Map` retains mutable layers and settings, `AddLayers` loads
layers before rendering, and the rendering API currently has no cancellation
token. It returns `Stream.Null` for an invalid extent or missing graphics
service; callers must distinguish these failures from successful output.
Source-task review confirmed that the actual render chain calls readers without
a cancellation token, and raster/tile interfaces currently lack cancellation
parameters. Propagate request cancellation to the reader and release request
resources when it fires.

1. [x] Trace `Map.GetImageAsync`, `IGraphicsServiceProvider`, Skia native resource ownership and existing render tests.
2. [x] Add RenderRequest/RenderContext only where needed for request-local target/readers/evaluation/cancellation; keep host DI outside domain objects.
3. [x] Declare and validate existing backend output/symbol capabilities without speculative second-backend implementation.
4. [x] Ensure success transfers stream ownership, while exception/cancellation disposes context and prevents partial-success caching.
5. [x] Add fixture-based pixel/order/alpha, unsupported-capability, concurrent draw, cancellation and non-HTTP entry tests.
6. [x] Run render-focused tests and `dotnet build ZServer.sln`; review, commit render-owned files and archive.

## Follow-up decisions (review round 2)

### P1.1 Format compatibility (`ImageFormats`)

- New `ZMap.ImageFormats.TryNormalize` centralizes alias handling:
  `image/png8`, `image/png; mode=8bit`, `image/png; mode=24bit` → `image/png`;
  `image/jpg` → `image/jpeg`; media type and parameter names/values are
  case-insensitive. Unknown parameters (`foo=bar`, `mode=16bit`) return false.
- `ImageBackendCapabilities.SupportsFormat` / `SupportsTransparentBackground`
  normalize before matching, so compatibility mode no longer returns true for a
  parameterized format that the backend would reject.
- `Map` normalizes once and passes the canonical media type to the backend;
  `WmsService`/`WmtsService` normalize before capability checks, cache keys and
  encoding, and return the canonical type via the new `MapResult.ContentType`.
  WMS controller, `WMSGrain`, `WMTSGrain` and WMTS/XYZ controllers use that
  value (fallback: normalized controller input), so `Content-Type` always
  matches the encoded bytes (`image/jpg` response is `image/jpeg`).
- `Utility.GetImageExtension` normalizes too, so cache files for aliases use
  `.png` / `.jpeg` instead of the fallback extension.
- Capability documents advertise only canonical formats (`image/png`,
  `image/jpeg`, `image/webp`), never the aliases.

### P1.2 WMTS/XYZ JPEG

- `WmtsService.GetTileAsync` no longer rejects non-alpha formats. The viewport
  is transparent exactly when the backend declares the format alpha-capable;
  otherwise the existing `GraphicsServiceProvider.ResolveBackground` fills white
  (WMTS/XYZ have no BGCOLOR parameter). PNG/WebP keep transparent tiles.
- WMTS capabilities advertise every declared format (JPEG included) instead of
  filtering to transparent-only formats.
- WMS `TRANSPARENT=true` + `image/jpeg` still returns `InvalidFormat` because a
  transparent response cannot be encoded as JPEG.

### P1.3 Error classification

- New `UnsupportedRenderingEffectException` (derives from `Exception`, not
  `NotSupportedException`) is the only render failure mapped to
  `OperationNotSupported`.
- Skia renderers throw it for unsupported effects **and** dynamic invalid
  values: fill translation, line pattern/translation/gap/offset/gradient,
  invalid line cap/join/dash array, text translation/radius/weight/style,
  invalid text transform/alignment, raster color adjustments and raster
  opacity outside [0,1].
- Data-source type (`RasterRender` image type, ShapeFile filtering), resource
  URI scheme/shape and BCL `NotSupportedException` keep the default
  `InternalError` mapping. The broad `catch (NotSupportedException)` was removed
  from `WmsService`/`WmtsService`.
- Test `WmsKeepsNonEffectNotSupportedAsInternalError` locks the distinction.

### P1.4 Skia native ownership

- `SKData.AsStream(streamDisposesData: true)` transfers encoding-buffer
  ownership to the returned stream; success, failure and cancellation all
  release it deterministically. Empty-stream failure paths in `Map` dispose the
  stream before throwing.
- `GetImage(ct)` no longer has unreachable code: encode, dispose on cancellation,
  then `ThrowIfCancellationRequested`. Remarks state that synchronous encoding is
  not interruptible and cancellation is observed before/after.
- `Dispose` releases the canvas before the bitmap.

### P1.5 Capabilities consistency

- WMTS no longer falls back to advertising `AdvertisedFormats[0]` when no format
  is transparent-capable; all declared formats are advertised and servable. An
  empty advertised list returns an explicit `InternalError` instead of emitting
  an unusable capability document.
- Compatibility-mode `SupportsFormat` validates parameters first; unknown
  parameters never reach the backend as a "supported" format.

### P2.6 Render size limits

- New `ZMap.RenderLimits` (`MaxWidth=MaxHeight=4096`,
  `MaxPixels=4096*4096`) is shared by `Map.GetImageAsync` and
  `ParameterValidator` (GetMap and GetFeatureInfo).
- `Map` rejects non-positive width/height and over-limit sizes with
  `ArgumentException` before creating a native bitmap.
- WMS/WMTS parameter validation rejects NaN/Infinity BBOX components and
  enforces the total pixel budget.
- Compatibility note: custom WMTS grid sets whose configured tile size exceeds
  4096 px now fail rendering; no such configuration exists in the repository.

### P2.7 Removed unconsumed capability fields

- Deleted `ImageBackendCapabilities.StyleTypes`, `UnsupportedEffects` and
  `SupportsStyleType`. They were only read by tests; publication continues to
  validate static styles/effects through `StyleGroupStore` and `SldStyleVisitor`.
- `GraphicsServiceProvider.SkiaCapabilities` now declares only
  `Formats` + `TransparentFormats`; design and comments updated.
- `PublicationRejectsUnsupportedEffectsAndConstants` now asserts only real
  publication rejections (sprite, raster hueRotate, line gapWidth), removing the
  "two hard-coded constants agree" pseudo-coverage.

### P2.8 Protocol tests added

`src/ZServer.Tests/RenderOutputCompatibilityTests.cs`:

- `WmsAcceptsLegacyAliasesWithMatchingContentType`: png8 / mode=8bit / mode=24bit
  / IMAGE/PNG8 / image/jpg; asserts `ContentType` and PNG/JPEG signature.
- `WmsRejectsUnknownFormatParameters`: no layer selection occurs.
- `WmsTransparentFalseFillsBackgroundColor`: BGCOLOR pixels and transparent
  pixels decoded from real Skia output.
- `WmtsEncodesJpegOnOpaqueWhiteBackground`: image/jpeg + image/jpg, FFD8 bytes,
  white opaque pixel, `.jpeg` cache extension.
- `XyzEquivalentRequestEncodesOpaqueJpeg`: EPSG:3857 + tile 0/0/0 (XYZ mapping).
- `WmtsKeepsTransparentFormatsTransparent`: WebP tile alpha stays 0.
- `WmtsCapabilitiesAdvertiseOpaqueFormats` / `WmsCapabilitiesAdvertiseAllSupportedFormats`.
- `WmsRejectsNonFiniteBoundingBoxAndOversizedImage` (GetMap + GetFeatureInfo).
- `MapRejectsInvalidViewportSizeAndPixelBudget`.
- `WmsGrainReturnsCanonicalContentTypeForAliases`: non-HTTP grain entry.

`RenderRequestTests` additionally asserts that a cancelled WMTS request creates
no version cache directory, and `CancelledCacheWriteLeavesNoPartialFile` expects
the empty directory to be removed. `WmtsService.WriteCacheAsync` now creates the
cache directory only when writing, deletes the temp file, removes the empty leaf
directory on failure/cancel, and retries once if a concurrent cleanup removed the
directory.

### P2.9 COG/GDAL cancellation honesty

- `COGGeoTiffSource.LoadAsync(CancellationToken)` added: cancellation is checked
  before and after the synchronous TIFF header parse; remarks state the parse is
  not interruptible.
- `RasterSource` gained a virtual `LoadAsync(CancellationToken)` (same pattern as
  `VectorSourceBase`); `GDALSource` overrides it to check cancellation on entry
  and documents that metadata is read in the constructor.
- GDAL `GetImageAsync(extent, ct)` and COG `GetImageAsync(..., ct)` docs state
  native reads/decodes are not interruptible; cancellation is observed before,
  after and around cache writes.

## Verification evidence

Environment: macOS arm64, .NET SDK as pinned by `global.json`; date 2026-12-08.

Commands and results:

```text
dotnet build ZServer.sln -c Debug -v q --nologo      -> Build succeeded
dotnet build ZServer.sln -c Release -v q --nologo    -> Build succeeded
dotnet test src/ZServer.Tests/ZServer.Tests.csproj -c Debug
  -> Failed: 2, Passed: 309, Skipped: 4, Total: 315
dotnet test src/ZServer.Tests/ZServer.Tests.csproj -c Release --no-build
  -> Failed: 2, Passed: 313, Skipped: 4, Total: 319 (run 1 had an additional
     flake: ConfigurationSnapshotsTests.CancellingDatabaseHandshakeDiscardsCandidate;
     it passed alone and the full suite passed on rerun)
```

Both failing tests are pre-existing and environment-bound, reproduced at clean
HEAD `30d489c` in a temporary worktree:

- `SocoStoreProviderTests.GetConfiguration` requires `ZSERVER_CONFIG_ADDR` and a
  reachable remote configuration/DB (HEAD run: Npgsql connect timeout to a
  private address).
- `SocoStoreProviderTests.JsonFormate` asserts `List<JObject> is JObject`, which
  can never be true (HEAD run fails identically).

Focused suites (all green, 91 tests):

```text
dotnet test ... --filter "RenderOutputCompatibilityTests|RenderRequestTests|StyleSheetTests|
  WmtsTests|CapabilityDocumentTests|RenderingFailureTests|ParameterValidatorTests|WmtsCache"
  -> Passed: 91, Failed: 0
```

Render/cache suites after the final `WriteCacheAsync` change (44 tests): passed.

## Residual risks / recorded limitations (not code changes)

1. **Raster alpha model**: `RasterRender` uploads `ImageDataType.Pixels` as
   `SKAlphaType.Premul`, while GDAL/COG sources may produce straight alpha.
   Fully opaque imagery is unaffected, but semi-transparent sources can be
   darkened. Pre-existing issue, out of scope here.
2. **Orleans cancellation**: cancellation is cooperative. By default the caller
   does not await silo acknowledgement, and a `ResponseTimeout`-induced
   `OperationCanceledException` is not distinguishable from a client abort, so it
   surfaces as `InternalError`. Documented for operators in
   `docs/cn/07-部署手册与用户手册.md` Q11 and
   `docs/en/07-Deployment-and-User-Manual.md` §8.8: size `ResponseTimeout` for
   long renders and do not treat every `InternalError` as a render bug.
3. **External backend degradation**: a third-party `IGraphicsServiceProvider`
   that does not implement `Create(width, height, Viewport)` ignores
   `TRANSPARENT`/`BGCOLOR`, and a backend that does not override
   `GetImage(..., CancellationToken)` cannot interrupt encoding. Both keep legacy
   behavior via default interface implementations; documented in
   `docs/cn/03-详细设计.md` §1.1 and in the `IGraphicsService` remarks.
4. **Backend that misdeclares formats**: in compatibility mode any parseable
   media type is accepted; if such a backend then throws
   `NotSupportedException` from `GetImage`, the response is `InternalError`
   (only `ImageFormatNotSupportedException`/`UnsupportedRenderingEffectException`
   are client errors). Backends should declare `Formats`.
5. **Cache digest vs alias**: request entry normalizes aliases before computing
   WMTS/XYZ grain keys and cache keys, so aliases share cache entries. Direct
   library calls to `Utility.GetWmtsPath` with an unnormalized alias still hash
   the alias (extension is normalized); HTTP entry points do not.
6. **HTTP end-to-end coverage**: format/background/JPEG/cancellation assertions
   run through the real WMS/WMTS services, Skia encoder and the Orleans WMS grain
   (non-HTTP entry). No new `WebApplicationFactory` HTTP test was added because
   the only host fixture depends on deployment `conf/*.json` content that this
   task must not read, print or commit; the existing `ApiTests` smoke test is
   unchanged.
7. **Size limit compatibility**: `Map` now enforces the 4096 px edge limit for
   all callers (grain, background, console), not only WMS. A custom WMTS grid set
   with a tile size above 4096 px would now fail with an explicit
   `ArgumentException` instead of attempting an oversized native allocation.
