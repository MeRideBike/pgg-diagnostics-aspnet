# Configuration Reference

## `SpacerConsoleFormatterOptions`
| Property | Default | Notes |
|---|---|---|
| `ShowDate` | `false` | Adds `yyyy-MM-dd` prefix when no explicit format is set |
| `TimeFormat` | `null` | Overrides `TimestampFormat` and `ShowDate` (`InvariantCulture`) |
| `UseUtcTimestamp` | `false` *(BCL)* | Set `true` for UTC timestamps (`HH:mm:ss'Z' `) |
| `TailSegments` | `1` | Last N dotted category segments (`0` = full name) |
| `CategoryWhitelist` | `[]` | Exact or suffix category names always kept in full |
| `AddBlankSpacerLine` | `true` | Emits trailing blank line after each entry |
| `ContinuationIndentExtra` | `0` | Extra spaces after aligned header column |
| `NestedIndent` | `2` | Extra spaces for reflowed `k=v` pairs and forced chunks |
| `AutoMultilineKeyValues` | `true` | Reflows bracket-aware `k=v` lines |
| `AutoMultilineMinPairs` | `2` | Minimum `k=v` pairs to trigger reflow |
| `ShowEventId` | `true` | Appends `[EventId]` to header |
| `IncludeScopes` | `false` *(BCL)* | Emits `=> <scope>` lines when enabled |
| `UseAnsiColors` | `false` | Opt-in ANSI color codes on level token |
| `ForceMultilineCategories` | `[]` | Exact/suffix category list split on `ForceMultilineSeparators` |
| `ForceMultilineSeparators` | `[" - ", " | ", " • "]` | Separators for forced multiline split |

## `RequestLogOptions`
| Property | Default | Notes |
|---|---|---|
| `SlowRequestMs` | `750` | Duration threshold (ms) for Warning escalation |
| `SampleEveryN` | `20` | Routine 2xx/3xx excluded-path sampling (`0` disables, `1` logs all) |
| `LogThreadPoolSnapshot` | `true` | Appends `EventId 1004` snapshot on slow/4xx/5xx/exceptions |
| `TrustForwardedHeaders` | **`false`** | **Fail-closed.** Enable only behind a trusted reverse proxy |
| `TrustedProxies` | `[]` | Optional IPs/CIDRs (e.g. `"10.0.0.0/8"`, `"127.0.0.1"`); invalid entries throw `FormatException` at startup |
| `PrettyRequests` | `false` | Multi-line request blocks (`1011`/`1012`) |
| `ExcludedPaths` | `["/health", "/healthz", "/api/healthz", "/swagger", "/_framework", "/favicon.ico"]` | Case-insensitive prefix match suppressed for routine `<400` fast requests |
| `UserClaimTypes` | `[ClaimTypes.NameIdentifier, "sub", "uid", "user_id"]` | Checked in order for authenticated requests |

## `ThreadWatchOptions`
| Property | Default | Notes |
|---|---|---|
| `PeriodMs` | `2000` | Clamped to `>= 100` ms |
| `WarnAvailPercent` | `10` | Clamped to `0..100`; requires `Pending > 0` |
| `WarnConsecutive` | `3` | Clamped to `>= 1` |
| `CritConsecutive` | `6` | Clamped to `>= 1`; requires `WorkersAvail == 0 && Pending > 0` |
| `InfoEveryNSamples` | `15` | `0` disables periodic `EventId 2101` snapshots |

## `MemoryWatchOptions`
| Property | Default | Notes |
|---|---|---|
| `PeriodMs` | `30000` | Clamped to `>= 100` ms |
| `WarnRssMb` | `0` | `> 0` emits `EventId 2202` warning when RSS >= threshold |
| `WarnHeapMb` | `0` | `> 0` emits `EventId 2203` warning when GC heap >= threshold |

## `UniversalRefresherOptions`
| Property | Default | Notes |
|---|---|---|
| `MaxStartupJitterMs` | `500` | Random `0..MaxStartupJitterMs` delay added before first tick (`0` disables) |
| `DefaultErrorBackoff` | `00:00:05` | Used when `IRefreshTask.ErrorBackoff` is `null` |
