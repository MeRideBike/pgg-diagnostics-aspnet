# Changelog

All notable changes to **PGG.Diagnostics.AspNetCore** are documented in this file.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [0.1.0] - 2026-12-28

### Added
- Initial standalone release of `PGG.Diagnostics.AspNetCore` (`net10.0` LTS + `net8.0` legacy compat; `Microsoft.AspNetCore.App` shared framework only, zero external NuGet dependencies) under PolyForm Noncommercial License 1.0.0.
- Shared `LogSanitizer` neutralizing C0/DEL/C1 controls (including ESC/CSI), Unicode line/paragraph separators (`U+2028`/`U+2029`), and bidi override/isolate controls while preserving UTF-16 surrogate pairs on truncation.
- `SpacerConsoleFormatter` + `SpacerConsoleFormatterOptions` (honored `AddBlankSpacerLine`, sanitized multi-line `IncludeScopes`, `InvariantCulture` timestamps with invalid-format fallback and automatic trailing space, optional ANSI colors, `O(n)` bounded bracket-preserving `k=v` reflow, separator splitting, dot-boundary `TailSegments` / `CategoryWhitelist` / `ForceMultilineCategories`, `volatile` live reload, and reflection-annotated `AddPggSpacerConsole(IConfigurationSection)` overload with array replacement).
- `LoggerPrettyExtensions.LogObject` with `IsEnabled` guard, sanitized/capped title (`256` chars) and JSON payload (`64 KiB`), explicit `EventName`, and AOT-safe `JsonTypeInfo<T>` overload.
- `ThreadStats` (including `WorkersMin`/`IoMin` and non-negative busy clamps) & dedicated-OS-thread `ThreadWatchdog` (immune to ThreadPool starvation; detects both `WorkersMax` exhaustion and `WorkersMin` hill-climbing backlog pressure; lock-guarded `_disposed` lifecycle; per-run streak isolation; cancellation-aware `StopAsync` with `EventId 2105` join-timeout warning).
- `MemoryWatchdog` + `MemoryWatchOptions` (`PeriodicTimer`, disposed `Process` handle, `TimeProvider` injection, finite-validated `WarnRssMb`/`WarnHeapMb` thresholds, `WarnCooldown` rate limiting, skipped capture when inactive).
- `RequestLogMiddleware` + `RequestLogOptions` (fail-closed `TrustForwardedHeaders = false`, required `TrustedProxies` IP/CIDR allowlist unless `AllowAnyProxy = true`, IPv4-mapped IPv6 CIDR normalization, explicit `ForwardedHeaderSources` allowlist defaulting to `XForwardedFor`, right-to-left hop peeling with bounded `ForwardLimit`, quote-aware RFC 7239 `Forwarded` scanner without regex, canonical IPv4/IPv6 parsing rejecting zone IDs and octal forms, full RFC 6890 `IsPublic`, segment-boundary `ExcludedPaths`, `4xx`/`5xx`/slow escalation, client-abort `EventId 1005` status `499`, cooldown-gated `EventId 1004` snapshots, `IsEnabled` guards, array-replacing `IConfigurationSection` binding, uniform `Interlocked` sampling, and single-emission exception logging).
- `UniversalRefresher` + `IRefreshTask` + `UniversalRefresherOptions` (per-task `PeriodicTimer` disposal, constructor bounds validation, overflow-safe startup jitter, non-overlapping tick skip, per-tick `AsyncServiceScope`, saturated error backoff, duplicate-name warning `2306`, top-level loop fault isolation `2305`, and graceful shutdown awaiting in-flight runs).
- Runnable demo (`samples/PGG.Diagnostics.AspNetCore.Demo` with telemetry-asserting `--smoke-test` in CI and Release), semantic xUnit suite, docs (`architecture.md`, `configuration.md`, `operations.md`, `adr/0001..0003`), SHA-pinned CI/CodeQL/SLSA Release workflows, and branch/tag rulesets.