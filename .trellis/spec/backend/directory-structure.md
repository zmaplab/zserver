# Backend layout

ZServer targets .NET 10 and separates protocol, domain, hosting, configuration, and Orleans contracts.

| Responsibility | Existing location | Example |
| --- | --- | --- |
| Layers, rendering contracts, OGC parsing and styles | `src/ZMap/` | `src/ZMap/VectorLayer.cs`, `src/ZMap/Ogc/Wms/WmsService.cs` |
| Image drawing | `src/ZMap.Renderer.SkiaSharp/` | `src/ZMap.Renderer.SkiaSharp/SkiaRenderer.cs` |
| Data-source implementations | `src/ZMap.Source.*/` | `src/ZMap.Source.Postgre/PostgreSource.cs` |
| JSON configuration and stores | `src/ZServer/Store/` | `src/ZServer/Store/LayerStore.cs` |
| Grain contracts and responses | `src/ZServer.Interfaces/` | `src/ZServer.Interfaces/WMS/IWMSGrain.cs` |
| Grain implementation and deployment | `src/ZServer.Grains/`, `src/ZServer.Silo/` | `src/ZServer.Grains/WMS/WMSGrain.cs` |
| HTTP entry and service registration | `src/ZServer.API/` | `src/ZServer.API/Program.cs`, `src/ZServer.API/Controllers/WMSController.cs` |
| Tests | `src/ZServer.Tests/` | `src/ZServer.Tests/LayerStoreTests.cs` |

New protocol behavior belongs in ZMap and the corresponding grain contract/implementation, not directly in an HTTP controller. Tile operations continue through Orleans. Configure services at the host boundary; shared Layer, Source and Style definitions must not depend on `HttpContext` or a service provider. Use file-scoped namespaces as in `src/ZServer/Store/SourceStore.cs`. The V2 target design is in `V2/模型设计.md`; it is not evidence that a feature already exists.
