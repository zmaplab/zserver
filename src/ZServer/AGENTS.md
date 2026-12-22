# ZServer - Configuration and Runtime

The server builds and publishes immutable runtime snapshots from configuration. Protocol services and rendering use a leased snapshot for each request.

- `Model/ConfigurationModelStore.cs` constructs configuration models.
- `Store/SourceCatalogStore.cs`, `GridSetStore.cs` and `StyleRuleStore.cs` load sources, grid sets and styles.
- `Runtime/` contains snapshot publication, layer selection and WMS/WMTS services.
- `Rendering/RenderService.cs` reads source Readers and draws through the image backend.
- `RefreshConfigService.cs` fingerprints configuration and publishes validated candidates.
- `ServiceCollectionExtensions.cs` registers server services.

Keep candidate failure atomic, hold snapshot leases throughout requests, and release readers and snapshot resources on success, failure and cancellation. Protocol authorization must precede cache access.
