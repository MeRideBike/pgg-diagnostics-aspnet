# ADR 0003: Dedicated-Thread Watchdog & Fail-Closed Right-to-Left Proxy Trust

- **Status:** Accepted
- **Date:** 2026-12-28

## Context
Three reliability and security flaws existed in pre-extraction prototypes and early review:
1. `ThreadWatchdog` used `await Task.Delay(...)`, meaning severe ThreadPool starvation prevented alerts, and checking only `WorkersAvail / WorkersMax` missed realistic starvation caused by `WorkersMin` hill-climbing throttling on 64-bit .NET (`WorkersMax = 32767`).
2. `RequestLogMiddleware` trusted forwarding headers unconditionally, allowing unauthenticated callers to spoof logged client IPs and inject control characters.
3. Scanning `X-Forwarded-For` / `Forwarded` left-to-right for the first public IP allowed spoofing behind append-style reverse proxies, and checking all four forwarding headers unconditionally allowed unstripped headers to override a proxy-managed header.

## Decision
- Run `ThreadWatchdog` on a dedicated background OS `Thread` (`IsBackground = true`) waiting on `CancellationToken.WaitHandle.WaitOne(periodMs)` and detect both `WorkersMax` exhaustion and sustained `WorkersMin` backlog pressure.
- Default `RequestLogOptions.TrustForwardedHeaders` to `false` (fail-closed). When `true`, require non-empty `TrustedProxies` (unless `AllowAnyProxy = true` is explicitly set) and reject whitespace-only entries with `FormatException`.
- Restrict trusted proxy headers via `[Flags] ForwardedHeaderSources` (default: `XForwardedFor` only).
- Walk `X-Forwarded-For` and RFC 7239 `Forwarded` **right-to-left** (quote-aware scanner, no regex), bounded by `ForwardLimit` (default `1`, max `32`), peeling only hops matching explicit `TrustedProxies` and failing closed on obfuscated/malformed tokens.
- Parse `[ipv6]:port` vs canonical `ipv4:port` explicitly (rejecting zone IDs and octal forms, including inside IPv4-mapped IPv6 literals) without relying on `IsPublic` heuristics, and sanitize control/Unicode bidi characters via shared `LogSanitizer`.

## Consequences
- Adds one lightweight idle OS thread per host when `AddThreadWatchdog()` is registered — negligible compared to guaranteed starvation detection.
- Operators behind reverse proxies must explicitly configure `TrustForwardedHeaders = true`, `TrustedProxies`, `ForwardedHeaders`, and `ForwardLimit` (or prefer ASP.NET Core `UseForwardedHeaders()` as the single authority), eliminating silent spoofing by default.
