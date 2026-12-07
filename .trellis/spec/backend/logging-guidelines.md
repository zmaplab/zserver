# Logging and diagnostics

`src/ZServer.API/Program.cs` configures Serilog (`builder.AddSerilog()`, `builder.Host.UseSerilog()`) and connects the ZMap logger factory. Store/source code uses `ILogger<T>` through `ZMap.Infrastructure.Log`; preserve this integration.

Use structured fields for snapshot version, published resource ID, protocol operation and trace ID. Example from `src/ZServer.API/Filters/GlobalExceptionFilter.cs`:

```csharp
logger.LogError(context.Exception, "请求异常 TraceId: {TraceId}",
    context.HttpContext.TraceIdentifier);
```

Log a failed candidate snapshot with its version and actionable field path; avoid per-feature info logs on high-volume tile paths. Never log credentials, remote authorization headers, unredacted connection strings or full user-controlled filters. `PostgreSource` has a sensitive SQL logging switch; that is not a default for V2.
