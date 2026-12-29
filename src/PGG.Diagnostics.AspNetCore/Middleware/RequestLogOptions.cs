using System.Security.Claims;

namespace PGG.Diagnostics.AspNetCore.Middleware;

/// <summary>
/// Allowlist of proxy headers honored by <see cref="RequestLogMiddleware"/> when
/// <see cref="RequestLogOptions.TrustForwardedHeaders"/> is <c>true</c>.
/// Configure only the header(s) your reverse proxy actively overwrites or strips.
/// </summary>
[Flags]
public enum ForwardedHeaderSources
{
    /// <summary>Honor no forwarded headers (always use <c>Connection.RemoteIpAddress</c>).</summary>
    None = 0,

    /// <summary>Honor <c>X-Forwarded-For</c> (right-to-left hop peeling bounded by <see cref="RequestLogOptions.ForwardLimit"/>).</summary>
    XForwardedFor = 1 << 0,

    /// <summary>Honor RFC 7239 <c>Forwarded</c> (<c>for=</c> parameter, right-to-left hop peeling bounded by <see cref="RequestLogOptions.ForwardLimit"/>).</summary>
    Forwarded = 1 << 1,

    /// <summary>Honor <c>X-Real-IP</c> (single client IP overwritten by the immediate proxy).</summary>
    XRealIp = 1 << 2,

    /// <summary>Honor <c>CF-Connecting-IP</c> (single client IP overwritten by Cloudflare or equivalent edge proxy).</summary>
    CfConnectingIp = 1 << 3,
}

/// <summary>Configuration options for <see cref="RequestLogMiddleware"/>.</summary>
public sealed class RequestLogOptions
{
    /// <summary>
    /// Gets or sets the duration threshold in milliseconds above which requests log as warnings.
    /// Values <c>&lt;= 0</c> disable slow-request escalation.
    /// </summary>
    public int SlowRequestMs { get; set; } = 750;

    /// <summary>
    /// Gets or sets sampling ratio for routine successful (<c>&lt; 400</c>) excluded-path requests
    /// (<c>1</c> logs all, <c>20</c> logs 1 in 20, <c>&lt;= 0</c> logs none).
    /// </summary>
    public int SampleEveryN { get; set; } = 20;

    /// <summary>Gets or sets whether to append a ThreadPool snapshot (<c>EventId 1004</c>) on slow, 4xx/5xx, or unhandled-exception requests.</summary>
    public bool LogThreadPoolSnapshot { get; set; } = true;

    /// <summary>
    /// Gets or sets the minimum interval in milliseconds between <c>EventId 1004</c> ThreadPool snapshots
    /// to prevent <c>Process.Threads</c> enumeration storms during 4xx/5xx floods (<c>&lt;= 0</c> disables cooldown).
    /// </summary>
    public int ThreadPoolSnapshotCooldownMs { get; set; } = 1000;

    /// <summary>
    /// Gets or sets whether to honor configured proxy headers (<see cref="ForwardedHeaders"/>).
    /// Defaults to <c>false</c> (fail-closed against header spoofing). When <c>true</c>,
    /// <see cref="TrustedProxies"/> must be non-empty unless <see cref="AllowAnyProxy"/> is explicitly set to <c>true</c>.
    /// </summary>
    public bool TrustForwardedHeaders { get; set; }

    /// <summary>
    /// Gets or sets which proxy headers are trusted when <see cref="TrustForwardedHeaders"/> is <c>true</c>.
    /// Defaults to <see cref="ForwardedHeaderSources.XForwardedFor"/> so unstripped <c>Forwarded</c>,
    /// <c>CF-Connecting-IP</c>, or <c>X-Real-IP</c> headers cannot override a proxy-managed <c>X-Forwarded-For</c>.
    /// When multiple flags are enabled, a present higher-priority header that fails validation or size bounds
    /// falls through to the next enabled source; enable only headers your proxy actively overwrites or strips.
    /// </summary>
    public ForwardedHeaderSources ForwardedHeaders { get; set; } = ForwardedHeaderSources.XForwardedFor;

    /// <summary>
    /// Gets or sets the maximum number of hops peeled right-to-left from <c>X-Forwarded-For</c> or <c>Forwarded</c>
    /// (clamped to <c>1..32</c>). Defaults to <c>1</c> (single reverse proxy in front of the app).
    /// </summary>
    public int ForwardLimit { get; set; } = 1;

    /// <summary>
    /// Gets or sets an explicit escape hatch permitting <see cref="TrustForwardedHeaders"/> with an empty
    /// <see cref="TrustedProxies"/> list (for environments where an upstream firewall guarantees header integrity).
    /// Defaults to <c>false</c> (fail-closed). Even when <c>true</c>, interior hops in <c>X-Forwarded-For</c>/<c>Forwarded</c>
    /// are not peeled past the rightmost entry unless listed in <see cref="TrustedProxies"/>.
    /// </summary>
    public bool AllowAnyProxy { get; set; }

    /// <summary>
    /// Gets or sets trusted reverse-proxy IP addresses or CIDR ranges (e.g., <c>"10.0.0.0/8"</c>, <c>"127.0.0.1"</c>).
    /// Required when <see cref="TrustForwardedHeaders"/> is <c>true</c> (unless <see cref="AllowAnyProxy"/> is <c>true</c>).
    /// Whitespace-only or invalid entries throw <see cref="FormatException"/> during middleware construction.
    /// IPv4-mapped IPv6 CIDRs with prefix length <c>&gt;= 96</c> are normalized to IPv4.
    /// </summary>
    public string[] TrustedProxies { get; set; } = [];

    /// <summary>Gets or sets whether to emit multi-line request log blocks (<c>EventId 1011/1012</c>; unhandled exceptions remain compact <c>1003</c>).</summary>
    public bool PrettyRequests { get; set; }

    /// <summary>
    /// Gets or sets path prefixes matched on <c>/</c> segment boundaries and excluded from routine fast <c>&lt; 400</c> logging
    /// (slow requests and all <c>4xx</c>/<c>5xx</c> responses are still logged).
    /// </summary>
    public string[] ExcludedPaths { get; set; } =
    [
        "/health",
        "/healthz",
        "/api/healthz",
        "/swagger",
        "/_framework",
        "/favicon.ico",
    ];

    /// <summary>
    /// Gets or sets claim types checked in order to identify authenticated users in request logs.
    /// Falls back to <c>Identity.Name</c> (which may contain email/PII in Identity/OIDC apps) or <c>"auth"</c>.
    /// </summary>
    public string[] UserClaimTypes { get; set; } =
    [
        ClaimTypes.NameIdentifier,
        "sub",
        "uid",
        "user_id",
    ];
}
