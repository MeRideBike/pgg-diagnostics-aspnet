using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PGG.Diagnostics.AspNetCore.Threads;

namespace PGG.Diagnostics.AspNetCore.Middleware;

/// <summary>
/// Structured HTTP request logging middleware with noisy-path suppression, uniform thread-safe sampling,
/// slow/error escalation with optional ThreadPool snapshots, log-injection sanitization,
/// fail-closed proxy-header trust, and IPv6-safe client IP parsing.
/// </summary>
public sealed partial class RequestLogMiddleware
{
    private const int MaxPathLength = 512;
    private const int MaxMethodLength = 32;
    private const int MaxUserLength = 128;
    private const int MaxUaLength = 40;

    private readonly RequestDelegate _next;
    private readonly ILogger<RequestLogMiddleware> _log;
    private readonly RequestLogOptions _opts;
    private readonly IPNetwork[] _trustedNetworks;
    private readonly IPAddress[] _trustedAddresses;
    private readonly Func<ThreadStats.Snapshot> _captureThreadStats;

    private int _sampleCounter;

    /// <summary>Initializes a new instance of <see cref="RequestLogMiddleware"/>.</summary>
    /// <param name="next">Next middleware delegate.</param>
    /// <param name="log">Target logger.</param>
    /// <param name="opts">Middleware options.</param>
    public RequestLogMiddleware(
        RequestDelegate next,
        ILogger<RequestLogMiddleware> log,
        IOptions<RequestLogOptions> opts)
        : this(next, log, opts, ThreadStats.Capture)
    {
    }

    internal RequestLogMiddleware(
        RequestDelegate next,
        ILogger<RequestLogMiddleware> log,
        IOptions<RequestLogOptions> opts,
        Func<ThreadStats.Snapshot> captureThreadStats)
    {
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(opts);
        ArgumentNullException.ThrowIfNull(captureThreadStats);

        _next = next;
        _log = log;
        _opts = opts.Value ?? new RequestLogOptions();
        _captureThreadStats = captureThreadStats;
        (_trustedNetworks, _trustedAddresses) = ParseTrustedProxies(_opts.TrustedProxies);
    }

    /// <summary>Processes an HTTP request and emits structured timing and diagnostic logs.</summary>
    /// <param name="context">Current HTTP context.</param>
    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        string path = Sanitize(context.Request.Path.Value ?? "/", MaxPathLength);
        string method = Sanitize(context.Request.Method, MaxMethodLength);
        bool skipDefault = IsExcludedPath(path, _opts.ExcludedPaths);

        long startTimestamp = Stopwatch.GetTimestamp();
        int status = 0;
        bool threw = false;

        try
        {
            await _next(context).ConfigureAwait(false);
            status = context.Response.StatusCode;
        }
        catch (Exception ex)
        {
            threw = true;
            status = StatusCodes.Status500InternalServerError;
            double errorMs = Math.Round(Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds, 1);
            string ip = GetClientIp(context);
            string user = GetUser(context);
            string ua = GetUaShort(context);
            RequestLogMessages.RequestError(_log, method, path, errorMs, status, ip, user, ua, ex);

            if (_opts.LogThreadPoolSnapshot)
                LogThreadPoolSnapshot();

            throw;
        }
        finally
        {
            if (!threw)
            {
                double ms = Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;
                bool isSlow = ms >= _opts.SlowRequestMs;
                bool isServerError = status >= StatusCodes.Status500InternalServerError;
                bool shouldLog = !skipDefault || isSlow || isServerError;

                if (!shouldLog && _opts.SampleEveryN >= 1 && status < StatusCodes.Status400BadRequest)
                {
                    uint n = unchecked((uint)Interlocked.Increment(ref _sampleCounter));
                    shouldLog = n % (uint)_opts.SampleEveryN == 0;
                }

                if (shouldLog)
                {
                    string ip = GetClientIp(context);
                    string user = GetUser(context);
                    string ua = GetUaShort(context);
                    double dur = Math.Round(ms, 1);
                    bool warn = isServerError || status >= StatusCodes.Status400BadRequest || isSlow;

                    if (_opts.PrettyRequests)
                    {
                        if (warn)
                            RequestLogMessages.RequestWarnPretty(_log, method, path, dur, status, ip, user, ua);
                        else
                            RequestLogMessages.RequestInfoPretty(_log, method, path, dur, status, ip, user, ua);
                    }
                    else
                    {
                        if (warn)
                            RequestLogMessages.RequestWarn(_log, method, path, dur, status, ip, user, ua);
                        else
                            RequestLogMessages.RequestInfo(_log, method, path, dur, status, ip, user, ua);
                    }

                    if (_opts.LogThreadPoolSnapshot && warn)
                        LogThreadPoolSnapshot();
                }
            }
        }
    }

    internal string GetClientIp(HttpContext context)
    {
        IPAddress? remote = context.Connection.RemoteIpAddress;
        bool honorProxyHeaders = _opts.TrustForwardedHeaders && IsTrustedProxy(remote);

        if (honorProxyHeaders)
        {
            if (context.Request.Headers.TryGetValue("Forwarded", out var fwd) && !string.IsNullOrWhiteSpace(fwd))
            {
                string? parsed = ParseForwardedFor(fwd.ToString());
                if (parsed is not null)
                    return parsed;
            }

            if (context.Request.Headers.TryGetValue("CF-Connecting-IP", out var cf) && !string.IsNullOrWhiteSpace(cf))
            {
                string? parsed = TryNormalizeIp(cf.ToString());
                if (parsed is not null)
                    return parsed;
            }

            if (context.Request.Headers.TryGetValue("X-Real-IP", out var xr) && !string.IsNullOrWhiteSpace(xr))
            {
                string? parsed = TryNormalizeIp(xr.ToString());
                if (parsed is not null)
                    return parsed;
            }

            if (context.Request.Headers.TryGetValue("X-Forwarded-For", out var xff) && !string.IsNullOrWhiteSpace(xff))
            {
                string? parsed = PickClientFromXff(xff.ToString());
                if (parsed is not null)
                    return parsed;
            }
        }

        return remote is null ? "unknown" : FormatIp(remote);
    }

    internal static string? ParseForwardedFor(string header)
    {
        string? first = null;
        try
        {
            foreach (Match m in ForwardedForRegex().Matches(header))
            {
                string val = m.Groups["val"].Value.Trim();
                if (val.Length >= 2 && val[0] == '"' && val[^1] == '"')
                    val = val[1..^1];

                string? normalized = TryNormalizeIp(val);
                if (normalized is null)
                    continue;

                first ??= normalized;
                if (IPAddress.TryParse(normalized, out IPAddress? ip) && IsPublic(ip))
                    return normalized;
            }
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }

        return first;
    }

    internal static string? PickClientFromXff(string xff)
    {
        string? first = null;
        foreach (string token in xff.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string? normalized = TryNormalizeIp(token);
            if (normalized is null)
                continue;

            first ??= normalized;
            if (IPAddress.TryParse(normalized, out IPAddress? ip) && IsPublic(ip))
                return normalized;
        }

        return first;
    }

    internal static string? TryNormalizeIp(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        string s = raw.Trim();
        if (s.Length > 128)
            return null;

        // 1) Bracketed IPv6, with optional :port (e.g. "[2001:db8::1]" or "[2001:db8::1]:443")
        if (s[0] == '[')
        {
            int rb = s.IndexOf(']', StringComparison.Ordinal);
            if (rb <= 1)
                return null;

            string inner = s[1..rb];
            if (rb + 1 < s.Length)
            {
                if (s[rb + 1] != ':' || !ushort.TryParse(s[(rb + 2)..], out _))
                    return null;
            }

            return IPAddress.TryParse(inner, out IPAddress? v6) ? FormatIp(v6) : null;
        }

        // 2) Direct valid IPv4 or bare IPv6 (must run before any ':' port stripping to avoid truncating IPv6!)
        if (IPAddress.TryParse(s, out IPAddress? direct))
            return FormatIp(direct);

        // 3) IPv4:port or ::ffff:IPv4:port
        int lastColon = s.LastIndexOf(':');
        if (lastColon > 0 && lastColon + 1 < s.Length && ushort.TryParse(s[(lastColon + 1)..], out _))
        {
            string host = s[..lastColon];
            if (IPAddress.TryParse(host, out IPAddress? hostIp) &&
                (hostIp.AddressFamily == AddressFamily.InterNetwork || hostIp.IsIPv4MappedToIPv6))
            {
                return FormatIp(hostIp);
            }
        }

        return null;
    }

    internal static bool IsPublic(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6)
            ip = ip.MapToIPv4();

        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any))
            return false;

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            Span<byte> b = stackalloc byte[4];
            if (!ip.TryWriteBytes(b, out _))
                return false;

            if (b[0] == 0) return false;                                // 0.0.0.0/8
            if (b[0] == 10) return false;                               // 10.0.0.0/8
            if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return false; // 100.64.0.0/10 (CGNAT)
            if (b[0] == 127) return false;                              // 127.0.0.0/8
            if (b[0] == 169 && b[1] == 254) return false;               // 169.254.0.0/16 (link-local)
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return false;  // 172.16.0.0/12
            if (b[0] == 192 && b[1] == 168) return false;               // 192.168.0.0/16
            if (b[0] >= 224) return false;                              // 224.0.0.0/4 multicast + 240.0.0.0/4 reserved
            return true;
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            Span<byte> v6 = stackalloc byte[16];
            if (!ip.TryWriteBytes(v6, out _))
                return false;

            if ((v6[0] & 0xFE) == 0xFC) return false;                   // fc00::/7 (ULA)
            if (v6[0] == 0xFE && (v6[1] & 0xC0) == 0x80) return false;  // fe80::/10 (link-local)
            if (v6[0] == 0xFF) return false;                            // ff00::/8 (multicast)
            return true;
        }

        return false;
    }

    internal static string GetUaShort(HttpContext context)
    {
        if (!context.Request.Headers.TryGetValue("User-Agent", out var uaVal))
            return "-";

        string ua = Sanitize(uaVal.ToString(), 256);
        if (ua.Length == 0)
            return "-";

        int i = ua.IndexOf("Edg/", StringComparison.OrdinalIgnoreCase);
        if (i >= 0) return "edge/" + ReadMajor(ua, i + 4);

        i = ua.IndexOf("Chrome/", StringComparison.OrdinalIgnoreCase);
        if (i >= 0) return "chrome/" + ReadMajor(ua, i + 7);

        i = ua.IndexOf("Firefox/", StringComparison.OrdinalIgnoreCase);
        if (i >= 0) return "firefox/" + ReadMajor(ua, i + 8);

        if (ua.Contains("Safari/", StringComparison.OrdinalIgnoreCase))
        {
            i = ua.IndexOf("Version/", StringComparison.OrdinalIgnoreCase);
            return i >= 0 ? "safari/" + ReadMajor(ua, i + 8) : "safari";
        }

        return ua.Length <= MaxUaLength ? ua : ua[..MaxUaLength];

        static string ReadMajor(string s, int start)
        {
            int j = start;
            while (j < s.Length && (char.IsAsciiDigit(s[j]) || s[j] == '.'))
                j++;
            if (j <= start)
                return "?";

            ReadOnlySpan<char> ver = s.AsSpan(start, j - start);
            int dot = ver.IndexOf('.');
            return (dot > 0 ? ver[..dot] : ver).ToString();
        }
    }

    private string GetUser(HttpContext context)
    {
        var user = context.User;
        if (user.Identity?.IsAuthenticated != true)
            return "anon";

        string[]? claimTypes = _opts.UserClaimTypes;
        if (claimTypes is not null)
        {
            foreach (string ct in claimTypes)
            {
                if (string.IsNullOrWhiteSpace(ct))
                    continue;
                string? val = user.FindFirst(ct)?.Value;
                if (!string.IsNullOrWhiteSpace(val))
                    return Sanitize(val, MaxUserLength);
            }
        }

        return Sanitize(user.Identity?.Name ?? "auth", MaxUserLength);
    }

    private void LogThreadPoolSnapshot()
    {
        ThreadStats.Snapshot s = _captureThreadStats();
        RequestLogMessages.ThreadPoolInfo(_log, s.WorkersUsed, s.WorkersMax, s.IoUsed, s.IoMax, s.ProcessThreads);
    }

    private bool IsTrustedProxy(IPAddress? remote)
    {
        if (_trustedNetworks.Length == 0 && _trustedAddresses.Length == 0)
            return true;

        if (remote is null)
            return false;

        if (remote.IsIPv4MappedToIPv6)
            remote = remote.MapToIPv4();

        foreach (IPAddress addr in _trustedAddresses)
        {
            if (addr.Equals(remote))
                return true;
        }

        foreach (IPNetwork net in _trustedNetworks)
        {
            if (net.Contains(remote))
                return true;
        }

        return false;
    }

    private static (IPNetwork[] Networks, IPAddress[] Addresses) ParseTrustedProxies(string[]? entries)
    {
        if (entries is null || entries.Length == 0)
            return ([], []);

        var nets = new List<IPNetwork>();
        var addrs = new List<IPAddress>();

        foreach (string raw in entries)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;

            string entry = raw.Trim();
            if (IPNetwork.TryParse(entry, out IPNetwork net))
            {
                nets.Add(net);
                continue;
            }

            if (IPAddress.TryParse(entry, out IPAddress? addr))
            {
                addrs.Add(addr.IsIPv4MappedToIPv6 ? addr.MapToIPv4() : addr);
                continue;
            }

            throw new FormatException($"Invalid TrustedProxies entry '{entry}'. Expected an IP address or CIDR range.");
        }

        return (nets.ToArray(), addrs.ToArray());
    }

    private static bool IsExcludedPath(string path, string[]? excludedPaths)
    {
        if (excludedPaths is null || excludedPaths.Length == 0)
            return false;

        foreach (string prefix in excludedPaths)
        {
            if (string.IsNullOrWhiteSpace(prefix))
                continue;
            if (path.Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string FormatIp(IPAddress ip) =>
        (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString();

    private static string Sanitize(string input, int maxLength)
    {
        if (input.Length == 0)
            return string.Empty;

        int len = Math.Min(input.Length, maxLength);
        bool needsClean = len != input.Length;
        if (!needsClean)
        {
            for (int i = 0; i < len; i++)
            {
                if (char.IsControl(input[i]))
                {
                    needsClean = true;
                    break;
                }
            }
        }

        if (!needsClean)
            return input;

        return string.Create(len, input, static (span, src) =>
        {
            for (int i = 0; i < span.Length; i++)
                span[i] = char.IsControl(src[i]) ? ' ' : src[i];
        });
    }

    [GeneratedRegex(@"(?i)\bfor=\s*(?<val>[^;,\s]+)", RegexOptions.None, matchTimeoutMilliseconds: 100)]
    private static partial Regex ForwardedForRegex();
}
