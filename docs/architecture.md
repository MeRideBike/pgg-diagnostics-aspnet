# Architecture

`PGG.Diagnostics.AspNetCore` is a lean, zero-external-NuGet-dependency ASP.NET Core diagnostics toolkit targeting `net10.0` (LTS primary) and `net8.0` (legacy compatibility). It depends solely on the shared `<FrameworkReference Include="Microsoft.AspNetCore.App" />` framework — never EF Core, Serilog, OpenTelemetry SDKs, or application domain models.

```mermaid
flowchart TD
    Host["ASP.NET Core Host / Web API"]
    Host --> Req["RequestLogMiddleware (sampling, right-to-left proxy trust, LogSanitizer, slow/4xx/5xx escalation, 499 aborts)"]
    Host --> Fmt["SpacerConsoleFormatter (dot-boundary trim, sanitized scopes/ex, O(n) k=v reflow, optional ANSI/spacer)"]
    Host --> TW["ThreadWatchdog (dedicated OS Thread — WorkersMax + WorkersMin backlog detection)"]
    Host --> MW["MemoryWatchdog (PeriodicTimer + disposed Process handle + RSS/heap thresholds + cooldown)"]
    Host --> UR["UniversalRefresher (per-task PeriodicTimer, jitter, AsyncServiceScope, loop fault isolation)"]

    Req --> TS["ThreadStats.Capture (zero-alloc Snapshot w/ min/max/avail, disposed Process handle)"]
    TW --> TS
    Req --> LS["LogSanitizer (C0/DEL/C1/ESC/CSI/U+2028/U+2029/bidi + surrogate-safe cap)"]
    Fmt --> LS
    UR --> Tasks["IRefreshTask implementations"]
```

## Design Principles

1. **Zero external NuGet dependencies:** Uses only `Microsoft.AspNetCore.App` shared framework APIs; EF Core helpers are intentionally excluded.
2. **Fail-closed proxy trust:** `RequestLogOptions.TrustForwardedHeaders` defaults to `false`. When `true`, `TrustedProxies` must be non-empty (unless `AllowAnyProxy = true`), only configured `ForwardedHeaders` (default `XForwardedFor`) are consulted, and `X-Forwarded-For` / RFC 7239 `Forwarded` are walked **right-to-left** using a bounded quote-aware scanner (no regex), failing closed on malformed/obfuscated tokens.
3. **Log-injection resistance:** Shared `LogSanitizer` replaces C0/DEL/C1 controls (including ESC `0x1B` and CSI `0x9B`), Unicode line/paragraph separators (`U+2028`/`U+2029`), and bidi override/isolate controls with spaces while preserving UTF-16 surrogate pairs on truncation. Applied across `RequestLogMiddleware`, `LoggerPrettyExtensions` (titles capped 256, JSON capped 64 KiB), and `SpacerConsoleFormatter` (messages, categories, multi-line scopes, and exceptions).
4. **Watchdog independence:** `ThreadWatchdog` executes on a dedicated background OS `Thread` (`IsBackground = true`, `WaitHandle.WaitOne`) rather than `Task.Delay`, detecting both `WorkersMax` exhaustion and realistic `WorkersMin` hill-climbing backlog pressure.
5. **Deterministic lifecycle & disposal:** `Process` handles (`ThreadStats`, `MemoryWatchdog`), `PeriodicTimer` instances (`MemoryWatchdog`, `UniversalRefresher`), options reload tokens (`SpacerConsoleFormatter`), and `CancellationTokenSource` (`ThreadWatchdog` when joined within 5s; logs `EventId 2105` on join timeout instead of disposing while still referenced) are managed deterministically. `UniversalRefresher` creates a fresh `AsyncServiceScope` per tick and awaits in-flight runs during graceful shutdown (bounded by `HostOptions.ShutdownTimeout`).
6. **AOT & trimming discipline:** Builds with `IsTrimmable=true` and `IsAotCompatible=true` (analyzer-verified). Reflection-based overloads (`LogObject` without `JsonTypeInfo<T>`, `AddPggRequestLogging(IConfigurationSection)`, `AddPggSpacerConsole(IConfigurationSection)`) are explicitly annotated with `[RequiresUnreferencedCode]` / `[RequiresDynamicCode]`.

## Thread Safety & Ownership

| Component | Thread Safety |
|---|---|
| `LogSanitizer` | Pure static helper (thread-safe) |
| `ThreadStats.Capture` | Thread-safe static helper (clamps `max - avail >= 0` against concurrent `SetMaxThreads`) |
| `SpacerConsoleFormatter` | `volatile` options swap on reload; safe with per-call `TextWriter` instances (as `ConsoleLogger` uses). Direct callers sharing one `TextWriter` across threads must synchronize externally. |
| `LoggerPrettyExtensions.LogObject` | Thread-safe stateless extensions |
| `RequestLogMiddleware` | Thread-safe (`Interlocked` sampling counter & snapshot cooldown; immutable parsed proxy arrays) |
| `ThreadWatchdog` | Single dedicated OS thread owns per-run `WatchState`; `_lifecycleLock` guards `_disposed`, `_thread`, `_cts`, and `_exitedTcs` |
| `MemoryWatchdog` | Single `BackgroundService` loop |
| `UniversalRefresher` | One timer loop per `IRefreshTask`; single in-flight run per task; isolated `AsyncServiceScope` per tick; top-level per-loop fault isolation |

## Architectural Decisions

See [`docs/adr/`](adr/README.md) for recorded decisions and tradeoffs.
