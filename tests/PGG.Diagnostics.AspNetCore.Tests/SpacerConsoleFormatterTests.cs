using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PGG.Diagnostics.AspNetCore.Logging;
using Xunit;

namespace PGG.Diagnostics.AspNetCore.Tests;

public sealed class SpacerConsoleFormatterTests
{
    private sealed class FixedOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue { get; set; } = value;
        public T Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private static string Format(
        SpacerConsoleFormatterOptions opts,
        LogLevel level,
        string category,
        EventId eventId,
        string message,
        Exception? ex = null,
        IExternalScopeProvider? scopes = null)
    {
        var time = new FixedTimeProvider(new DateTimeOffset(2026, 12, 28, 14, 30, 5, TimeSpan.Zero));
        using var formatter = new SpacerConsoleFormatter(new FixedOptionsMonitor<SpacerConsoleFormatterOptions>(opts), time);
        using var sw = new StringWriter();
        var entry = new LogEntry<string>(level, category, eventId, message, ex, static (s, _) => s);
        formatter.Write(in entry, scopes, sw);
        return sw.ToString();
    }

    [Fact]
    public void AddBlankSpacerLine_False_OmitsTrailingBlankLine()
    {
        string withSpacer = Format(new SpacerConsoleFormatterOptions { AddBlankSpacerLine = true, UseUtcTimestamp = true }, LogLevel.Information, "My.App.Svc", new EventId(1), "hello");
        string withoutSpacer = Format(new SpacerConsoleFormatterOptions { AddBlankSpacerLine = false, UseUtcTimestamp = true }, LogLevel.Information, "My.App.Svc", new EventId(1), "hello");

        Assert.EndsWith(Environment.NewLine + Environment.NewLine, withSpacer, StringComparison.Ordinal);
        Assert.False(withoutSpacer.EndsWith(Environment.NewLine + Environment.NewLine, StringComparison.Ordinal));
        Assert.EndsWith(Environment.NewLine, withoutSpacer, StringComparison.Ordinal);
    }

    [Fact]
    public void IncludeScopes_True_RendersAlignedScopeLines()
    {
        var scopes = new LoggerExternalScopeProvider();
        using var _ = scopes.Push("corrId=abc123");

        string on = Format(new SpacerConsoleFormatterOptions { IncludeScopes = true, AddBlankSpacerLine = false }, LogLevel.Information, "App.Api", new EventId(7), "ok", scopes: scopes);
        string off = Format(new SpacerConsoleFormatterOptions { IncludeScopes = false, AddBlankSpacerLine = false }, LogLevel.Information, "App.Api", new EventId(7), "ok", scopes: scopes);

        Assert.Contains("=> corrId=abc123", on, StringComparison.Ordinal);
        Assert.DoesNotContain("corrId=abc123", off, StringComparison.Ordinal);
    }

    [Fact]
    public void TailSegments_And_CategoryWhitelist_ControlCategoryFormatting()
    {
        string trimmed = Format(new SpacerConsoleFormatterOptions { TailSegments = 1, AddBlankSpacerLine = false }, LogLevel.Information, "A.B.C.Service", new EventId(0), "msg");
        string twoSegs = Format(new SpacerConsoleFormatterOptions { TailSegments = 2, AddBlankSpacerLine = false }, LogLevel.Information, "A.B.C.Service", new EventId(0), "msg");
        string whitelisted = Format(new SpacerConsoleFormatterOptions { TailSegments = 1, CategoryWhitelist = ["C.Service"], AddBlankSpacerLine = false }, LogLevel.Information, "A.B.C.Service", new EventId(0), "msg");
        string full = Format(new SpacerConsoleFormatterOptions { TailSegments = 0, AddBlankSpacerLine = false }, LogLevel.Information, "A.B.C.Service", new EventId(0), "msg");

        Assert.Contains("info: Service[0]", trimmed, StringComparison.Ordinal);
        Assert.Contains("info: C.Service[0]", twoSegs, StringComparison.Ordinal);
        Assert.Contains("info: A.B.C.Service[0]", whitelisted, StringComparison.Ordinal);
        Assert.Contains("info: A.B.C.Service[0]", full, StringComparison.Ordinal);
    }

    [Fact]
    public void AutoMultilineKeyValues_PreservesBrackets()
    {
        var opts = new SpacerConsoleFormatterOptions { AutoMultilineKeyValues = true, AutoMultilineMinPairs = 2, AddBlankSpacerLine = false };
        string output = Format(opts, LogLevel.Information, "Svc", new EventId(1), "req GET /x meta=[a=1 b=2] status=200");
        string[] lines = output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(3, lines.Length);
        Assert.Contains("meta=[a=1 b=2]", lines[1], StringComparison.Ordinal);
        Assert.Contains("status=200", lines[2], StringComparison.Ordinal);
    }

    [Fact]
    public void ForceMultilineCategories_SplitsOnSeparators()
    {
        var opts = new SpacerConsoleFormatterOptions
        {
            ForceMultilineCategories = ["Startup"],
            ForceMultilineSeparators = [" - "],
            AutoMultilineKeyValues = false,
            AddBlankSpacerLine = false,
        };
        string output = Format(opts, LogLevel.Information, "App.Startup", new EventId(1), "Ready - Mode:Prod - Port:8080");
        string[] lines = output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(3, lines.Length);
        Assert.Contains("Mode:Prod", lines[1], StringComparison.Ordinal);
        Assert.Contains("Port:8080", lines[2], StringComparison.Ordinal);
    }

    [Fact]
    public void EmbeddedNewlines_And_Exception_AreIndentedUnderHeader()
    {
        var opts = new SpacerConsoleFormatterOptions { UseUtcTimestamp = true, ShowEventId = false, AddBlankSpacerLine = false };
        string output = Format(opts, LogLevel.Error, "App.Svc", new EventId(9), "line1\nline2", new InvalidOperationException("boom"));
        string[] lines = output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

        Assert.True(lines.Length >= 3);
        Assert.StartsWith("14:30:05Z fail: Svc line1", lines[0], StringComparison.Ordinal);
        Assert.StartsWith(new string(' ', "14:30:05Z fail: Svc ".Length) + "line2", lines[1], StringComparison.Ordinal);
        Assert.Contains("InvalidOperationException: boom", lines[2], StringComparison.Ordinal);
    }

    [Fact]
    public void UseAnsiColors_EmitsEscapeOnlyWhenEnabled()
    {
        string plain = Format(new SpacerConsoleFormatterOptions { UseAnsiColors = false, AddBlankSpacerLine = false }, LogLevel.Warning, "Svc", new EventId(1), "w");
        string colored = Format(new SpacerConsoleFormatterOptions { UseAnsiColors = true, AddBlankSpacerLine = false }, LogLevel.Warning, "Svc", new EventId(1), "w");

        Assert.DoesNotContain("\x1b[", plain, StringComparison.Ordinal);
        Assert.Contains("\x1b[33mwarn\x1b[0m", colored, StringComparison.Ordinal);
    }

    [Fact]
    public void ShowDate_And_EmptyMessageHandling()
    {
        string dated = Format(new SpacerConsoleFormatterOptions { UseUtcTimestamp = true, ShowDate = true, AddBlankSpacerLine = false }, LogLevel.Information, "Svc", new EventId(1), "ok");
        string empty = Format(new SpacerConsoleFormatterOptions(), LogLevel.Information, "Svc", new EventId(1), "");

        Assert.StartsWith("2026-12-28 14:30:05Z ", dated, StringComparison.Ordinal);
        Assert.Equal(string.Empty, empty);
    }

    [Fact]
    public void AddPggSpacerConsole_RegistersFormatter()
    {
        using var factory = LoggerFactory.Create(b => b.AddPggSpacerConsole(o => o.AddBlankSpacerLine = false));
        ILogger log = factory.CreateLogger("Test.Cat");
        Assert.NotNull(log);
    }
}
