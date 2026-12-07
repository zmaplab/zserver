# Errors and protocol boundaries

`src/ZServer.API/Filters/GlobalExceptionFilter.cs` is the HTTP exception boundary: it logs failures and returns a response with trace ID. `src/ZServer.Interfaces/ServerException.cs` and `src/ZServer.Interfaces/ServerExceptionReport.cs` represent server/OGC failures across the grain boundary. Do not catch and ignore a missing required Layer, invalid style, unreadable Source, or failed required group member.

Validate request parameters, referenced resources and backend capabilities before drawing. Keep protocol errors distinct from internal failures; never return successful but partial imagery for missing required members. Report configuration validation failures against the candidate version without replacing the active snapshot. Preserve the public OGC response shapes and existing endpoint routes unless the V2 specification explicitly changes behavior.

Do not expose connection strings, raw filters, credentials or internal resource existence in errors. Pass cancellation through async I/O and release request resources on error. The current global filter writes/logs a result twice; do not duplicate this pattern in new code.
