# Architecture

`PGG.Diagnostics.AspNetCore` is a lean, zero-external-NuGet-dependency ASP.NET Core diagnostics toolkit targeting `net10.0` (LTS primary) and `net8.0` (legacy compatibility). It depends solely on the shared `<FrameworkReference Include="Microsoft.AspNetCore.App" />` framework — never EF Core, Serilog, OpenTelemetry SDKs, or application domain models.

```mermaid
flowchart TD
    Host["ASP.NET Core Host / Web API"]
    Host --> Req["RequestLogMiddleware (sampling, IPv6-safe IP, CRLF sanitization, slow/5xx escalation)"]
    Host --> Fmt["SpacerConsoleFormatter (category trim, scopes, k=v reflow, optional ANSI/spacer)"]
    Host --> TW["ThreadWatchdog (dedicated OS Thread — immune to ThreadPool starvation)"]
    Host --> MW["MemoryWatchdog (PeriodicTimer + disposed Process handle + RSS/heap thresholds)"]
    Host --> UR["UniversalRefresher (per-task PeriodicTimer, jitter, AsyncServiceScope, skip-overlap)"]

    Req --> TS["ThreadStats.Capture (zero-alloc Snapshot, disposed Process handle)"]
    TW --> TS
    UR --> Tasks["IRefreshTask implementations"]
```

## Design Principles

1. **Zero external NuGet dependencies:** Uses only `Microsoft.AspNetCore.App` shared framework APIs; EF Core helpers are intentionally excluded.
2. **Fail-closed proxy trust:** `RequestLogOptions.TrustForwardedHeaders` defaults to `false`; even when enabled, optional `TrustedProxies` (IP/CIDR via `System.Net.IPNetwork`) restricts header trust to known reverse proxies.
3. **Log-injection resistance:** Untrusted request fields (`Path`, `Method`, `User-Agent`, `User`, and `LogObject` titles) strip ASCII control characters and enforce length caps before emission.
4. **Watchdog independence:** `ThreadWatchdog` executes on a dedicated background OS `Thread` (`IsBackground = true`, `WaitHandle.WaitOne`) rather than `Task.Delay`, so real ThreadPool starvation cannot stall or blind starvation alerts.
5. **Deterministic lifecycle & disposal:** `Process` handles (`ThreadStats`, `MemoryWatchdog`), `PeriodicTimer` instances (`MemoryWatchdog`, `UniversalRefresher`), options reload tokens (`SpacerConsoleFormatter`), and `CancellationTokenSource` (`ThreadWatchdog`, joined before dispose) are disposed cleanly. `UniversalRefresher` creates a fresh `AsyncServiceScope` per tick and awaits in-flight runs during graceful shutdown.
6. **AOT & trimming discipline:** Builds with `IsTrimmable=true` and `IsAotCompatible=true`; reflection-based overloads (`LogObject` without `JsonTypeInfo<T>`, `AddPggRequestLogging(IConfigurationSection)`) are explicitly annotated with `[RequiresUnreferencedCode]` / `[RequiresDynamicCode]`.

## Thread Safety & Ownership

| Component | Thread Safety |
|---|---|
| `ThreadStats.Capture` | Thread-safe static helper |
| `SpacerConsoleFormatter` | Thread-safe; options swap atomically on reload |
| `LoggerPrettyExtensions.LogObject` | Thread-safe stateless extensions |
| `RequestLogMiddleware` | Thread-safe (`Interlocked` sampling counter; immutable parsed proxy arrays) |
| `ThreadWatchdog` | Single dedicated OS thread owns streak state; lifecycle lock guards `StartAsync`/`StopAsync` |
| `MemoryWatchdog` | Single `BackgroundService` loop |
| `UniversalRefresher` | One timer loop per `IRefreshTask`; single in-flight run per task; isolated `AsyncServiceScope` per tick |

## Architectural Decisions

See [`docs/adr/`](adr/README.md) for recorded decisions and tradeoffs.
