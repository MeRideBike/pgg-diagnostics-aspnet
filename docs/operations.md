# Operations & Runbook

## Event ID Reference
| EventId | EventName | Level | Component | Meaning |
|---:|---|---|---|---|
| `1001` / `1011` | `RequestInfo` / `RequestInfoPretty` | `Information` | `RequestLogMiddleware` | Routine HTTP request (compact / pretty) |
| `1002` / `1012` | `RequestWarn` / `RequestWarnPretty` | `Warning` | `RequestLogMiddleware` | Slow, 4xx, or 5xx request (compact / pretty) |
| `1003` | `RequestError` | `Error` | `RequestLogMiddleware` | Unhandled exception in downstream pipeline (compact only) |
| `1004` | `RequestThreadPoolSnapshot` | `Information` | `RequestLogMiddleware` | Cooldown-gated ThreadPool snapshot (`workersUsed`, `workersMax`, `workersAvail`, `ioUsed`, `ioMax`, `threads`, `pending`) |
| `1005` | `RequestAborted` | `Information` | `RequestLogMiddleware` | Client disconnected (`OperationCanceledException` when `RequestAborted` signaled; status `499` if response not started) |
| `2001` | `PrettyObject` | Caller level | `LoggerPrettyExtensions` | JSON object payload (sanitized, capped 64 KiB; indentation governed by caller's `JsonTypeInfo<T>` or options) |
| `2101` | `ThreadPoolSnapshot` | `Information` | `ThreadWatchdog` | Periodic ThreadPool snapshot (`workersMin`/`workersMax`/`ioMin`/`ioMax`/`tpThreads`/`procThreads`/`pending`/`completed`) |
| `2102` | `ThreadPoolPressure` | `Warning` | `ThreadWatchdog` | Sustained `low_available_workers`, `injection_throttling_pressure`, or `no_available_workers` with pending work |
| `2103` | `ThreadPoolStarvation` | `Critical` | `ThreadWatchdog` | Sustained `no_available_workers` or `sustained_saturation_backlog` with pending work |
| `2104` | `ThreadWatchdogSampleFailed` | `Error` | `ThreadWatchdog` | Unexpected exception in watchdog sampling loop |
| `2105` | `ThreadWatchdogJoinTimeout` | `Warning` | `ThreadWatchdog` | Dedicated OS thread did not exit within 5s during shutdown (`cts` intentionally left undisposed to avoid `ODE`) |
| `2201` | `MemorySample` | `Information` | `MemoryWatchdog` | Periodic RSS / private / GC heap (`GC.GetTotalMemory(false)`) / threads / GC count snapshot |
| `2202` | `MemoryHighRss` | `Warning` | `MemoryWatchdog` | RSS `>=` `WarnRssMb` (rate-limited by `WarnCooldown`) |
| `2203` | `MemoryHighHeap` | `Warning` | `MemoryWatchdog` | Managed GC heap `>=` `WarnHeapMb` (rate-limited by `WarnCooldown`) |
| `2204` | `MemoryWatchdogSampleFailed` | `Warning` | `MemoryWatchdog` | Unexpected exception in memory sampling loop |
| `2301` | `RefreshTaskStarting` | `Information` | `UniversalRefresher` | Refresh task loop starting (logs `interval` and `initialDelay` = `InitialDelay + jitter`; first run fires after `+ Interval`) |
| `2302` | `RefreshTickSkipped` | `Warning` | `UniversalRefresher` | Tick skipped because prior run is still in progress |
| `2303` | `RefreshTickSucceeded` | `Debug` | `UniversalRefresher` | Tick completed successfully with duration (`ms`) |
| `2304` | `RefreshTickFailed` | `Error` | `UniversalRefresher` | Tick threw an exception; backoff window scheduled (saturated to `DateTimeOffset.MaxValue`) |
| `2305` | `RefreshLoopFailed` | `Error` | `UniversalRefresher` | Refresh loop terminated unexpectedly (isolated from sibling tasks) |
| `2306` | `DuplicateRefreshTaskName` | `Warning` | `UniversalRefresher` | Multiple registered tasks share the same `Name` |

> **Structured key notes:** `RequestLogMiddleware` text template prints `durMs=` while structured key is `{ElapsedMs}` (`double`); `EventId 1004` prints `threads=` while `2101` prints `procThreads=`; `EventId 2303` emits `ElapsedMs` as `long` (`0` for sub-ms runs).

## Non-Goal: Metrics & Health Endpoints
This library emits `ILogger` events only. It does **not** register `System.Diagnostics.Metrics` meters, OpenTelemetry exporters, or `IHealthCheck` endpoints. Configure log-based alerts on `1003`, `2102`, `2103`, `2104`, `2105`, `2202`, `2203`, `2204`, `2304`, and `2305` (and enable `LogLevel.Debug` only when diagnosing `2303`).

## Recommended Middleware Ordering
```text
UseForwardedHeaders()        # Preferred single proxy-header authority when available
  -> UseExceptionHandler()   # Catches rethrown exceptions after RequestLogMiddleware logs 1003
  -> correlation scope       # Adds corrId/accountId scopes to all request logs (1001-1012)
  -> UsePggRequestLogging()  # Keep TrustForwardedHeaders = false when UseForwardedHeaders() is active
  -> UseCors()
  -> UseAuthentication()
  -> UseAuthorization()
```
- Placing `UsePggRequestLogging()` after (inside) `UseExceptionHandler()` logs unhandled exceptions as `1003` Error (with stack trace) before `UseExceptionHandler()` writes the 500 response; placing it before (outside) logs the rewritten 500 response as `1002` Warning (no exception).
- Placing `UsePggRequestLogging()` before `UseAuthentication()` still reads `context.User` in `finally`/`catch` for authenticated downstream requests, and also captures `401` rejections (logging `"anon"` if auth short-circuits earlier).

## Deployment & Proxy Checklist
- Keep `TrustForwardedHeaders = false` unless your service sits strictly behind a reverse proxy or load balancer. Prefer ASP.NET Core `UseForwardedHeaders()` as the single authority.
- When `TrustForwardedHeaders = true`:
  - Always populate `TrustedProxies` with proxy IPs/CIDRs (empty list throws `InvalidOperationException` unless `AllowAnyProxy = true`; whitespace-only or invalid entries throw `FormatException`).
  - Set `ForwardedHeaders` **only** to the header(s) your proxy overwrites/strips (default: `XForwardedFor`).
  - Set `ForwardLimit` to the exact count of trusted proxy hops appending to `X-Forwarded-For` / `Forwarded` (default: `1`).
- Leave `UseAnsiColors = false` in container/JSON/file log collectors; enable only for interactive local terminals.
- Note runtime support: Microsoft ended `.NET 8` support on **November 10, 2026**. Target `net10.0` LTS for new deployments.

## PII, Redaction & Retention
- Query strings, `Authorization`, and `Cookie` headers are **never** logged.
- Request logs **do** emit client `Ip`, `Path` (watch routes containing tokens like `/confirm/{token}`), `User` (falls back to `Identity.Name`, often an email/username), and truncated `Ua` (up to 40 chars for non-major agents).
- `LoggerPrettyExtensions.LogObject` logs whatever properties exist on the passed object — never pass unredacted secrets, tokens, or sensitive PII, and avoid `UnsafeRelaxedJsonEscaping`.
- Set log retention policies appropriate for IP addresses and user identifiers (e.g., 14–90 days for diagnostic logs).

## Graceful Shutdown & Failure Behavior
- **`ThreadWatchdog`**: `StopAsync` honors caller cancellation and waits up to 5s for `PGG.ThreadWatchdog` to exit before disposing `CancellationTokenSource` (logs `2105` on timeout). Note that a blocking `ILoggerProvider` (e.g., stalled stdout pipe) can block even the dedicated watchdog thread during emission and trigger `2105`.
- **`UniversalRefresher`**: Stops scheduling new ticks immediately on shutdown and awaits in-flight `IRefreshTask` runs (bounded by `HostOptions.ShutdownTimeout`, default 30s). Ensure tasks honor `cancellationToken` and do **not** block synchronously before their first `await`.
- **`AddRefreshTask<TTask>` lifetime**: Tasks are registered as **singletons** — never constructor-inject scoped services (e.g., `DbContext`); resolve them from `scopedServices` inside `ExecuteAsync`.
- **Common Failure — `2103` Starvation**: Look for sync-over-async (`.Result`, `.Wait()`, `.GetAwaiter().GetResult()`), blocking database/HTTP calls, or unbounded CPU loops; correlate with `2101` (`pending`, `workersMin`, `tpThreads`) and `1004` snapshots.
- **Common Failure — `2302` Repeated Skips**: Task duration exceeds `Interval`; increase `Interval`, optimize the work, or enforce per-tick timeouts via `cancellationToken`.
- **Rollback**: Remove `UsePggRequestLogging()` / `Add*Watchdog()` / `AddPggSpacerConsole()` calls or pin the prior release package version from GitHub Releases after verifying `SHA256SUMS.txt` and `gh attestation verify`.

## Adopting in Existing Apps (Migration Notes)
When migrating from legacy in-tree diagnostic helpers:
1. Update `using` namespaces to `PGG.Diagnostics.AspNetCore.{Logging,Threads,Memory,Middleware,Tasks}` and rename `SpacerConsoleFormatter.Name` -> `SpacerConsoleFormatter.FormatterName`.
2. Switch `AddHostedService<...>()` calls to `AddThreadWatchdog()`, `AddMemoryWatchdog()`, `AddUniversalRefresher()`, and `AddRefreshTask<T>()`.
3. Use `AddPggSpacerConsole(section)` if binding `appsettings.json` (the delegate overload does not auto-bind config sections).
4. Move any scoped DI dependencies out of `IRefreshTask` constructors into `scopedServices.GetRequiredService<T>()` inside `ExecuteAsync`, and remove obsolete keys such as `EnableRequestSnapshot`.
5. Update any log queries/alerts from `Rss`/`Priv`/`Heap`/`"MemWatch failed"` to `RssMb`/`PrivMb`/`HeapMb`/`EventId 2204`, and set `UserClaimTypes` explicitly if custom claim order (e.g., `["accountId", "aid", ...]`) is required.
6. Keep `TrustForwardedHeaders = false` when `UseForwardedHeaders()` is already wired upstream; sanitize any untrusted headers (e.g., `X-Correlation-Id`) at ingress even though `SpacerConsoleFormatter` now sanitizes scopes.
