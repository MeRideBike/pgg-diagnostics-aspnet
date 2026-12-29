# ADR 0002: Shared Framework Reference Only (Exclude EF Core)

- **Status:** Accepted
- **Date:** 2026-12-28

## Context
ASP.NET Core diagnostics utilities sometimes bundle Entity Framework Core transaction/retry helpers alongside logging and middleware. Pulling EF Core into `PGG.Diagnostics.AspNetCore` would bloat the package, force transitive dependency audits, and break `IsTrimmable` / `IsAotCompatible`.

## Decision
- Reference only `<FrameworkReference Include="Microsoft.AspNetCore.App" />` in `src/PGG.Diagnostics.AspNetCore`.
- Keep zero `<PackageReference>` items in the core library (enforced in CI and release workflows via `.nuspec` `<dependency ` grep).
- Keep EF Core helpers (retryable transactions, warmup loops, JSON converters) in separate API-starter or EF-specific projects.

## Consequences
- Zero external NuGet dependency surface and clean NativeAOT/trimming verification.
- Hosts using non-EF stores (Dapper, ADO.NET, Redis, stateless APIs) can adopt diagnostics with zero unnecessary dependencies.
