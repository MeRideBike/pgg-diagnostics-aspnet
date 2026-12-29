# Security Policy

## Supported Versions

| Version | Target Framework | Supported |
|---|---|---|
| `0.1.0` | `net10.0` (LTS) | Yes |
| `0.1.0` | `net8.0` (legacy compatibility) | Best-effort only — Microsoft ended `.NET 8` support on **November 10, 2026**. Upgrade to `net10.0`; `net8.0` multi-targeting is planned for removal in a future major/minor release. |

## Reporting a Vulnerability

**Please do not report security vulnerabilities through public GitHub issues.**

Use **GitHub Private Vulnerability Reporting** to submit a confidential report:
<https://github.com/MeRideBike/pgg-diagnostics-aspnet/security/advisories/new>

Include, if possible:
- Affected version and commit SHA
- Minimal reproduction steps or unit test
- Expected vs. actual behavior

## Scope

In-scope reports for `PGG.Diagnostics.AspNetCore` include:
- Security, authorization, validation, DoS, log-injection, or IP-spoofing flaws in library code
- Build/release workflow supply-chain vulnerabilities

## Response Targets

- **Initial acknowledgment:** within 5 business days
- **Triage & fix timeline:** prioritized based on severity; patched releases published via GitHub Releases with updated `SHA256SUMS.txt` and SLSA build provenance attestations.
