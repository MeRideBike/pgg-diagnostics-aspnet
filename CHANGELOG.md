# Changelog

All notable changes to **PGG.Diagnostics.AspNetCore** are documented in this file.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [0.1.0] - 2026-12-28

### Added
- Initial standalone release of `PGG.Diagnostics.AspNetCore` (`net10.0` LTS + `net8.0` legacy compat; `Microsoft.AspNetCore.App` shared framework only, zero external NuGet dependencies) under PolyForm Noncommercial License 1.0.0.
- `SpacerConsoleFormatter` + `SpacerConsoleFormatterOptions` (honored `AddBlankSpacerLine`, `IncludeScopes`, `InvariantCulture` timestamps, optional ANSI colors, bracket-preserving `k=v` reflow, separator splitting, `TailSegments` / `CategoryWhitelist`).
- `LoggerPrettyExtensions.LogObject` with `IsEnabled` guard, title control-char sanitization, and AOT-safe `JsonTypeInfo<T>` overload.
- `ThreadStats` & dedicated-OS-thread `ThreadWatchdog` (immune to ThreadPool starvation; disposed `Process` handle; clamped options; hysteresis streak alerts).
- `MemoryWatchdog` + `MemoryWatchOptions` (`PeriodicTimer`, disposed `Process` handle, optional RSS/heap warning thresholds).
- `RequestLogMiddleware` + `RequestLogOptions` (fail-closed `TrustForwardedHeaders = false`, optional `TrustedProxies` IP/CIDR allowlist via `IPNetwork`, IPv6-safe client IP parsing, tightened `IsPublic`, `[GeneratedRegex]` timeout, uniform `Interlocked` sampling, configurable `ExcludedPaths` & `UserClaimTypes`, control-char sanitization, single-emission exception logging).
- `UniversalRefresher` + `IRefreshTask` + `UniversalRefresherOptions` (per-task `PeriodicTimer` disposal, startup jitter, non-overlapping tick skip, per-tick `AsyncServiceScope`, error backoff, graceful shutdown awaiting in-flight runs).
- Runnable demo (`samples/PGG.Diagnostics.AspNetCore.Demo` with `--smoke-test` CI mode), semantic xUnit suite, docs (`architecture.md`, `configuration.md`, `operations.md`, `adr/0001..0003`), SHA-pinned CI/CodeQL/SLSA Release workflows, and branch/tag rulesets.
