# PGG.Diagnostics.AspNetCore

[![CI](https://github.com/MeRideBike/pgg-diagnostics-aspnet/actions/workflows/ci.yml/badge.svg)](https://github.com/MeRideBike/pgg-diagnostics-aspnet/actions/workflows/ci.yml)
[![CodeQL](https://github.com/MeRideBike/pgg-diagnostics-aspnet/actions/workflows/codeql.yml/badge.svg)](https://github.com/MeRideBike/pgg-diagnostics-aspnet/actions/workflows/codeql.yml)
[![Release](https://img.shields.io/github/v/release/MeRideBike/pgg-diagnostics-aspnet?include_prereleases&label=release)](https://github.com/MeRideBike/pgg-diagnostics-aspnet/releases)
[![SLSA Provenance](https://img.shields.io/badge/provenance-SLSA%20attested-blue)](https://github.com/MeRideBike/pgg-diagnostics-aspnet/releases)
[![.NET 10 LTS | .NET 8](https://img.shields.io/badge/.NET-10%20LTS%20%7C%208%20(legacy)-512BD4)](https://dotnet.microsoft.com/en-us/download/dotnet)
[![AOT & Trim Analyzer-Verified](https://img.shields.io/badge/AOT%20%26%20Trim-Analyzer--verified-brightgreen)](#build-test--pack)
[![License: PolyForm Noncommercial 1.0.0](https://img.shields.io/badge/License-PolyForm%20Noncommercial%201.0.0-orange)](https://polyformproject.org/licenses/noncommercial/1.0.0)

Lightweight ASP.NET Core diagnostics, dedicated-thread ThreadPool and memory watchdogs, sanitized structured console formatting, fail-closed proxy-safe request logging, and non-overlapping `PeriodicTimer` background tasks.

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
    opts.TrustForwardedHeaders = false; // Enable only behind TrustedProxies CIDR allowlist
});
builder.Services.AddThreadWatchdog();
builder.Services.AddMemoryWatchdog(opts => opts.WarnRssMb = 1024);
builder.Services.AddRefreshTask<MyCleanupTask>();

var app = builder.Build();
// Recommended pipeline order: UseForwardedHeaders -> UseExceptionHandler -> correlation scope -> UsePggRequestLogging -> UseCors -> UseAuthentication -> UseAuthorization
app.UsePggRequestLogging();
app.Run();
```

## Key Features

- **`SpacerConsoleFormatter`** — dot-boundary category trimming (`TailSegments` + `CategoryWhitelist`), sanitized messages/categories/multi-line scopes/exceptions (`LogSanitizer` replaces C0/DEL/C1/ESC/CSI/Unicode line & bidi controls with spaces), aligned multi-line rendering, `O(n)` length-bounded bracket-preserving `key=value` reflow, separator-based splitting, optional ANSI level colors, `InvariantCulture` timestamps (with invalid-format fallback and automatic trailing space), `volatile` live reload, and honored `AddBlankSpacerLine`.
- **`RequestLogMiddleware`** — source-generated structured logging (`EventId 1001–1005, 1011–1012`), segment-boundary `ExcludedPaths` suppression (routine fast `<400` requests only; `4xx`/`5xx`/slow always log), configurable `UserClaimTypes`, uniform `Interlocked` sampling, cooldown-gated `ThreadStats` snapshots (`ThreadPoolSnapshotCooldownMs`), client-abort handling (`1005` status `499`), single-emission exception logging, **fail-closed `TrustForwardedHeaders = false`**, required `TrustedProxies` IP/CIDR allowlist (unless `AllowAnyProxy = true`), explicit `ForwardedHeaderSources` allowlist (default `XForwardedFor`), **right-to-left hop peeling** with quote-aware RFC 7239 `Forwarded` parsing (no regex), and canonical IPv4/IPv6 parsing (rejecting zone IDs and octal forms).
- **`ThreadWatchdog` & `ThreadStats`** — monitors ThreadPool workers/min/max/I/O/pending items on a **dedicated background OS thread** (`IsBackground = true`, `WaitHandle.WaitOne`) detecting both `WorkersMax` exhaustion and realistic `WorkersMin` hill-climbing backlog pressure; disposes `Process` handles cleanly, honors `StopAsync` cancellation, logs `2105` on join timeout, and isolates per-run streak state.
- **`MemoryWatchdog`** — `PeriodicTimer`-based RSS / private memory / GC heap / thread count / GC generation logger with finite-validated `WarnRssMb`/`WarnHeapMb` thresholds, `WarnCooldown` rate limiting, `TimeProvider` injection, skipped capture when logging/thresholds are inactive, and proper `Process` disposal.
- **`UniversalRefresher` (`IRefreshTask`)** — runs each task on its own disposed `PeriodicTimer` loop with validated bounds, overflow-safe startup jitter, non-overlapping tick skipping, per-tick `AsyncServiceScope` isolation, saturated error backoff, duplicate-name warning (`2306`), top-level loop fault isolation (`2305`), and graceful shutdown awaiting in-flight runs.
- **`LoggerPrettyExtensions.LogObject`** — `IsEnabled`-guarded JSON logging with an AOT-safe `JsonTypeInfo<T>` overload, sanitized length-capped titles (`256` chars), and sanitized JSON payloads (`64 KiB` cap).

## Installation

Packages are distributed via **[GitHub Releases](https://github.com/MeRideBike/pgg-diagnostics-aspnet/releases)** (not published to `nuget.org`). Each release includes `PGG.Diagnostics.AspNetCore.<version>.nupkg`, `PGG.Diagnostics.AspNetCore.<version>.snupkg`, `SHA256SUMS.txt`, and SLSA build provenance attestations.

Verify checksums and build provenance before installing from a local feed:

```bash
mkdir -p ./packages
gh release download v0.1.0 --repo MeRideBike/pgg-diagnostics-aspnet --dir ./packages
(cd ./packages && sha256sum -c SHA256SUMS.txt)
gh attestation verify ./packages/PGG.Diagnostics.AspNetCore.0.1.0.nupkg --repo MeRideBike/pgg-diagnostics-aspnet
dotnet add package PGG.Diagnostics.AspNetCore --source ./packages --version 0.1.0
```

## Runnable Demo

Run the included minimal ASP.NET Core sample (pass `-- --smoke-test` to exercise `/healthz`, `/ok`, `/slow`, `/boom`, `/throw`, `ThreadWatchdog`, `MemoryWatchdog`, and `HeartbeatRefreshTask` with telemetry assertions and exit automatically):

```bash
dotnet run --project samples/PGG.Diagnostics.AspNetCore.Demo/PGG.Diagnostics.AspNetCore.Demo.csproj --configuration Release -- --smoke-test
```

### Sample Output

Excerpt captured from `PGG.Diagnostics.AspNetCore.Demo -- --smoke-test` showing `SpacerConsoleFormatter`, `UniversalRefresher`, `ThreadWatchdog`, `MemoryWatchdog`, `LoggerPrettyExtensions.LogObject`, and `RequestLogMiddleware` (`1002` slow warning, `1004` ThreadPool snapshot, and `1003` unhandled exception with aligned stack trace):

```text
00:32:31Z info: UniversalRefresher[2301] Refresher task demo-heartbeat starting with interval 00:00:00.2500000 and initialDelay 00:00:00.0250000

00:32:31Z info: ThreadWatchdog[2101] ThreadPool snapshot
                                       workersUsed=1
                                       workersMin=32
                                       workersMax=32767
                                       workersAvail=32766
                                       ioUsed=0
                                       ioMin=1
                                       ioMax=1000
                                       ioAvail=1000
                                       tpThreads=4
                                       procThreads=51
                                       pending=0
                                       completed=2

00:32:31Z info: MemoryWatchdog[2201] MemWatch
                                       rssMb=44.7
                                       privMb=27.3
                                       heapMb=1.6
                                       threads=51
                                       gc0=0
                                       gc1=0
                                       gc2=0

00:32:32Z info: HeartbeatRefreshTask[2001] Demo heartbeat snapshot
                                           {
                                             "Service": "pgg-diagnostics-demo",
                                             "ActiveWorkers": 2
                                           }

00:32:32Z warn: RequestLogMiddleware[1002] req GET /ok
                                             durMs=54.4
                                             status=200
                                             ip=127.0.0.1
                                             user=anon
                                             ua=-
                                           => SpanId:2b75d90a4468f566, TraceId:5618200dcfc2858899f10d1f1445fa9f, ParentId:0000000000000000
                                           => ConnectionId:0HNR58CSUGV72
                                           => RequestPath:/ok RequestId:0HNR58CSUGV72:00000001

00:32:32Z info: RequestLogMiddleware[1004] ThreadPool snapshot
                                             workersUsed=2/32767 avail=32765
                                             ioUsed=0/1000
                                             threads=58
                                             pending=0
                                           => SpanId:2b75d90a4468f566, TraceId:5618200dcfc2858899f10d1f1445fa9f, ParentId:0000000000000000
                                           => ConnectionId:0HNR58CSUGV72
                                           => RequestPath:/ok RequestId:0HNR58CSUGV72:00000001

00:32:32Z fail: RequestLogMiddleware[1003] req GET /throw
                                             durMs=1.2
                                             status=500
                                             ip=127.0.0.1
                                             user=anon
                                             ua=-
                                           => SpanId:e38eaba358200a89, TraceId:90695848e85c06f91681a3985315c234, ParentId:0000000000000000
                                           => ConnectionId:0HNR58CSUGV72
                                           => RequestPath:/throw RequestId:0HNR58CSUGV72:00000005
                                           System.InvalidOperationException: Simulated unhandled exception
                                              at PGG.Diagnostics.AspNetCore.Demo.Program.<>c.<Main>b__0_10() in /_/samples/PGG.Diagnostics.AspNetCore.Demo/Program.cs:line 152
                                              at lambda_method5(Closure, Object, HttpContext)
                                              at Microsoft.AspNetCore.Routing.EndpointMiddleware.Invoke(HttpContext httpContext)
                                              at PGG.Diagnostics.AspNetCore.Middleware.RequestLogMiddleware.InvokeAsync(HttpContext context) in /_/src/PGG.Diagnostics.AspNetCore/Middleware/RequestLogMiddleware.cs:line 98
```

## Project Structure

```text
pgg-diagnostics-aspnet/
├── src/PGG.Diagnostics.AspNetCore/           # Zero-external-dep net10.0 + net8.0 library
│   ├── Logging/                              # LogSanitizer, SpacerConsoleFormatter & LoggerPrettyExtensions
│   ├── Threads/                              # ThreadStats & dedicated-thread ThreadWatchdog
│   ├── Memory/                               # MemoryWatchdog & options
│   ├── Middleware/                           # RequestLogMiddleware & proxy-safe IP/UA parser
│   └── Tasks/                                # UniversalRefresher & IRefreshTask
├── tests/PGG.Diagnostics.AspNetCore.Tests/   # Semantic xUnit suite + coverage
├── samples/PGG.Diagnostics.AspNetCore.Demo/  # Runnable ASP.NET Core demo (--smoke-test in CI/Release)
├── docs/                                     # Architecture, configuration, operations, ADRs
└── .github/                                  # SHA-pinned CI, CodeQL, Release (SLSA), rulesets
```

## Build, Test & Pack

Core library builds with `<IsTrimmable>true</IsTrimmable>` and `<IsAotCompatible>true</IsAotCompatible>` (analyzer-verified; publish-time AOT/trim consumer testing is tracked as a future CI enhancement).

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
