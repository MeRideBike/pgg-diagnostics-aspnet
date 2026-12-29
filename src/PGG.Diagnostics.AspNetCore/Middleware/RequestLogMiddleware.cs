using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using PGG.Diagnostics.AspNetCore.Logging;
using PGG.Diagnostics.AspNetCore.Threads;

namespace PGG.Diagnostics.AspNetCore.Middleware;

/// <summary>
/// Structured HTTP request logging middleware with segment-boundary noisy-path suppression, uniform thread-safe sampling,
/// slow/4xx/5xx escalation with cooldown-gated ThreadPool snapshots, client-abort handling, log-injection sanitization,
/// fail-closed proxy-header trust with right-to-left hop peeling, and IPv6-safe canonical client IP parsing.
/// </summary>
public sealed class RequestLogMiddleware
{
    private const int MaxPathLength = 512;
    private const int MaxMethodLength = 32;
    private const int MaxUserLength = 128;
    private const int MaxUaLength = 40;
    private const int MaxUaRawLength = 256;
    private const int MaxIpLength = 128;
    private const int MaxForwardedHeaderLength = 2048;
    private const int MaxHeaderValues = 32;
    private const int MaxForwardLimit = 32;
    private const int StatusClientClosedRequest = 499;

    private readonly RequestDelegate _next;
    private readonly ILogger<RequestLogMiddleware> _log;
    private readonly RequestLogOptions _opts;
    private readonly IPNetwork[] _trustedNetworks;
    private readonly IPAddress[] _trustedAddresses;
    private readonly bool _hasExplicitTrustedProxies;
    private readonly Func<ThreadStats.Snapshot> _captureThreadStats;
    private readonly TimeProvider _timeProvider;

    private int _sampleCounter;
    private long _lastSnapshotTimestamp = long.MinValue;

    /// <summary>Initializes a new instance of <see cref="RequestLogMiddleware"/>.</summary>
    /// <param name="next">Next middleware delegate.</param>
    /// <param name="log">Target logger.</param>
    /// <param name="opts">Middleware options.</param>
    public RequestLogMiddleware(
        RequestDelegate next,
        ILogger<RequestLogMiddleware> log,
        IOptions<RequestLogOptions> opts)
        : this(next, log, opts, ThreadStats.Capture, TimeProvider.System)
    {
    }

    internal RequestLogMiddleware(
        RequestDelegate next,
        ILogger<RequestLogMiddleware> log,
        IOptions<RequestLogOptions> opts,
        Func<ThreadStats.Snapshot> captureThreadStats,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(opts);
        ArgumentNullException.ThrowIfNull(captureThreadStats);

        _next = next;
        _log = log;
        _opts = opts.Value ?? new RequestLogOptions();
        _captureThreadStats = captureThreadStats;
        _timeProvider = timeProvider ?? TimeProvider.System;
        (_trustedNetworks, _trustedAddresses) = ParseTrustedProxies(_opts.TrustedProxies);
        _hasExplicitTrustedProxies = _trustedNetworks.Length > 0 || _trustedAddresses.Length > 0;

        if (_opts.TrustForwardedHeaders && !_opts.AllowAnyProxy && !_hasExplicitTrustedProxies)
        {
            throw new InvalidOperationException(
                "TrustForwardedHeaders is true but TrustedProxies is empty. Configure TrustedProxies with your reverse-proxy IPs/CIDRs, or set AllowAnyProxy = true only if an upstream firewall guarantees header integrity.");
        }
    }

    /// <summary>Processes an HTTP request and emits structured timing and diagnostic logs.</summary>
    /// <param name="context">Current HTTP context.</param>
    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        string rawPath = string.IsNullOrEmpty(context.Request.Path.Value) ? "/" : context.Request.Path.Value;
        bool skipDefault = IsExcludedPath(rawPath, _opts.ExcludedPaths);

        long startTimestamp = _timeProvider.GetTimestamp();
        int status = 0;
        bool threw = false;

        try
        {
            await _next(context).ConfigureAwait(false);
            status = context.Response.StatusCode;
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            threw = true;
            if (_log.IsEnabled(LogLevel.Information))
            {
                status = context.Response.HasStarted ? context.Response.StatusCode : StatusClientClosedRequest;
                double abortMs = Math.Round(_timeProvider.GetElapsedTime(startTimestamp).TotalMilliseconds, 1);
                string path = LogSanitizer.Sanitize(rawPath, MaxPathLength);
                string method = LogSanitizer.Sanitize(context.Request.Method, MaxMethodLength);
                string ip = GetClientIp(context);
                string user = GetUser(context);
                string ua = GetUaShort(context);
                RequestLogMessages.RequestAborted(_log, method, path, abortMs, status, ip, user, ua);
            }

            throw;
        }
        catch (Exception ex)
        {
            threw = true;
            if (_log.IsEnabled(LogLevel.Error))
            {
                status = context.Response.HasStarted ? context.Response.StatusCode : StatusCodes.Status500InternalServerError;
                double errorMs = Math.Round(_timeProvider.GetElapsedTime(startTimestamp).TotalMilliseconds, 1);
                string path = LogSanitizer.Sanitize(rawPath, MaxPathLength);
                string method = LogSanitizer.Sanitize(context.Request.Method, MaxMethodLength);
                string ip = GetClientIp(context);
                string user = GetUser(context);
                string ua = GetUaShort(context);
                RequestLogMessages.RequestError(_log, method, path, errorMs, status, ip, user, ua, ex);
            }

            if (_opts.LogThreadPoolSnapshot)
                TryLogThreadPoolSnapshot();

            throw;
        }
        finally
        {
            if (!threw)
            {
                double ms = _timeProvider.GetElapsedTime(startTimestamp).TotalMilliseconds;
                bool isSlow = _opts.SlowRequestMs > 0 && ms >= _opts.SlowRequestMs;
                bool isError = status >= StatusCodes.Status400BadRequest;
                bool shouldLog = !skipDefault || isSlow || isError;

                int sampleEvery = Math.Max(0, _opts.SampleEveryN);
                if (!shouldLog && sampleEvery >= 1)
                {
                    uint n = unchecked((uint)Interlocked.Increment(ref _sampleCounter));
                    shouldLog = n % (uint)sampleEvery == 0;
                }

                if (shouldLog)
                {
                    bool warn = isError || isSlow;
                    LogLevel targetLevel = warn ? LogLevel.Warning : LogLevel.Information;
                    if (_log.IsEnabled(targetLevel))
                    {
                        string path = LogSanitizer.Sanitize(rawPath, MaxPathLength);
                        string method = LogSanitizer.Sanitize(context.Request.Method, MaxMethodLength);
                        string ip = GetClientIp(context);
                        string user = GetUser(context);
                        string ua = GetUaShort(context);
                        double dur = Math.Round(ms, 1);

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
                    }

                    if (_opts.LogThreadPoolSnapshot && warn)
                        TryLogThreadPoolSnapshot();
                }
            }
        }
    }

    internal string GetClientIp(HttpContext context)
    {
        IPAddress? remote = context.Connection.RemoteIpAddress;
        bool honorProxyHeaders = _opts.TrustForwardedHeaders && IsImmediateProxyTrusted(remote);

        if (honorProxyHeaders && _opts.ForwardedHeaders != ForwardedHeaderSources.None)
        {
            int forwardLimit = Math.Clamp(_opts.ForwardLimit, 1, MaxForwardLimit);
            Func<IPAddress, bool> hopIsTrusted = IsExplicitlyTrustedProxy;

            if (_opts.ForwardedHeaders.HasFlag(ForwardedHeaderSources.Forwarded) &&
                TryReadBoundedHeader(context.Request.Headers, "Forwarded", out string? fwd))
            {
                string? parsed = PickClientFromForwarded(fwd!, forwardLimit, hopIsTrusted);
                if (parsed is not null)
                    return parsed;
            }

            if (_opts.ForwardedHeaders.HasFlag(ForwardedHeaderSources.CfConnectingIp) &&
                TryReadBoundedHeader(context.Request.Headers, "CF-Connecting-IP", out string? cf))
            {
                if (TryNormalizeIp(cf.AsSpan(), out _, out string? parsed))
                    return parsed!;
            }

            if (_opts.ForwardedHeaders.HasFlag(ForwardedHeaderSources.XRealIp) &&
                TryReadBoundedHeader(context.Request.Headers, "X-Real-IP", out string? xr))
            {
                if (TryNormalizeIp(xr.AsSpan(), out _, out string? parsed))
                    return parsed!;
            }

            if (_opts.ForwardedHeaders.HasFlag(ForwardedHeaderSources.XForwardedFor) &&
                TryReadBoundedHeader(context.Request.Headers, "X-Forwarded-For", out string? xff))
            {
                string? parsed = PickClientFromXff(xff!, forwardLimit, hopIsTrusted);
                if (parsed is not null)
                    return parsed;
            }
        }

        return remote is null ? "unknown" : FormatIp(remote);
    }

    /// <summary>
    /// Walks RFC 7239 <c>Forwarded</c> elements right-to-left using a quote-aware scanner (no regex),
    /// matching exact <c>for</c> parameter keys only, peeling trusted proxy hops up to <paramref name="forwardLimit"/>,
    /// and failing closed on obfuscated (<c>_hidden</c>, <c>unknown</c>), duplicate, missing, or malformed tokens.
    /// </summary>
    internal static string? PickClientFromForwarded(
        string header,
        int forwardLimit,
        Func<IPAddress, bool> isTrustedProxy)
    {
        if (string.IsNullOrWhiteSpace(header) || header.Length > MaxForwardedHeaderLength)
            return null;

        int maxHops = Math.Clamp(forwardLimit, 1, MaxForwardLimit);
        var elements = new List<(int Start, int Length)>(8);
        if (!TrySplitOutsideQuotes(header.AsSpan(), ',', MaxHeaderValues, elements))
            return null;

        int hops = 0;
        var parameters = new List<(int Start, int Length)>(8);

        for (int idx = elements.Count - 1; idx >= 0; idx--)
        {
            (int start, int length) = elements[idx];
            ReadOnlySpan<char> element = header.AsSpan(start, length).Trim();
            if (element.IsEmpty)
                continue;

            parameters.Clear();
            if (!TrySplitOutsideQuotes(element, ';', MaxHeaderValues, parameters))
                return null;

            string? forValue = null;
            for (int p = 0; p < parameters.Count; p++)
            {
                (int pStart, int pLen) = parameters[p];
                ReadOnlySpan<char> param = element.Slice(pStart, pLen).Trim();
                if (param.IsEmpty)
                    continue;

                int eq = param.IndexOf('=');
                if (eq <= 0)
                    return null;

                ReadOnlySpan<char> key = param[..eq].Trim();
                if (!key.Equals("for".AsSpan(), StringComparison.OrdinalIgnoreCase))
                    continue;

                if (forValue is not null)
                    return null; // Duplicate for= parameter in a single element: fail closed.

                ReadOnlySpan<char> rawVal = param[(eq + 1)..].Trim();
                if (!TryUnquoteRfcToken(rawVal, out forValue))
                    return null;
            }

            if (forValue is null)
                return null; // Element lacks for=: fail closed instead of skipping left.

            if (!TryNormalizeIp(forValue.AsSpan(), out IPAddress? ip, out string? formatted))
                return null; // Obfuscated (_hidden, unknown) or malformed: fail closed.

            hops++;
            if (hops >= maxHops || !isTrustedProxy(ip!))
                return formatted;
        }

        return null;
    }

    /// <summary>
    /// Walks <c>X-Forwarded-For</c> right-to-left without splitting allocations, peeling trusted proxy hops
    /// up to <paramref name="forwardLimit"/> and failing closed on any malformed token.
    /// </summary>
    internal static string? PickClientFromXff(
        string xff,
        int forwardLimit,
        Func<IPAddress, bool> isTrustedProxy)
    {
        if (string.IsNullOrWhiteSpace(xff) || xff.Length > MaxForwardedHeaderLength)
            return null;

        int maxHops = Math.Clamp(forwardLimit, 1, MaxForwardLimit);
        ReadOnlySpan<char> span = xff.AsSpan();
        int end = span.Length;
        int hops = 0;
        int tokens = 0;

        while (end > 0)
        {
            int comma = span[..end].LastIndexOf(',');
            int tokenStart = comma >= 0 ? comma + 1 : 0;
            ReadOnlySpan<char> token = span[tokenStart..end].Trim();
            end = comma >= 0 ? comma : 0;

            if (token.IsEmpty)
                continue;

            if (++tokens > MaxHeaderValues)
                return null;

            if (!TryNormalizeIp(token, out IPAddress? ip, out string? formatted))
                return null; // Fail closed on malformed/unparseable entry.

            hops++;
            if (hops >= maxHops || !isTrustedProxy(ip!))
                return formatted;
        }

        return null;
    }

    internal static string? TryNormalizeIp(string? raw) =>
        raw is not null && TryNormalizeIp(raw.AsSpan(), out _, out string? formatted) ? formatted : null;

    internal static bool TryNormalizeIp(ReadOnlySpan<char> raw, out IPAddress? normalizedIp, out string? formatted)
    {
        normalizedIp = null;
        formatted = null;

        ReadOnlySpan<char> s = raw.Trim();
        if (s.IsEmpty || s.Length > MaxIpLength)
            return false;

        // Reject IPv6 zone identifiers (e.g., fe80::1%eth0 or %12).
        if (s.IndexOf('%') >= 0)
            return false;

        // 1) Bracketed IPv6, with optional :port (e.g. "[2606:2800:220:1:248:1893:25c8:1946]" or "[...]:443")
        if (s[0] == '[')
        {
            int rb = s.IndexOf(']');
            if (rb <= 1)
                return false;

            ReadOnlySpan<char> inner = s[1..rb];
            if (rb + 1 < s.Length)
            {
                if (s[rb + 1] != ':' ||
                    !ushort.TryParse(s[(rb + 2)..], NumberStyles.None, CultureInfo.InvariantCulture, out _))
                {
                    return false;
                }
            }

            if (IPAddress.TryParse(inner, out IPAddress? v6) && v6.AddressFamily == AddressFamily.InterNetworkV6)
            {
                normalizedIp = v6.IsIPv4MappedToIPv6 ? v6.MapToIPv4() : v6;
                formatted = normalizedIp.ToString();
                return true;
            }

            return false;
        }

        // 2) Direct canonical IPv4 or bare IPv6 (runs before ':' port stripping to avoid truncating IPv6).
        if (IPAddress.TryParse(s, out IPAddress? direct))
        {
            if (direct.AddressFamily == AddressFamily.InterNetwork && !IsCanonicalIpv4(s))
                return false;

            normalizedIp = direct.IsIPv4MappedToIPv6 ? direct.MapToIPv4() : direct;
            formatted = normalizedIp.ToString();
            return true;
        }

        // 3) IPv4:port or ::ffff:IPv4:port
        int lastColon = s.LastIndexOf(':');
        if (lastColon > 0 && lastColon + 1 < s.Length &&
            ushort.TryParse(s[(lastColon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out _))
        {
            ReadOnlySpan<char> host = s[..lastColon];
            if (IPAddress.TryParse(host, out IPAddress? hostIp))
            {
                bool okV4 = hostIp.AddressFamily == AddressFamily.InterNetwork && IsCanonicalIpv4(host);
                bool okMapped = hostIp.IsIPv4MappedToIPv6;
                if (okV4 || okMapped)
                {
                    normalizedIp = hostIp.IsIPv4MappedToIPv6 ? hostIp.MapToIPv4() : hostIp;
                    formatted = normalizedIp.ToString();
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Determines whether an IP address is globally routable per RFC 6890 / IANA special-purpose registries.
    /// </summary>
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

            if (b[0] == 0) return false;                                // 0.0.0.0/8 (this host)
            if (b[0] == 10) return false;                               // 10.0.0.0/8 (RFC 1918)
            if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return false; // 100.64.0.0/10 (CGNAT)
            if (b[0] == 127) return false;                              // 127.0.0.0/8 (loopback)
            if (b[0] == 169 && b[1] == 254) return false;               // 169.254.0.0/16 (link-local)
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return false;  // 172.16.0.0/12 (RFC 1918)
            if (b[0] == 192 && b[1] == 0 && b[2] == 0) return false;    // 192.0.0.0/24 (IETF protocol)
            if (b[0] == 192 && b[1] == 0 && b[2] == 2) return false;    // 192.0.2.0/24 (TEST-NET-1)
            if (b[0] == 192 && b[1] == 88 && b[2] == 99) return false;  // 192.88.99.0/24 (deprecated 6to4 relay)
            if (b[0] == 192 && b[1] == 168) return false;               // 192.168.0.0/16 (RFC 1918)
            if (b[0] == 198 && (b[1] == 18 || b[1] == 19)) return false; // 198.18.0.0/15 (benchmarking)
            if (b[0] == 198 && b[1] == 51 && b[2] == 100) return false; // 198.51.100.0/24 (TEST-NET-2)
            if (b[0] == 203 && b[1] == 0 && b[2] == 113) return false;  // 203.0.113.0/24 (TEST-NET-3)
            if (b[0] >= 224) return false;                              // 224.0.0.0/4 multicast + 240.0.0.0/4 reserved
            return true;
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            Span<byte> v6 = stackalloc byte[16];
            if (!ip.TryWriteBytes(v6, out _))
                return false;

            // Require IANA Global Unicast (2000::/3). Automatically excludes ::/96, ::ffff:0:0:0/96,
            // 64:ff9b::/96, 64:ff9b:1::/48, 100::/64, fc00::/7, fe80::/10, fec0::/10, ff00::/8.
            if ((v6[0] & 0xE0) != 0x20)
                return false;

            if (v6[0] == 0x20 && v6[1] == 0x01)
            {
                if (v6[2] == 0x00 && v6[3] == 0x00) return false; // 2001::/32 (Teredo)
                if (v6[2] == 0x00 && v6[3] == 0x02 && v6[4] == 0x00 && v6[5] == 0x00) return false; // 2001:2::/48 (benchmarking)
                if (v6[2] == 0x00 && (v6[3] & 0xF0) is 0x10 or 0x20) return false; // 2001:10::/28 & 2001:20::/28 (ORCHID/v2)
                if (v6[2] == 0x0D && v6[3] == 0xB8) return false; // 2001:db8::/32 (documentation)
            }

            if (v6[0] == 0x20 && v6[1] == 0x02) return false;                           // 2002::/16 (6to4)
            if (v6[0] == 0x3F && v6[1] == 0xFF && (v6[2] & 0xF0) == 0x00) return false; // 3fff::/20 (RFC 9637 doc)
            return true;
        }

        return false;
    }

    internal static string GetUaShort(HttpContext context)
    {
        if (!context.Request.Headers.TryGetValue("User-Agent", out StringValues uaValues) || uaValues.Count == 0)
            return "-";

        string? firstRaw = uaValues[0];
        if (string.IsNullOrEmpty(firstRaw))
            return "-";

        string ua = LogSanitizer.Sanitize(firstRaw, MaxUaRawLength);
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

        return LogSanitizer.Sanitize(ua, MaxUaLength);

        static string ReadMajor(string s, int start)
        {
            int j = start;
            while (j < s.Length && (char.IsAsciiDigit(s[j]) || s[j] == '.'))
                j++;
            if (j <= start)
                return "?";

            ReadOnlySpan<char> ver = s.AsSpan(start, j - start);
            int dot = ver.IndexOf('.');
            if (dot == 0)
                return "?";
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
                    return LogSanitizer.Sanitize(val, MaxUserLength);
            }
        }

        string? name = user.Identity?.Name;
        return LogSanitizer.Sanitize(string.IsNullOrWhiteSpace(name) ? "auth" : name, MaxUserLength);
    }

    private void TryLogThreadPoolSnapshot()
    {
        if (!_log.IsEnabled(LogLevel.Information))
            return;

        int cooldownMs = Math.Max(0, _opts.ThreadPoolSnapshotCooldownMs);
        if (cooldownMs > 0)
        {
            long cooldownTicks = (long)(cooldownMs * (_timeProvider.TimestampFrequency / 1000.0));
            long now = _timeProvider.GetTimestamp();
            long last = Volatile.Read(ref _lastSnapshotTimestamp);
            if (last != long.MinValue && now - last < cooldownTicks)
                return;

            if (Interlocked.CompareExchange(ref _lastSnapshotTimestamp, now, last) != last)
                return;
        }

        ThreadStats.Snapshot s = _captureThreadStats();
        RequestLogMessages.ThreadPoolInfo(
            _log,
            s.WorkersUsed,
            s.WorkersMax,
            s.WorkersAvail,
            s.IoUsed,
            s.IoMax,
            s.ProcessThreads,
            s.Pending);
    }

    private bool IsImmediateProxyTrusted(IPAddress? remote)
    {
        if (!_hasExplicitTrustedProxies)
            return _opts.AllowAnyProxy;

        return remote is not null && IsExplicitlyTrustedProxy(remote);
    }

    private bool IsExplicitlyTrustedProxy(IPAddress remote)
    {
        if (!_hasExplicitTrustedProxies)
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
                throw new FormatException("TrustedProxies contains a null, empty, or whitespace-only entry.");

            string entry = raw.Trim();
            if (IPNetwork.TryParse(entry, out IPNetwork net))
            {
                if (net.BaseAddress.IsIPv4MappedToIPv6 && net.PrefixLength >= 96)
                    net = new IPNetwork(net.BaseAddress.MapToIPv4(), net.PrefixLength - 96);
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

            if (path.Equals(prefix, StringComparison.OrdinalIgnoreCase))
                return true;

            if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                (prefix.EndsWith('/') || path[prefix.Length] == '/'))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryReadBoundedHeader(IHeaderDictionary headers, string name, out string? value)
    {
        value = null;
        if (!headers.TryGetValue(name, out StringValues sv) || sv.Count == 0 || sv.Count > MaxHeaderValues)
            return false;

        int totalLen = 0;
        for (int i = 0; i < sv.Count; i++)
        {
            string? part = sv[i];
            if (part is not null)
                totalLen += part.Length;
            if (i > 0)
                totalLen++;
            if (totalLen > MaxForwardedHeaderLength)
                return false;
        }

        string combined = sv.ToString();
        if (string.IsNullOrWhiteSpace(combined) || combined.Length > MaxForwardedHeaderLength)
            return false;

        value = combined;
        return true;
    }

    private static bool TrySplitOutsideQuotes(
        ReadOnlySpan<char> input,
        char separator,
        int maxSegments,
        List<(int Start, int Length)> segments)
    {
        bool inQuotes = false;
        bool escaped = false;
        int start = 0;

        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];
            if (inQuotes)
            {
                if (escaped)
                {
                    escaped = false;
                }
                else if (c == '\\')
                {
                    escaped = true;
                }
                else if (c == '"')
                {
                    inQuotes = false;
                }

                continue;
            }

            if (c == '"')
            {
                inQuotes = true;
            }
            else if (c == separator)
            {
                if (segments.Count >= maxSegments)
                    return false;
                segments.Add((start, i - start));
                start = i + 1;
            }
        }

        if (inQuotes)
            return false; // Unterminated quoted string: fail closed.

        if (segments.Count >= maxSegments)
            return false;

        segments.Add((start, input.Length - start));
        return true;
    }

    private static bool TryUnquoteRfcToken(ReadOnlySpan<char> raw, out string? result)
    {
        result = null;
        if (raw.IsEmpty)
            return false;

        if (raw[0] != '"')
        {
            if (raw.IndexOfAny('"', '\\') >= 0)
                return false;
            result = raw.ToString();
            return true;
        }

        if (raw.Length < 2 || raw[^1] != '"')
            return false;

        var sb = new StringBuilder(raw.Length - 2);
        bool escaped = false;
        for (int i = 1; i < raw.Length - 1; i++)
        {
            char c = raw[i];
            if (escaped)
            {
                sb.Append(c);
                escaped = false;
            }
            else if (c == '\\')
            {
                escaped = true;
            }
            else if (c == '"')
            {
                return false;
            }
            else
            {
                sb.Append(c);
            }
        }

        if (escaped)
            return false;

        result = sb.ToString();
        return true;
    }

    private static bool IsCanonicalIpv4(ReadOnlySpan<char> s)
    {
        int dots = 0;
        int segStart = 0;

        for (int i = 0; i <= s.Length; i++)
        {
            if (i < s.Length && s[i] != '.')
                continue;

            int segLen = i - segStart;
            if (segLen is < 1 or > 3)
                return false;

            if (segLen > 1 && s[segStart] == '0')
                return false; // Reject octal-ambiguous leading zeros.

            for (int k = segStart; k < i; k++)
            {
                if (!char.IsAsciiDigit(s[k]))
                    return false;
            }

            if (i < s.Length)
                dots++;
            segStart = i + 1;
        }

        return dots == 3;
    }

    private static string FormatIp(IPAddress ip) =>
        (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString();
}
