using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PGG.Diagnostics.AspNetCore.Middleware;
using PGG.Diagnostics.AspNetCore.Threads;
using Xunit;

namespace PGG.Diagnostics.AspNetCore.Tests;

public sealed class RequestLogMiddlewareTests
{
    private static readonly ThreadStats.Snapshot FakeSnap = new(2, 100, 98, 1, 100, 99, 4, 16, 0, 100);

    private static RequestLogMiddleware CreateMiddleware(
        RequestDelegate next,
        RecordingLogger<RequestLogMiddleware> logger,
        RequestLogOptions? opts = null) =>
        new(next, logger, Options.Create(opts ?? new RequestLogOptions()), () => FakeSnap);

    [Fact]
    public void DefaultOptions_FailClosed_OnProxyHeaders()
    {
        var opts = new RequestLogOptions();
        Assert.False(opts.TrustForwardedHeaders);

        var mw = CreateMiddleware(_ => Task.CompletedTask, new RecordingLogger<RequestLogMiddleware>(), opts);
        var ctx = new DefaultHttpContext();
        ctx.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.7");
        ctx.Request.Headers["Forwarded"] = "for=203.0.113.9";
        ctx.Request.Headers["CF-Connecting-IP"] = "203.0.113.10";
        ctx.Request.Headers["X-Real-IP"] = "203.0.113.11";
        ctx.Request.Headers["X-Forwarded-For"] = "203.0.113.12";

        Assert.Equal("198.51.100.7", mw.GetClientIp(ctx));
    }

    [Fact]
    public void TrustedProxies_AllowsMatchingProxy_And_RejectsUntrustedOrigin()
    {
        var opts = new RequestLogOptions
        {
            TrustForwardedHeaders = true,
            TrustedProxies = ["10.0.0.0/8", "127.0.0.1"],
        };
        var mw = CreateMiddleware(_ => Task.CompletedTask, new RecordingLogger<RequestLogMiddleware>(), opts);

        var fromTrusted = new DefaultHttpContext();
        fromTrusted.Connection.RemoteIpAddress = IPAddress.Parse("::ffff:10.1.2.3");
        fromTrusted.Request.Headers["X-Forwarded-For"] = "192.168.1.5, 203.0.113.42";
        Assert.Equal("203.0.113.42", mw.GetClientIp(fromTrusted));

        var fromUntrusted = new DefaultHttpContext();
        fromUntrusted.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.50");
        fromUntrusted.Request.Headers["X-Forwarded-For"] = "203.0.113.42";
        Assert.Equal("198.51.100.50", mw.GetClientIp(fromUntrusted));
    }

    [Fact]
    public void TrustedProxies_InvalidEntry_ThrowsFormatException()
    {
        var opts = new RequestLogOptions { TrustForwardedHeaders = true, TrustedProxies = ["not-an-ip"] };
        Assert.Throws<FormatException>(() => CreateMiddleware(_ => Task.CompletedTask, new RecordingLogger<RequestLogMiddleware>(), opts));
    }

    [Theory]
    [InlineData("2001:db8::1", "2001:db8::1")]
    [InlineData("[2001:db8::1]:443", "2001:db8::1")]
    [InlineData("[2001:db8::1]", "2001:db8::1")]
    [InlineData("203.0.113.5:8080", "203.0.113.5")]
    [InlineData("::ffff:203.0.113.5", "203.0.113.5")]
    [InlineData("::ffff:203.0.113.5:8080", "203.0.113.5")]
    [InlineData("::1", "::1")]
    [InlineData("not-an-ip", null)]
    [InlineData("[2001:db8::1]:notport", null)]
    [InlineData("[unclosed", null)]
    [InlineData("", null)]
    public void TryNormalizeIp_PreservesBareIpv6_And_StripsPortsSafely(string input, string? expected)
    {
        Assert.Equal(expected, RequestLogMiddleware.TryNormalizeIp(input));
    }

    [Fact]
    public void ParseForwardedFor_And_PickClientFromXff_PreferFirstPublicIp()
    {
        string? fwd = RequestLogMiddleware.ParseForwardedFor("for=10.0.0.1, for=\"[2001:db8::2]:443\", for=203.0.113.9");
        Assert.Equal("2001:db8::2", fwd);

        string? xff = RequestLogMiddleware.PickClientFromXff("127.0.0.1, 100.64.0.5, 192.168.1.2, 203.0.113.8:1234, 8.8.8.8");
        Assert.Equal("203.0.113.8", xff);

        Assert.Null(RequestLogMiddleware.ParseForwardedFor("for=garbage"));
    }

    [Theory]
    [InlineData("10.0.0.1", false)]
    [InlineData("172.16.0.1", false)]
    [InlineData("172.31.255.255", false)]
    [InlineData("192.168.1.10", false)]
    [InlineData("169.254.1.1", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("100.127.255.255", false)]
    [InlineData("127.0.0.1", false)]
    [InlineData("0.1.2.3", false)]
    [InlineData("224.0.0.1", false)]
    [InlineData("240.0.0.1", false)]
    [InlineData("::1", false)]
    [InlineData("::", false)]
    [InlineData("fc00::1", false)]
    [InlineData("fd12:3456::1", false)]
    [InlineData("fe80::1", false)]
    [InlineData("ff02::1", false)]
    [InlineData("::ffff:10.0.0.1", false)]
    [InlineData("8.8.8.8", true)]
    [InlineData("203.0.113.1", true)]
    [InlineData("2001:db8::1", true)]
    [InlineData("::ffff:8.8.8.8", true)]
    public void IsPublic_ClassifiesRangesAccurately(string ipText, bool expected)
    {
        Assert.Equal(expected, RequestLogMiddleware.IsPublic(IPAddress.Parse(ipText)));
    }

    [Theory]
    [InlineData("Mozilla/5.0 Chrome/127.0.0.1 Edg/127.0.2651.74", "edge/127")]
    [InlineData("Mozilla/5.0 Chrome/126.0.6478.127 Safari/537.36", "chrome/126")]
    [InlineData("Mozilla/5.0 Firefox/128.0", "firefox/128")]
    [InlineData("Mozilla/5.0 Version/17.5 Safari/605.1.15", "safari/17")]
    [InlineData("Mozilla/5.0 Safari/605.1.15", "safari")]
    [InlineData("", "-")]
    public void GetUaShort_CondensesCommonBrowsers(string ua, string expected)
    {
        var ctx = new DefaultHttpContext();
        if (ua.Length > 0)
            ctx.Request.Headers["User-Agent"] = ua;
        Assert.Equal(expected, RequestLogMiddleware.GetUaShort(ctx));
    }

    [Fact]
    public async Task ExcludedPath_SamplesUniformly_And_ZeroDisables()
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

        var logOff = new RecordingLogger<RequestLogMiddleware>();
        var mwOff = CreateMiddleware(ctx => { ctx.Response.StatusCode = 200; return Task.CompletedTask; }, logOff, new RequestLogOptions { SampleEveryN = 0, LogThreadPoolSnapshot = false });
        for (int i = 0; i < 5; i++)
        {
            var ctx = new DefaultHttpContext();
            ctx.Request.Path = "/healthz";
            await mwOff.InvokeAsync(ctx);
        }

        Assert.Empty(logOff.Entries);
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
    }

    [Fact]
    public async Task AuthenticatedUser_UsesConfiguredClaimOrder_And_PrettyMode()
    {
        var log = new RecordingLogger<RequestLogMiddleware>();
        var opts = new RequestLogOptions
        {
            PrettyRequests = true,
            UserClaimTypes = ["custom_id", "sub"],
            LogThreadPoolSnapshot = true,
        };
        var mw = CreateMiddleware(ctx => { ctx.Response.StatusCode = 404; return Task.CompletedTask; }, log, opts);
        var ctx = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "sub-1"), new Claim("custom_id", "u-42\nX")], "test")),
        };
        ctx.Request.Method = "GET";
        ctx.Request.Path = "/items/9";

        await mw.InvokeAsync(ctx);

        CapturedLog[] entries = [.. log.Entries];
        Assert.Equal(2, entries.Length);
        Assert.Equal(1012, entries[0].EventId.Id);
        Assert.Contains("u-42 X", entries[0].Message, StringComparison.Ordinal);
        Assert.Equal(1004, entries[1].EventId.Id);
    }
}
