# Configuration Reference

## Options Reload Semantics & `IConfigurationSection` Overloads

- **Live reload (`IOptionsMonitor`):** Only `SpacerConsoleFormatterOptions` supports hot reload at runtime.
  - `AddPggSpacerConsole(Action<...>)` is AOT/trim-safe, overrides `Logging:Console:FormatterName` to `"spacer"`, and does **not** bind `appsettings.json` automatically.
  - `AddPggSpacerConsole(IConfigurationSection)` (reflection-annotated) binds the section and registers a change token source for live reload.
- **Startup snapshot (`IOptions`):** `RequestLogOptions`, `ThreadWatchOptions`, `MemoryWatchOptions`, and `UniversalRefresherOptions` are read at startup; changing them requires a host restart.
- **Array replacement behavior:** Both `AddPggSpacerConsole(IConfigurationSection)` and `AddPggRequestLogging(IConfigurationSection)` **replace** default string arrays when a non-empty array key is present in the section (preventing `ConfigurationBinder`'s default append trap; accidental scalar string values such as `"ExcludedPaths": "/custom"` or empty env vars are ignored rather than clearing defaults). Because the JSON configuration provider omits empty arrays (`[]`), use the `Action<T>` delegate overload to clear a default array to empty.

## `SpacerConsoleFormatterOptions`
| Property | Default | Notes |
|---|---|---|
| `ShowDate` | `false` | Adds `yyyy-MM-dd` prefix when no explicit format is set |
| `TimeFormat` | `null` | Overrides `TimestampFormat` and `ShowDate` (`InvariantCulture`); invalid formats fall back to default; trailing space auto-appended if absent |
| `TimestampFormat` | `null` *(BCL)* | Used when `TimeFormat` is null/whitespace (`InvariantCulture`); invalid formats fall back to default; trailing space auto-appended if absent |
| `UseUtcTimestamp` | `false` *(BCL)* | Set `true` for UTC timestamps (`HH:mm:ss'Z' `) |
| `TailSegments` | `1` | Last N dotted category segments (`<= 0` = full name) |
| `CategoryWhitelist` | `[]` | Exact or dot-boundary suffix category names always kept in full |
| `AddBlankSpacerLine` | `true` | Emits trailing blank line after each entry |
| `ContinuationIndentExtra` | `0` | Extra spaces after aligned header column (clamped `0..64`) |
| `NestedIndent` | `2` | Extra spaces for reflowed `k=v` pairs and forced chunks (clamped `0..64`) |
| `AutoMultilineKeyValues` | `true` | `O(n)` bracket-aware `k=v` reflow for single-line messages up to 16 KiB (any space-separated token containing `=` mid-token triggers reflow) |
| `AutoMultilineMinPairs` | `2` | Minimum `k=v` pairs to trigger reflow (clamped `>= 1`) |
| `ShowEventId` | `true` | Appends `[EventId]` to header |
| `IncludeScopes` | `false` *(BCL)* | Emits sanitized, capped (1024 chars), indented `=> <scope>` lines (`<scope-error>` if `scope.ToString()` throws) |
| `UseAnsiColors` | `false` | Opt-in ANSI color codes on the formatter's own level token only |
| `ForceMultilineCategories` | `[]` | Exact or dot-boundary suffix category list split on `ForceMultilineSeparators` |
| `ForceMultilineSeparators` | `[" - ", " | ", " • "]` | Separators for forced multiline split (uses earliest matching separator) |

## `RequestLogOptions`
| Property | Default | Notes |
|---|---|---|
| `SlowRequestMs` | `750` | Duration threshold (ms) for Warning escalation (`<= 0` disables slow escalation) |
| `SampleEveryN` | `20` | Routine `< 400` excluded-path sampling (`1` logs all, `20` logs 1 in 20, `<= 0` disables) |
| `LogThreadPoolSnapshot` | `true` | Appends `EventId 1004` snapshot on slow, 4xx/5xx, or unhandled-exception requests (when `Information` is enabled) |
| `ThreadPoolSnapshotCooldownMs` | `1000` | Minimum interval between `EventId 1004` captures (`<= 0` disables cooldown) |
| `TrustForwardedHeaders` | **`false`** | **Fail-closed.** When `true`, requires non-empty `TrustedProxies` unless `AllowAnyProxy = true` (throws `InvalidOperationException` otherwise) |
| `ForwardedHeaders` | `XForwardedFor` | Flags allowlist (`None`, `XForwardedFor`, `Forwarded`, `XRealIp`, `CfConnectingIp`). Only configured headers are honored (if multiple flags are set, a present header that fails validation/size bounds falls through to the next enabled source) |
| `ForwardLimit` | `1` | Max proxy hops peeled right-to-left from `X-Forwarded-For` / `Forwarded` (clamped `1..32`) |
| `AllowAnyProxy` | `false` | Explicit escape hatch allowing `TrustForwardedHeaders = true` with empty `TrustedProxies`. Does **not** peel interior hops beyond rightmost entry |
| `TrustedProxies` | `[]` | Proxy IPs/CIDRs (e.g. `"10.0.0.0/8"`, `"127.0.0.1"`). Whitespace-only or invalid entries throw `FormatException`; IPv4-mapped IPv6 CIDRs with prefix `>= 96` are normalized to IPv4 |
| `PrettyRequests` | `false` | Multi-line request blocks (`1011`/`1012`); unhandled exceptions remain compact `1003` |
| `ExcludedPaths` | `["/health", "/healthz", "/api/healthz", "/swagger", "/_framework", "/favicon.ico"]` | Case-insensitive `/` segment-boundary match against `Request.Path`; suppresses routine fast `< 400` requests only (slow and all `4xx`/`5xx` still log) |
| `UserClaimTypes` | `[ClaimTypes.NameIdentifier, "sub", "uid", "user_id"]` | Checked in order for authenticated users; falls back to `Identity.Name` (may contain email/PII) or `"auth"` |

## `ThreadWatchOptions`
| Property | Default | Notes |
|---|---|---|
| `PeriodMs` | `2000` | Clamped to `>= 100` ms |
| `WarnAvailPercent` | `10` | Clamped to `0..100`; exact cross-multiplication check against `WorkersMax` (requires `Pending > 0`) |
| `WarnConsecutive` | `3` | Clamped to `>= 1`; fires `2102` on `WorkersMax` low-avail, `WorkersMin` injection-throttling pressure (backlog `>= WorkersMin` with stalled `Completed`, non-growing `ThreadPoolThreads`, or rising `Pending`), or `WorkersAvail == 0` |
| `CritConsecutive` | `6` | Clamped to `>= 1`; fires `2103` on `WorkersAvail == 0` or sustained `WorkersMin` saturation backlog (avoids `Critical` false positives on healthy steady `Pending = 1` or actively expanding pools) |
| `InfoEveryNSamples` | `15` | `<= 0` disables periodic `EventId 2101` snapshots |

## `MemoryWatchOptions`
| Property | Default | Notes |
|---|---|---|
| `PeriodMs` | `30000` | Clamped to `>= 100` ms |
| `WarnRssMb` | `0` | Finite non-negative (throws `ArgumentOutOfRangeException` on `NaN`/`Infinity`/`< 0`); `> 0` emits `EventId 2202` when RSS `>=` threshold |
| `WarnHeapMb` | `0` | Finite non-negative (throws `ArgumentOutOfRangeException` on `NaN`/`Infinity`/`< 0`); `> 0` emits `EventId 2203` when `GC.GetTotalMemory(false)` `>=` threshold |
| `WarnCooldown` | `00:01:00` | Minimum interval between repeated `2202` (and independently `2203`) warnings (`TimeSpan.Zero` disables cooldown; negative throws) |

## `UniversalRefresherOptions`
| Property | Default | Notes |
|---|---|---|
| `MaxStartupJitterMs` | `500` | Random `0..MaxStartupJitterMs` delay added before timer starts (`<= 0` disables; overflow-safe via `NextInt64`) |
| `DefaultErrorBackoff` | `00:00:05` | Non-negative default delay after task exception when `IRefreshTask.ErrorBackoff` is `null` (negative throws at startup) |

> **First-tick timing (`IRefreshTask`):** Because `PeriodicTimer` waits one full `Interval` before signaling its first tick, each task's first execution occurs at **`InitialDelay + startupJitter + Interval`**. Tasks are registered as **singletons** by `AddRefreshTask<TTask>()`; resolve scoped services from `scopedServices` inside `ExecuteAsync`.
