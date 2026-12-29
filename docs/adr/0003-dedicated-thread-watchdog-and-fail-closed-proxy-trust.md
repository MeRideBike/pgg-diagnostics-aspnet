# ADR 0003: Dedicated-Thread ThreadWatchdog & Fail-Closed Proxy Header Trust

- **Status:** Accepted
- **Date:** 2026-12-28

## Context
Two reliability/security flaws existed in the pre-extraction prototypes:
1. `ThreadWatchdog` used `await Task.Delay(...)`, meaning severe ThreadPool starvation prevented the watchdog from executing and logging `Critical` alerts.
2. `RequestLogMiddleware` trusted `Forwarded`, `CF-Connecting-IP`, `X-Real-IP`, and `X-Forwarded-For` unconditionally, allowing unauthenticated callers to spoof logged client IPs and inject control characters.

## Decision
- Run `ThreadWatchdog` on a dedicated background OS `Thread` (`IsBackground = true`) waiting on `CancellationToken.WaitHandle.WaitOne(periodMs)` so ThreadPool exhaustion never blinds the watchdog.
- Default `RequestLogOptions.TrustForwardedHeaders` to `false` (fail-closed) and support an optional `TrustedProxies` IP/CIDR allowlist (`System.Net.IPNetwork`).
- Parse `[ipv6]:port` vs `ipv4:port` explicitly before port stripping so bare IPv6 addresses (`2001:db8::1`) are never truncated, and strip ASCII control characters from logged request metadata.

## Consequences
- Adds one lightweight idle OS thread per host when `AddThreadWatchdog()` is registered — negligible compared to guaranteed starvation detection.
- Operators behind reverse proxies must explicitly opt in to `TrustForwardedHeaders = true` (and ideally list `TrustedProxies`), eliminating silent spoofing by default.
