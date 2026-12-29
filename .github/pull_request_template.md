## Summary

<!-- Briefly describe what changed and why. -->

## Related Issue

<!-- e.g. Fixes #12 -->

## Checklist

- [ ] Keeps **zero external NuGet dependencies** in `src/PGG.Diagnostics.AspNetCore` (`Microsoft.AspNetCore.App` shared framework only; no EF Core)
- [ ] Preserves fail-closed defaults (`TrustForwardedHeaders = false`), dedicated-thread `ThreadWatchdog`, and log-injection sanitization
- [ ] All public types and members have accurate XML doc comments (`CS1591` is an error)
- [ ] `dotnet format PGG.Diagnostics.AspNetCore.sln --verify-no-changes` and `dotnet build PGG.Diagnostics.AspNetCore.sln --configuration Release` pass with 0 warnings/errors
- [ ] `dotnet test PGG.Diagnostics.AspNetCore.sln --no-build --configuration Release` passes across all target frameworks (`net10.0` and `net8.0`)
- [ ] `dotnet run --project samples/PGG.Diagnostics.AspNetCore.Demo/PGG.Diagnostics.AspNetCore.Demo.csproj --no-build --configuration Release -- --smoke-test` runs cleanly
- [ ] `docs/` (`architecture.md`, `configuration.md`, `operations.md`, `adr/`) updated if options, event IDs, or behavior changed
- [ ] `CHANGELOG.md` updated under `[Unreleased]` for user-visible changes
- [ ] **DCO / License:** I certify the origin of this contribution under the Developer Certificate of Origin and agree it is licensed under the repository's **PolyForm Noncommercial License 1.0.0** (commercial relicensing requires a separate signed agreement).
