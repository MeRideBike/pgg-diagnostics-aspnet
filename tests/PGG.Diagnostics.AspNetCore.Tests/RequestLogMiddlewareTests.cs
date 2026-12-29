using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PGG.Diagnostics.AspNetCore.Logging;
using PGG.Diagnostics.AspNetCore.Middleware;
using PGG.Diagnostics.AspNetCore.Threads;
using Xunit;

namespace PGG.Diagnostics.AspNetCore.Tests;

public sealed class RequestLogMiddlewareTests
{
    private static readonly ThreadStats.Snapshot FakeSnap = new(2, 100, 98, 8, 1, 100, 99, 8, 4, 16, 3, 100);

    private sealed class StepTimeProvider : TimeProvider
    {
        private long _ticks = 100_000_000;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Volatile.Read(ref _ticks);
        public void Advance(TimeSpan delta) => Interlocked.Add(ref _ticks, delta.Ticks);
    }

    private static RequestLogMiddleware CreateMiddleware(
        RequestDelegate next,
        RecordingLogger<RequestLogMiddleware> logger,
        RequestLogOptions? opts = null,
        Func<ThreadStats.Snapshot>? snap = null,
        TimeProvider? timeProvider = null) =>
        new(next, logger, Options.Create(opts ?? new RequestLogOptions()), snap ?? (() => FakeSnap), timeProvider);

    [Fact]
    public void DefaultOptions_FailClosed_OnProxyHeaders()
    {
        var opts = new RequestLogOptions();
        Assert.False(opts.TrustForwardedHeaders);
        Assert.False(opts.AllowAnyProxy);
        Assert.Equal(ForwardedHeaderSources.XForwardedFor, opts.ForwardedHeaders);
        Assert.Equal(1, opts.ForwardLimit);

        var mw = CreateMiddleware(_ => Task.CompletedTask, new RecordingLogger<RequestLogMiddleware>(), opts);
        var ctx = new DefaultHttpContext();
        ctx.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.7");
        ctx.Request.Headers["Forwarded"] = "for=8.8.8.8";
        ctx.Request.Headers["CF-Connecting-IP"] = "1.1.1.1";
        ctx.Request.Headers["X-Real-IP"] = "93.184.216.34";
        ctx.Request.Headers["X-Forwarded-For"] = "8.8.4.4";

        Assert.Equal("198.51.100.7", mw.GetClientIp(ctx));
    }

    [Fact]
    public void TrustForwardedHeaders_WithEmptyOrWhitespaceTrustedProxies_FailsClosed()
    {
        var empty = new RequestLogOptions { TrustForwardedHeaders = true };
        Assert.Throws<InvalidOperationException>(() =>
            CreateMiddleware(_ => Task.CompletedTask, new RecordingLogger<RequestLogMiddleware>(), empty));

        var whitespace = new RequestLogOptions { TrustForwardedHeaders = true, TrustedProxies = ["   "] };
        Assert.Throws<FormatException>(() =>
            CreateMiddleware(_ => Task.CompletedTask, new RecordingLogger<RequestLogMiddleware>(), whitespace));

        var invalid = new RequestLogOptions { TrustForwardedHeaders = true, TrustedProxies = ["not-an-ip"] };
        Assert.Throws<FormatException>(() =>
            CreateMiddleware(_ => Task.CompletedTask, new RecordingLogger<RequestLogMiddleware>(), invalid));
    }

    [Fact]
    public void AllowAnyProxy_WithEmptyTrustedProxies_DoesNotPeelPastRightmostHop()
    {
        var opts = new RequestLogOptions
        {
            TrustForwardedHeaders = true,
            AllowAnyProxy = true,
            ForwardLimit = 5,
        };
        var mw = CreateMiddleware(_ => Task.CompletedTask, new RecordingLogger<RequestLogMiddleware>(), opts);

        var ctx = new DefaultHttpContext();
        ctx.Connection.RemoteIpAddress = IPAddress.Parse("10.0.0.1");
        ctx.Request.Headers["X-Forwarded-For"] = "1.1.1.1, 8.8.4.4";

        Assert.Equal("8.8.4.4", mw.GetClientIp(ctx));
    }

    [Fact]
    public void TrustedProxies_RightToLeftPeeling_And_Ipv4MappedCidr_And_HeaderAllowlist()
    {
        var opts = new RequestLogOptions
        {
            TrustForwardedHeaders = true,
            TrustedProxies = ["::ffff:10.0.0.0/104", "127.0.0.1"],
            ForwardedHeaders = ForwardedHeaderSources.XForwardedFor,
            ForwardLimit = 2,
        };
        var mw = CreateMiddleware(_ => Task.CompletedTask, new RecordingLogger<RequestLogMiddleware>(), opts);

        // Unconfigured headers must NOT override X-Forwarded-For.
        var spoofedOtherHeaders = new DefaultHttpContext();
        spoofedOtherHeaders.Connection.RemoteIpAddress = IPAddress.Parse("::ffff:10.1.2.3");
        spoofedOtherHeaders.Request.Headers["Forwarded"] = "for=1.1.1.1";
        spoofedOtherHeaders.Request.Headers["CF-Connecting-IP"] = "1.1.1.1";
        spoofedOtherHeaders.Request.Headers["X-Real-IP"] = "1.1.1.1";
        spoofedOtherHeaders.Request.Headers["X-Forwarded-For"] = "9.9.9.9, 8.8.4.4, 10.0.0.9";
        Assert.Equal("8.8.4.4", mw.GetClientIp(spoofedOtherHeaders));

        // Direct untrusted origin ignores headers.
        var fromUntrusted = new DefaultHttpContext();
        fromUntrusted.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.50");
        fromUntrusted.Request.Headers["X-Forwarded-For"] = "8.8.4.4";
        Assert.Equal("198.51.100.50", mw.GetClientIp(fromUntrusted));

        // Null remote IP logs "unknown".
        var noRemote = new DefaultHttpContext();
        noRemote.Request.Headers["X-Forwarded-For"] = "8.8.4.4";
        Assert.Equal("unknown", mw.GetClientIp(noRemote));
    }

    [Fact]
    public void ForwardLimit_One_StopsAtRightmostEntry()
    {
        var opts = new RequestLogOptions
        {
            TrustForwardedHeaders = true,
            TrustedProxies = ["10.0.0.0/8"],
            ForwardLimit = 1,
        };
        var mw = CreateMiddleware(_ => Task.CompletedTask, new RecordingLogger<RequestLogMiddleware>(), opts);

        var ctx = new DefaultHttpContext();
        ctx.Connection.RemoteIpAddress = IPAddress.Parse("10.0.0.1");
        ctx.Request.Headers["X-Forwarded-For"] = "1.1.1.1, 8.8.4.4";
        Assert.Equal("8.8.4.4", mw.GetClientIp(ctx));

        var proxyRightmost = new DefaultHttpContext();
        proxyRightmost.Connection.RemoteIpAddress = IPAddress.Parse("10.0.0.1");
        proxyRightmost.Request.Headers["X-Forwarded-For"] = "8.8.4.4, 10.0.0.2";
        Assert.Equal("10.0.0.2", mw.GetClientIp(proxyRightmost));
    }

    [Fact]
    public void ForwardedHeaders_ExplicitSources_FallbackChain_And_Rfc7239EdgeCases()
    {
        var opts = new RequestLogOptions
        {
            TrustForwardedHeaders = true,
            TrustedProxies = ["10.0.0.1"],
            ForwardedHeaders = ForwardedHeaderSources.Forwarded | ForwardedHeaderSources.CfConnectingIp | ForwardedHeaderSources.XRealIp,
            ForwardLimit = 2,
        };
        var mw = CreateMiddleware(_ => Task.CompletedTask, new RecordingLogger<RequestLogMiddleware>(), opts);

        var fwdCtx = new DefaultHttpContext();
        fwdCtx.Connection.RemoteIpAddress = IPAddress.Parse("10.0.0.1");
        fwdCtx.Request.Headers["Forwarded"] = "for=1.1.1.1, by=10.0.0.1;x-for=2.2.2.2;ext=\"for=3.3.3.3\";for=\"[2606:2800:220:1:248:1893:25c8:1946]:443\"";
        Assert.Equal("2606:2800:220:1:248:1893:25c8:1946", mw.GetClientIp(fwdCtx));

        // Obfuscated/invalid Forwarded falls back to next allowed source (CF-Connecting-IP).
        var cfCtx = new DefaultHttpContext();
        cfCtx.Connection.RemoteIpAddress = IPAddress.Parse("10.0.0.1");
        cfCtx.Request.Headers["Forwarded"] = "for=1.1.1.1, for=_hidden";
        cfCtx.Request.Headers["CF-Connecting-IP"] = "8.8.8.8";
        Assert.Equal("8.8.8.8", mw.GetClientIp(cfCtx));

        // Duplicate for= or missing for= or unterminated quote fail closed.
        Assert.Null(RequestLogMiddleware.PickClientFromForwarded("for=1.1.1.1;for=8.8.8.8", 2, _ => false));
        Assert.Null(RequestLogMiddleware.PickClientFromForwarded("for=1.1.1.1, proto=https", 2, _ => false));
        Assert.Null(RequestLogMiddleware.PickClientFromForwarded("for=\"8.8.8.8", 2, _ => false));
        Assert.Null(RequestLogMiddleware.PickClientFromForwarded("for=1.1.1.1, for=unknown", 2, _ => false));
        Assert.Null(RequestLogMiddleware.PickClientFromForwarded("for=1.1.1.1, badparam", 2, _ => false));

        var xrCtx = new DefaultHttpContext();
        xrCtx.Connection.RemoteIpAddress = IPAddress.Parse("10.0.0.1");
        xrCtx.Request.Headers["X-Real-IP"] = "93.184.216.34:443";
        Assert.Equal("93.184.216.34", mw.GetClientIp(xrCtx));
    }

    [Fact]
    public void OversizedHeaders_FailClosed_WithoutUnboundedScan()
    {
        string hugeXff = string.Join(", ", Enumerable.Repeat("10.0.0.1", 600));
        Assert.Null(RequestLogMiddleware.PickClientFromXff(hugeXff, 5, _ => true));

        // Exercise TryReadBoundedHeader via GetClientIp for both > 2048 combined bytes and > 32 header lines.
        var mw = CreateMiddleware(_ => Task.CompletedTask, new RecordingLogger<RequestLogMiddleware>(), new RequestLogOptions
        {
            TrustForwardedHeaders = true,
            TrustedProxies = ["10.0.0.1"],
        });

        var tooLargeCtx = new DefaultHttpContext();
        tooLargeCtx.Connection.RemoteIpAddress = IPAddress.Parse("10.0.0.1");
        tooLargeCtx.Request.Headers["X-Forwarded-For"] = hugeXff;
        Assert.Equal("10.0.0.1", mw.GetClientIp(tooLargeCtx));

        var tooManyValuesCtx = new DefaultHttpContext();
        tooManyValuesCtx.Connection.RemoteIpAddress = IPAddress.Parse("10.0.0.1");
        tooManyValuesCtx.Request.Headers["X-Forwarded-For"] = new Microsoft.Extensions.Primitives.StringValues(Enumerable.Repeat("8.8.8.8", 33).ToArray());
        Assert.Equal("10.0.0.1", mw.GetClientIp(tooManyValuesCtx));

        string tooManyHops = string.Join(", ", Enumerable.Repeat("10.0.0.1", 40));
        // Bounded by forwardLimit = 5: stops at the 5th trusted hop without scanning all 40 entries.
        int trustedChecks = 0;
        Assert.Equal("10.0.0.1", RequestLogMiddleware.PickClientFromXff(tooManyHops, 5, _ => { trustedChecks++; return true; }));
        Assert.Equal(4, trustedChecks); // 5th hop exits before calling isTrustedProxy.

        // Even with forwardLimit clamped to 32, exceeding 32 trusted hops still stops at hop 32.
        trustedChecks = 0;
        Assert.Equal("10.0.0.1", RequestLogMiddleware.PickClientFromXff(tooManyHops, 50, _ => { trustedChecks++; return true; }));
        Assert.Equal(31, trustedChecks);

        Assert.Null(RequestLogMiddleware.PickClientFromXff("1.1.1.1, garbage", 2, _ => false));
    }

    [Theory]
    [InlineData("2606:2800:220:1:248:1893:25c8:1946", "2606:2800:220:1:248:1893:25c8:1946")]
    [InlineData("[2606:2800:220:1:248:1893:25c8:1946]:443", "2606:2800:220:1:248:1893:25c8:1946")]
    [InlineData("[2606:2800:220:1:248:1893:25c8:1946]", "2606:2800:220:1:248:1893:25c8:1946")]
    [InlineData("93.184.216.34:8080", "93.184.216.34")]
    [InlineData("93.184.216.34:0", "93.184.216.34")]
    [InlineData("93.184.216.34:65535", "93.184.216.34")]
    [InlineData("93.184.216.34:65536", null)]
    [InlineData("93.184.216.34:+80", null)]
    [InlineData("::ffff:93.184.216.34", "93.184.216.34")]
    [InlineData("::ffff:93.184.216.34:8080", "93.184.216.34")]
    [InlineData("::1", "::1")]
    [InlineData("fe80::1%eth0", null)]
    [InlineData("010.0.0.1", null)]
    [InlineData("::ffff:010.0.0.1", null)]
    [InlineData("[::ffff:010.0.0.1]", null)]
    [InlineData("::ffff:010.0.0.1:8080", null)]
    [InlineData("127.1", null)]
    [InlineData("16843009", null)]
    [InlineData("not-an-ip", null)]
    [InlineData("[2001:db8::1]:notport", null)]
    [InlineData("[unclosed", null)]
    [InlineData("", null)]
    public void TryNormalizeIp_EnforcesCanonicalIpAndStrictPorts(string input, string? expected)
    {
        Assert.Equal(expected, RequestLogMiddleware.TryNormalizeIp(input));
    }

    [Fact]
    public void TryNormalizeIp_RejectsOverlongStrings()
    {
        Assert.Null(RequestLogMiddleware.TryNormalizeIp(new string('1', 129)));
    }

    [Theory]
    [InlineData("Mozilla/5.0 Chrome/127.0.0.1 Edg/127.0.2651.74", "edge/127")]
    [InlineData("Mozilla/5.0 Edg/..", "edge/?")]
    [InlineData("Mozilla/5.0 Chrome/126.0.6478.127 Safari/537.36", "chrome/126")]
    [InlineData("Mozilla/5.0 Firefox/128.0", "firefox/128")]
    [InlineData("Mozilla/5.0 Version/17.5 Safari/605.1.15", "safari/17")]
    [InlineData("Mozilla/5.0 Safari/605.1.15", "safari")]
    [InlineData("", "-")]
    public void GetUaShort_CondensesCommonBrowsers_AndHandlesMalformedVersions(string ua, string expected)
    {
        var ctx = new DefaultHttpContext();
        if (ua.Length > 0)
            ctx.Request.Headers["User-Agent"] = ua;
        Assert.Equal(expected, RequestLogMiddleware.GetUaShort(ctx));
    }

    [Fact]
    public void GetUaShort_ReadsFirstHeaderOnly_Sanitizes_AndPreservesSurrogatePairs()
    {
        var ctx = new DefaultHttpContext();
        ctx.Request.Headers["User-Agent"] = new Microsoft.Extensions.Primitives.StringValues([new string('A', 39) + "😀extra", "Chrome/120.0"]);
        string ua = RequestLogMiddleware.GetUaShort(ctx);
        Assert.Equal(39, ua.Length); // Truncates before high surrogate at index 39.

        var ctrlCtx = new DefaultHttpContext();
        ctrlCtx.Request.Headers["User-Agent"] = "Bot\x1b[31m\u202e/1.0";
        string clean = RequestLogMiddleware.GetUaShort(ctrlCtx);
        Assert.DoesNotContain('\x1b', clean);
        Assert.DoesNotContain('\u202e', clean);
    }

    [Fact]
    public async Task ExcludedPath_MatchesSegmentBoundaries_Logs4xx_And_HandlesEmptyPath()
    {
        var log = new RecordingLogger<RequestLogMiddleware>();
        var mw = CreateMiddleware(ctx =>
        {
            ctx.Response.StatusCode = ctx.Request.Path.Value == "/health/bad" ? 401 : 200;
            return Task.CompletedTask;
        }, log, new RequestLogOptions { SampleEveryN = 0, LogThreadPoolSnapshot = false });

        // Excluded segments (200) -> suppressed.
        foreach (string p in new[] { "/health", "/health/live", "/healthz" })
        {
            var c = new DefaultHttpContext();
            c.Request.Path = p;
            await mw.InvokeAsync(c);
        }

        Assert.Empty(log.Entries);

        // Segment collision routes MUST NOT be excluded.
        foreach (string p in new[] { "/healthcare", "/health-admin", "/healthz2", "/swagger-admin", "" })
        {
            var c = new DefaultHttpContext();
            c.Request.Method = "GET";
            c.Request.Path = p;
            await mw.InvokeAsync(c);
        }

        Assert.Equal(5, log.Entries.Count);
        Assert.Contains(log.Entries, e => e.Message.Contains("GET / ", StringComparison.Ordinal));

        // 4xx on excluded path MUST log as Warning (1002).
        var errCtx = new DefaultHttpContext();
        errCtx.Request.Path = "/health/bad";
        await mw.InvokeAsync(errCtx);
        Assert.Contains(log.Entries, e => e.EventId.Id == 1002 && e.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task ExcludedPath_SamplesUniformly_And_NegativeSampleClampsToZero()
    {
        var log = new RecordingLogger<RequestLogMiddleware>();
        var mw = CreateMiddleware(ctx => { ctx.Response.StatusCode = 200; return Task.CompletedTask; }, log, new RequestLogOptions { SampleEveryN = 3, LogThreadPoolSnapshot = false });

        for (int i = 0; i < 6; i++)
        {
            var ctx = new DefaultHttpContext();
            ctx.Request.Path = "/healthz";
            await mw.InvokeAsync(ctx);
        }

        Assert.Equal(2, log.Entries.Count);

        var logNeg = new RecordingLogger<RequestLogMiddleware>();
        var mwNeg = CreateMiddleware(ctx => { ctx.Response.StatusCode = 200; return Task.CompletedTask; }, logNeg, new RequestLogOptions { SampleEveryN = -5, LogThreadPoolSnapshot = false });
        for (int i = 0; i < 3; i++)
        {
            var ctx = new DefaultHttpContext();
            ctx.Request.Path = "/healthz";
            await mwNeg.InvokeAsync(ctx);
        }

        Assert.Empty(logNeg.Entries);
    }

    [Fact]
    public async Task ClientAbort_LogsEvent1005_Status499_WithoutErrorOrSnapshot()
    {
        var log = new RecordingLogger<RequestLogMiddleware>();
        int snapCalls = 0;
        var mw = CreateMiddleware(_ => throw new OperationCanceledException(), log, new RequestLogOptions { LogThreadPoolSnapshot = true }, () =>
        {
            Interlocked.Increment(ref snapCalls);
            return FakeSnap;
        });

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var ctx = new DefaultHttpContext { RequestAborted = cts.Token };
        ctx.Request.Method = "GET";
        ctx.Request.Path = "/stream";

        await Assert.ThrowsAsync<OperationCanceledException>(() => mw.InvokeAsync(ctx));

        CapturedLog entry = Assert.Single(log.Entries);
        Assert.Equal(1005, entry.EventId.Id);
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.Contains("status=499", entry.Message, StringComparison.Ordinal);
        Assert.Equal(0, snapCalls);
    }

    [Fact]
    public async Task Exception_LogsOnceWithErrorAndSnapshot_ThenRethrows()
    {
        var log = new RecordingLogger<RequestLogMiddleware>();
        var mw = CreateMiddleware(_ => throw new InvalidOperationException("boom"), log, new RequestLogOptions { LogThreadPoolSnapshot = true });
        var ctx = new DefaultHttpContext();
        ctx.Request.Method = "POST";
        ctx.Request.Path = "/orders\r\nforged";

        await Assert.ThrowsAsync<InvalidOperationException>(() => mw.InvokeAsync(ctx));

        CapturedLog[] entries = [.. log.Entries];
        Assert.Equal(2, entries.Length);
        Assert.Equal(1003, entries[0].EventId.Id);
        Assert.Equal(LogLevel.Error, entries[0].Level);
        Assert.DoesNotContain("\r\nforged", entries[0].Message, StringComparison.Ordinal);
        Assert.Equal(1004, entries[1].EventId.Id);
        Assert.Contains("pending=3", entries[1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ThreadPoolSnapshot_RespectsIsEnabled_And_Cooldown()
    {
        var tp = new StepTimeProvider();
        int snapCalls = 0;
        var warnOnly = new RecordingLogger<RequestLogMiddleware> { MinimumLevel = LogLevel.Warning };
        var mwWarnOnly = CreateMiddleware(ctx => { ctx.Response.StatusCode = 500; return Task.CompletedTask; }, warnOnly, new RequestLogOptions { ThreadPoolSnapshotCooldownMs = 0 }, () =>
        {
            Interlocked.Increment(ref snapCalls);
            return FakeSnap;
        }, tp);
        await mwWarnOnly.InvokeAsync(new DefaultHttpContext());
        Assert.Equal(0, snapCalls);

        var log = new RecordingLogger<RequestLogMiddleware>();
        var mw = CreateMiddleware(ctx => { ctx.Response.StatusCode = 500; return Task.CompletedTask; }, log, new RequestLogOptions { ThreadPoolSnapshotCooldownMs = 1000 }, () =>
        {
            Interlocked.Increment(ref snapCalls);
            return FakeSnap;
        }, tp);

        await mw.InvokeAsync(new DefaultHttpContext());
        tp.Advance(TimeSpan.FromMilliseconds(500));
        await mw.InvokeAsync(new DefaultHttpContext());
        Assert.Equal(1, snapCalls);

        tp.Advance(TimeSpan.FromMilliseconds(600));
        await mw.InvokeAsync(new DefaultHttpContext());
        Assert.Equal(2, snapCalls);
    }

    [Fact]
    public async Task SlowRequest_PrettyMode_IdentityNameFallback_And_DisabledSlowThreshold()
    {
        var tp = new StepTimeProvider();
        var log = new RecordingLogger<RequestLogMiddleware>();
        var opts = new RequestLogOptions
        {
            PrettyRequests = true,
            SlowRequestMs = 50,
            UserClaimTypes = ["missing"],
            LogThreadPoolSnapshot = false,
        };
        var mw = CreateMiddleware(ctx =>
        {
            tp.Advance(TimeSpan.FromMilliseconds(80));
            ctx.Response.StatusCode = 200;
            return Task.CompletedTask;
        }, log, opts, timeProvider: tp);

        var ctx = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([], "test")),
        };
        ctx.Request.Method = "GET";
        ctx.Request.Path = "/slow";
        await mw.InvokeAsync(ctx);

        CapturedLog slowEntry = Assert.Single(log.Entries);
        Assert.Equal(1012, slowEntry.EventId.Id);
        Assert.Contains("user: auth", slowEntry.Message, StringComparison.Ordinal);

        // SlowRequestMs <= 0 disables slow escalation (logs 1011 Info instead of 1012 Warning).
        var logNoSlow = new RecordingLogger<RequestLogMiddleware>();
        var mwNoSlow = CreateMiddleware(ctx2 =>
        {
            tp.Advance(TimeSpan.FromMilliseconds(500));
            ctx2.Response.StatusCode = 200;
            return Task.CompletedTask;
        }, logNoSlow, new RequestLogOptions { PrettyRequests = true, SlowRequestMs = 0, LogThreadPoolSnapshot = false }, timeProvider: tp);
        await mwNoSlow.InvokeAsync(new DefaultHttpContext());
        Assert.Single(logNoSlow.Entries, e => e.EventId.Id == 1011 && e.Level == LogLevel.Information);
    }

    private sealed class InfoOnlyLogger : ILogger<RequestLogMiddleware>
    {
        public List<EventId> Events { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Information;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
                Events.Add(eventId);
        }
    }

    [Fact]
    public async Task OrphanedSnapshot_NotEmitted_WhenParentErrorOrWarningDisabled()
    {
        var infoOnly = new InfoOnlyLogger();
        int snapCalls = 0;
        var mwErr = new RequestLogMiddleware(
            _ => throw new InvalidOperationException("boom"),
            infoOnly,
            Options.Create(new RequestLogOptions { LogThreadPoolSnapshot = true }),
            () => { Interlocked.Increment(ref snapCalls); return FakeSnap; });
        await Assert.ThrowsAsync<InvalidOperationException>(() => mwErr.InvokeAsync(new DefaultHttpContext()));
        Assert.Equal(0, snapCalls);
        Assert.Empty(infoOnly.Events);

        var mwWarn = new RequestLogMiddleware(
            ctx => { ctx.Response.StatusCode = 500; return Task.CompletedTask; },
            infoOnly,
            Options.Create(new RequestLogOptions { LogThreadPoolSnapshot = true }),
            () => { Interlocked.Increment(ref snapCalls); return FakeSnap; });
        await mwWarn.InvokeAsync(new DefaultHttpContext());
        Assert.Equal(0, snapCalls);
        Assert.Empty(infoOnly.Events);
    }

    [Fact]
    public async Task LogSanitizer_NeutralizesEscCsiBidi_And_IdentityNameFallback()
    {
        var log = new RecordingLogger<RequestLogMiddleware>();
        var mw = CreateMiddleware(ctx => { ctx.Response.StatusCode = 404; return Task.CompletedTask; }, log, new RequestLogOptions { LogThreadPoolSnapshot = false });
        var ctx = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "  ")], "test")),
        };
        ctx.Request.Method = "GET";
        ctx.Request.Path = "/x\x1b[31m\x9b31m\u2028\u202e";
        await mw.InvokeAsync(ctx);

        CapturedLog entry = Assert.Single(log.Entries);
        Assert.Equal(1002, entry.EventId.Id);
        Assert.DoesNotContain('\x1b', entry.Message);
        Assert.DoesNotContain('\x9b', entry.Message);
        Assert.DoesNotContain('\u2028', entry.Message);
        Assert.DoesNotContain('\u202e', entry.Message);
        Assert.Contains("user=auth", entry.Message, StringComparison.Ordinal);
        Assert.Equal("abc", LogSanitizer.Sanitize("abc\u2066", 3));
    }
}
