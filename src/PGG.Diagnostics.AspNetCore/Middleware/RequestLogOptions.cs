using System.Security.Claims;

namespace PGG.Diagnostics.AspNetCore.Middleware;

/// <summary>Configuration options for <see cref="RequestLogMiddleware"/>.</summary>
public sealed class RequestLogOptions
{
    /// <summary>Gets or sets the duration threshold in milliseconds above which requests log as warnings.</summary>
    public int SlowRequestMs { get; set; } = 750;

    /// <summary>Gets or sets sampling ratio for routine successful excluded-path requests (<c>1</c> logs all, <c>20</c> logs 1 in 20, <c>0</c> logs none).</summary>
    public int SampleEveryN { get; set; } = 20;

    /// <summary>Gets or sets whether to append a ThreadPool snapshot on slow or error responses.</summary>
    public bool LogThreadPoolSnapshot { get; set; } = true;

    /// <summary>
    /// Gets or sets whether to honor proxy headers (<c>Forwarded</c>, <c>CF-Connecting-IP</c>, <c>X-Real-IP</c>, <c>X-Forwarded-For</c>).
    /// Defaults to <c>false</c> (fail-closed against header spoofing).
    /// </summary>
    public bool TrustForwardedHeaders { get; set; }

    /// <summary>
    /// Gets or sets optional trusted reverse-proxy IP addresses or CIDR ranges (e.g., <c>"10.0.0.0/8"</c>, <c>"127.0.0.1"</c>).
    /// When non-empty and <see cref="TrustForwardedHeaders"/> is <c>true</c>, forwarded headers are honored only if the immediate
    /// remote IP matches one of these entries.
    /// </summary>
    public string[] TrustedProxies { get; set; } = [];

    /// <summary>Gets or sets whether to emit multi-line request log blocks.</summary>
    public bool PrettyRequests { get; set; }

    /// <summary>Gets or sets path prefixes excluded from routine 2xx/3xx logging (still logged on slow requests or 5xx errors).</summary>
    public string[] ExcludedPaths { get; set; } =
    [
        "/health",
        "/healthz",
        "/api/healthz",
        "/swagger",
        "/_framework",
        "/favicon.ico",
    ];

    /// <summary>Gets or sets claim types checked in order to identify authenticated users in request logs.</summary>
    public string[] UserClaimTypes { get; set; } =
    [
        ClaimTypes.NameIdentifier,
        "sub",
        "uid",
        "user_id",
    ];
}
