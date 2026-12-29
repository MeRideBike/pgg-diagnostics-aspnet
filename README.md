# PGG.Diagnostics.AspNetCore

[![CI](https://github.com/MeRideBike/pgg-diagnostics-aspnet/actions/workflows/ci.yml/badge.svg)](https://github.com/MeRideBike/pgg-diagnostics-aspnet/actions/workflows/ci.yml)
[![CodeQL](https://github.com/MeRideBike/pgg-diagnostics-aspnet/actions/workflows/codeql.yml/badge.svg)](https://github.com/MeRideBike/pgg-diagnostics-aspnet/actions/workflows/codeql.yml)
[![Release](https://img.shields.io/github/v/release/MeRideBike/pgg-diagnostics-aspnet?include_prereleases&label=release)](https://github.com/MeRideBike/pgg-diagnostics-aspnet/releases)
[![SLSA Provenance](https://img.shields.io/badge/provenance-SLSA%20attested-blue)](https://github.com/MeRideBike/pgg-diagnostics-aspnet/releases)
[![.NET 10 LTS | .NET 8](https://img.shields.io/badge/.NET-10%20LTS%20%7C%208%20(legacy)-512BD4)](https://dotnet.microsoft.com/en-us/download/dotnet)
[![NativeAOT & Trimmable](https://img.shields.io/badge/AOT%20%26%20Trim-Compatible-brightgreen)](#build-test--pack)
[![License: PolyForm Noncommercial 1.0.0](https://img.shields.io/badge/License-PolyForm%20Noncommercial%201.0.0-orange)](https://polyformproject.org/licenses/noncommercial/1.0.0)

Lightweight ASP.NET Core diagnostics, dedicated-thread ThreadPool and memory watchdogs, structured console formatting, proxy-safe request logging, and non-overlapping `PeriodicTimer` background tasks.

[Run the Demo](#runnable-demo) · [Configuration](https://github.com/MeRideBike/pgg-diagnostics-aspnet/blob/main/docs/configuration.md) · [Architecture](https://github.com/MeRideBike/pgg-diagnostics-aspnet/blob/main/docs/architecture.md) · [Operations](https://github.com/MeRideBike/pgg-diagnostics-aspnet/blob/main/docs/operations.md) · [ADRs](https://github.com/MeRideBike/pgg-diagnostics-aspnet/blob/main/docs/adr/README.md) · [Security](https://github.com/MeRideBike/pgg-diagnostics-aspnet/blob/main/SECURITY.md)

**Zero external NuGet dependencies.** Uses only the shared `Microsoft.AspNetCore.App` framework (`net10.0` LTS primary target; `net8.0` included for legacy compatibility — note that Microsoft ended `.NET 8` support on **November 10, 2026**, so new projects should target `.NET 10` LTS). EF Core helpers are intentionally excluded.

## Quick Start

```csharp
using PGG.Diagnostics.AspNetCore;
using PGG.Diagnostics.AspNetCore.Tasks;

var builder = WebApplication.CreateBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.AddPggSpacerConsole(opts =>
{
    opts.UseUtcTimestamp = true;
    opts.IncludeScopes = true;
    opts.AddBlankSpacerLine = true;
});

builder.Services.AddPggRequestLogging(opts =>
{
    opts.SlowRequestMs = 500;
    opts.SampleEveryN = 20;
    opts.TrustForwardedHeaders = false; // Enable only behind a trusted reverse proxy + TrustedProxies CIDR list
});
builder.Services.AddThreadWatchdog();
builder.Services.AddMemoryWatchdog(opts => opts.WarnRssMb = 1024);
builder.Services.AddRefreshTask<MyCleanupTask>();

var app = builder.Build();
app.UsePggRequestLogging();
app.Run();
```

## Key Features

- **`SpacerConsoleFormatter`** — dotted category trimming (`TailSegments` + `CategoryWhitelist`), aligned multi-line messages and exceptions, bracket-preserving `key=value` reflow, separator-based splitting, scope rendering (`IncludeScopes`), optional ANSI level colors, `InvariantCulture` timestamps, and honored `AddBlankSpacerLine`.
- **`RequestLogMiddleware`** — source-generated structured logging (`EventId 1001–1004, 1011–1012`), configurable `ExcludedPaths` & `UserClaimTypes`, uniform `Interlocked` sampling, slow/5xx escalation with `ThreadStats` snapshots, single-emission exception logging, ASCII control-character sanitization, **fail-closed `TrustForwardedHeaders = false`**, optional `TrustedProxies` IP/CIDR allowlist (`System.Net.IPNetwork`), and IPv6-safe client IP parsing.
- **`ThreadWatchdog` & `ThreadStats`** — monitors ThreadPool workers/I/O/pending items on a **dedicated background OS thread** (`IsBackground = true`, `WaitHandle.WaitOne`) so real ThreadPool starvation cannot stall starvation alerts; disposes `Process` handles cleanly.
- **`MemoryWatchdog`** — `PeriodicTimer`-based RSS / private memory / GC heap / GC generation logger with optional `WarnRssMb`/`WarnHeapMb` warnings and proper `Process` disposal.
- **`UniversalRefresher` (`IRefreshTask`)** — runs each task on its own disposed `PeriodicTimer` loop with startup jitter, non-overlapping tick skipping, per-tick `AsyncServiceScope` isolation, error backoff, and graceful shutdown that awaits in-flight runs.
- **`LoggerPrettyExtensions.LogObject`** — `IsEnabled`-guarded pretty JSON logging with an AOT-safe `JsonTypeInfo<T>` overload and sanitized titles.

## Installation

Packages are distributed via **[GitHub Releases](https://github.com/MeRideBike/pgg-diagnostics-aspnet/releases)** (not published to `nuget.org`). Each release includes `PGG.Diagnostics.AspNetCore.<version>.nupkg`, `PGG.Diagnostics.AspNetCore.<version>.snupkg`, `SHA256SUMS.txt`, and SLSA build provenance attestations.

```bash
dotnet add package PGG.Diagnostics.AspNetCore --source ./packages --version 0.1.0
```

## Runnable Demo

Run the included minimal ASP.NET Core sample (pass `-- --smoke-test` to exercise `/healthz`, `/ok`, `/slow`, `/boom`, watchdogs, and a sample `IRefreshTask` and exit automatically):

```bash
dotnet run --project samples/PGG.Diagnostics.AspNetCore.Demo/PGG.Diagnostics.AspNetCore.Demo.csproj --configuration Release -- --smoke-test
```

## Project Structure

```text
pgg-diagnostics-aspnet/
├── src/PGG.Diagnostics.AspNetCore/           # Zero-external-dep net10.0 + net8.0 library
│   ├── Logging/                              # SpacerConsoleFormatter & LoggerPrettyExtensions
│   ├── Threads/                              # ThreadStats & dedicated-thread ThreadWatchdog
│   ├── Memory/                               # MemoryWatchdog & options
│   ├── Middleware/                           # RequestLogMiddleware & proxy-safe IP/UA parser
│   └── Tasks/                                # UniversalRefresher & IRefreshTask
├── tests/PGG.Diagnostics.AspNetCore.Tests/   # Semantic xUnit suite + coverage
├── samples/PGG.Diagnostics.AspNetCore.Demo/  # Runnable ASP.NET Core demo (--smoke-test in CI)
├── docs/                                     # Architecture, configuration, operations, ADRs
└── .github/                                  # SHA-pinned CI, CodeQL, Release (SLSA), rulesets
```

## Build, Test & Pack

```bash
dotnet restore PGG.Diagnostics.AspNetCore.sln
dotnet format PGG.Diagnostics.AspNetCore.sln --verify-no-changes --no-restore
dotnet build PGG.Diagnostics.AspNetCore.sln --no-restore --configuration Release
dotnet test PGG.Diagnostics.AspNetCore.sln --no-build --configuration Release --collect:"XPlat Code Coverage"
dotnet run --project samples/PGG.Diagnostics.AspNetCore.Demo/PGG.Diagnostics.AspNetCore.Demo.csproj --no-build --configuration Release -- --smoke-test
dotnet pack src/PGG.Diagnostics.AspNetCore/PGG.Diagnostics.AspNetCore.csproj --no-build --configuration Release --output ./artifacts
```

## Security & Contributing

- **Security vulnerabilities:** Report privately via [GitHub Private Vulnerability Reporting](https://github.com/MeRideBike/pgg-diagnostics-aspnet/security/advisories/new) — see [SECURITY.md](https://github.com/MeRideBike/pgg-diagnostics-aspnet/blob/main/SECURITY.md).
- **Contributing:** See [CONTRIBUTING.md](https://github.com/MeRideBike/pgg-diagnostics-aspnet/blob/main/CONTRIBUTING.md) (DCO + PolyForm Noncommercial 1.0.0) and [CODE_OF_CONDUCT.md](https://github.com/MeRideBike/pgg-diagnostics-aspnet/blob/main/CODE_OF_CONDUCT.md).
- **Changelog:** See [CHANGELOG.md](https://github.com/MeRideBike/pgg-diagnostics-aspnet/blob/main/CHANGELOG.md).

## License

Licensed under the **PolyForm Noncommercial License 1.0.0** (`SPDX: PolyForm-Noncommercial-1.0.0`):
https://polyformproject.org/licenses/noncommercial/1.0.0

Commercial use requires prior written approval from the copyright holder (`EthanBianchi@gmail.com`).
