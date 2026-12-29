# Operations & Runbook

## Event ID Reference
| EventId | Level | Component | Meaning |
|---:|---|---|---|
| `1001` / `1011` | `Information` | `RequestLogMiddleware` | Routine HTTP request (compact / pretty) |
| `1002` / `1012` | `Warning` | `RequestLogMiddleware` | Slow, 4xx, or 5xx request (compact / pretty) |
| `1003` | `Error` | `RequestLogMiddleware` | Unhandled exception in downstream pipeline |
| `1004` | `Information` | `RequestLogMiddleware` | ThreadPool snapshot attached to warn/error request |
| `2001` | Caller level | `LoggerPrettyExtensions` | Pretty-printed JSON object payload |
| `2101` | `Information` | `ThreadWatchdog` | Periodic ThreadPool snapshot |
| `2102` | `Warning` | `ThreadWatchdog` | Sustained low available workers with pending work |
| `2103` | `Critical` | `ThreadWatchdog` | Sustained zero available workers with pending work |
| `2104` | `Error` | `ThreadWatchdog` | Unexpected exception in watchdog sampling loop |
| `2201` | `Information` | `MemoryWatchdog` | Periodic RSS / private / GC heap / GC count snapshot |
| `2202` | `Warning` | `MemoryWatchdog` | RSS exceeded `WarnRssMb` |
| `2203` | `Warning` | `MemoryWatchdog` | Managed GC heap exceeded `WarnHeapMb` |
| `2204` | `Warning` | `MemoryWatchdog` | Unexpected exception in memory sampling loop |
| `2301` | `Information` | `UniversalRefresher` | Refresh task loop starting |
| `2302` | `Warning` | `UniversalRefresher` | Tick skipped because prior run is still in progress |
| `2303` | `Debug` | `UniversalRefresher` | Tick completed successfully with duration |
| `2304` | `Error` | `UniversalRefresher` | Tick threw an exception; backoff window scheduled |

## Deployment & Proxy Checklist
- Keep `TrustForwardedHeaders = false` unless your service sits strictly behind a reverse proxy or load balancer that strips/overwrites client-supplied forwarding headers.
- When `TrustForwardedHeaders = true`, always populate `TrustedProxies` with your proxy IP addresses or CIDRs (e.g., `["10.0.0.0/8"]`). Invalid CIDR strings fail fast with `FormatException` during middleware construction.
- Leave `UseAnsiColors = false` in container/JSON/file log collectors; enable only for interactive local terminals.

## Graceful Shutdown & Failure Behavior
- **`ThreadWatchdog`**: Cancels its dedicated `CancellationTokenSource` and waits up to 5 seconds for `PGG.ThreadWatchdog` to exit before disposing the token source.
- **`UniversalRefresher`**: Stops scheduling new ticks immediately on shutdown and awaits any in-flight `IRefreshTask` run before returning from `ExecuteAsync` (ensure tasks honor the supplied `CancellationToken`).
- **Common Failure — `2103` Starvation**: Look for sync-over-async (`.Result`, `.Wait()`, `.GetAwaiter().GetResult()`), blocking database/HTTP calls, or unbounded parallel CPU loops; inspect accompanying `1004` snapshots to correlate slow endpoints.
- **Common Failure — `2302` Repeated Skips**: Task duration exceeds `Interval`; increase `Interval`, optimize the query, or add internal batching/timeout via `cancellationToken`.
- **Rollback**: Remove `UsePggRequestLogging()` / `Add*Watchdog()` / `AddPggSpacerConsole()` calls or pin the prior release package version from GitHub Releases after verifying `SHA256SUMS.txt`.
