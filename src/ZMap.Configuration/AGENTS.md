# ZMap.Configuration - Configuration Semantics

`ZMap.Configuration` owns the meaning of configuration documents. ZServer must not re-parse `sourceSecurity`, `provider`/`type`, `file`/`uri`, source references or partial recovery JSON structure.

## Normalization Pipeline

`ConfigurationNormalizer.Normalize(configurations, providers)` is the single semantic entry point:

1. Legacy layer source overrides are normalized and unreferenced sources are removed (`LegacyLayerSourceNormalizer`).
2. `sourceSecurity.allowedFileRoots` / `allowedRemoteEndpoints` (or legacy inference) are resolved and validated into `SourceFilePolicy` / endpoint whitelist.
3. Source declarations are resolved against registered providers into `NormalizedSource` entries: provider id, storage kind, `FileSourceDefinition`, URL and resolved file dependency paths.
4. Layer-to-source references are recorded in `NormalizedConfiguration.LayerSources`.
5. Legacy override error mapping remains in `NormalizedConfiguration` for model validation diagnostics.

Callers consume `NormalizedConfiguration` rather than raw JSON:

- `ConfigurationFingerprintService` hashes normalized file dependencies only (unreferenced sources no longer trigger snapshot rebuilds/cache-version changes).
- `ConfigurationModelStore.BuildAsync(NormalizedConfiguration, ...)` and `SourceCatalogStore.BuildAsync(NormalizedConfiguration, ...)` build the validated model/catalog without re-normalizing or re-deriving security/file semantics.
- `PartialConfigurationRecovery.TryExclude` removes failed sources/layers/groups and returns a reduced `NormalizedConfiguration`; ZServer only decides whether recovery is allowed and which sources are unavailable.

## Component Notes

- `ConfigurationModelStore` orchestrates legacy SLD parsing, style/layer graph building and model validation over normalized documents. `SourceCatalogStore` consumes normalized source semantics and provider descriptors (including aliases/default file formats) rather than constructing providers; the final `ConfigurationModel` is mapped to Engine-facing runtime contracts by the candidate layer (`ZServer.Configuration.Publication.RuntimeSnapshotDefinitionFactory`).
- `SourceCatalogStore` performs secret resolution, source definition validation/discovery and provider ownership; it consumes normalized file policy/definitions where available.
- `Stores/GridSetStore.cs` and `Stores/StyleRuleStore.cs` build grid sets and legacy style rules.
- `Migration/` contains legacy source/style/SLD conversion helpers; old SLD XML models remain in `ZMap.SLD` for compatibility and are consumed here.
- `Recovery/PartialConfigurationRecovery.cs` owns partial-source failure isolation semantics.

Keep raw-config parsing changes in this project and add tests here/ZServer.Tests through the `NormalizedConfiguration` boundary.
