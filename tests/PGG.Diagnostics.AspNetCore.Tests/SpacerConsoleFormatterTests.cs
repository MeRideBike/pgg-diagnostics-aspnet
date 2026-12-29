using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PGG.Diagnostics.AspNetCore.Logging;
using Xunit;

namespace PGG.Diagnostics.AspNetCore.Tests;

public sealed class SpacerConsoleFormatterTests
{
    private sealed class MutableOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        private Action<T, string?>? _listener;
        public T CurrentValue { get; private set; } = value;
        public T Get(string? name) => CurrentValue;

        public IDisposable? OnChange(Action<T, string?> listener)
        {
            _listener = listener;
            return new ActionDisposable(() => _listener = null);
        }

        public void Update(T updated)
        {
            CurrentValue = updated;
            _listener?.Invoke(updated, Options.DefaultName);
        }

        private sealed class ActionDisposable(Action onDispose) : IDisposable
        {
            public bool Disposed { get; private set; }
            public void Dispose()
            {
                Disposed = true;
                onDispose();
            }
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class ThrowingScope
    {
        public override string ToString() => throw new InvalidOperationException("scope exploded");
    }

    private static string Format(
        SpacerConsoleFormatterOptions opts,
        LogLevel level,
        string? category,
        EventId eventId,
        string message,
        Exception? ex = null,
        IExternalScopeProvider? scopes = null)
    {
        var time = new FixedTimeProvider(new DateTimeOffset(2026, 12, 28, 14, 30, 5, TimeSpan.Zero));
        using var formatter = new SpacerConsoleFormatter(new MutableOptionsMonitor<SpacerConsoleFormatterOptions>(opts), time);
        using var sw = new StringWriter();
        var entry = new LogEntry<string>(level, category!, eventId, message, ex, static (s, _) => s);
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
    public void TimeFormat_TimestampFormat_InvalidFallback_And_AutoTrailingSpace()
    {
        string custom = Format(new SpacerConsoleFormatterOptions { TimeFormat = "HH:mm:ss.fff", UseUtcTimestamp = true, AddBlankSpacerLine = false }, LogLevel.Information, "Svc", new EventId(1), "hi");
        Assert.StartsWith("14:30:05.000 info:", custom, StringComparison.Ordinal);

        string tsFmt = Format(new SpacerConsoleFormatterOptions { TimestampFormat = "yyyy/MM/dd HH:mm", UseUtcTimestamp = true, AddBlankSpacerLine = false }, LogLevel.Information, "Svc", new EventId(1), "hi");
        Assert.StartsWith("2026/12/28 14:30 info:", tsFmt, StringComparison.Ordinal);

        string invalid = Format(new SpacerConsoleFormatterOptions { TimeFormat = "HH:mm:ss 'unterminated", UseUtcTimestamp = true, AddBlankSpacerLine = false }, LogLevel.Information, "Svc", new EventId(1), "hi");
        Assert.StartsWith("14:30:05Z info:", invalid, StringComparison.Ordinal);

        string local = Format(new SpacerConsoleFormatterOptions { UseUtcTimestamp = false, AddBlankSpacerLine = false }, LogLevel.Debug, "Svc", new EventId(1), "dbg");
        Assert.Contains(" dbug: Svc[1] dbg", local, StringComparison.Ordinal);
    }

    [Fact]
    public void IncludeScopes_SanitizesMultiLineAndEscapes_And_HandlesThrowingScope()
    {
        var scopes = new LoggerExternalScopeProvider();
        using var s1 = scopes.Push("line1\n14:30:05Z info: Fake[0] ok\x1b[31m\u202e");
        using var s2 = scopes.Push(new ThrowingScope());

        string output = Format(
            new SpacerConsoleFormatterOptions { IncludeScopes = true, AddBlankSpacerLine = false, UseUtcTimestamp = true },
            LogLevel.Error,
            "App.Api",
            new EventId(7),
            "msg\rbare-cr\x1b[32m\x9b31m",
            new InvalidOperationException("ex\x1b[33m"),
            scopes);

        Assert.DoesNotContain('\x1b', output);
        Assert.DoesNotContain('\x9b', output);
        Assert.DoesNotContain('\u202e', output);
        Assert.Contains("=> line1", output, StringComparison.Ordinal);
        Assert.Contains("   14:30:05Z info: Fake[0] ok", output, StringComparison.Ordinal);
        Assert.Contains("=> <scope-error>", output, StringComparison.Ordinal);
        Assert.Contains("InvalidOperationException: ex", output, StringComparison.Ordinal);
        Assert.Contains("bare-cr", output, StringComparison.Ordinal);
    }

    [Fact]
    public void TailSegments_CategoryWhitelist_And_ForceMultiline_UseDotBoundaries()
    {
        string trimmed = Format(new SpacerConsoleFormatterOptions { TailSegments = 1, AddBlankSpacerLine = false }, LogLevel.Information, "A.B.C.Service", new EventId(0), "msg");
        string twoSegs = Format(new SpacerConsoleFormatterOptions { TailSegments = 2, AddBlankSpacerLine = false }, LogLevel.Information, "A.B.C.Service", new EventId(0), "msg");
        string whitelisted = Format(new SpacerConsoleFormatterOptions { TailSegments = 1, CategoryWhitelist = ["C.Service"], AddBlankSpacerLine = false }, LogLevel.Information, "A.B.C.Service", new EventId(0), "msg");
        string nonMatchWhitelist = Format(new SpacerConsoleFormatterOptions { TailSegments = 1, CategoryWhitelist = ["Service"], AddBlankSpacerLine = false }, LogLevel.Information, "A.B.AuthService", new EventId(0), "msg");
        string full = Format(new SpacerConsoleFormatterOptions { TailSegments = 0, AddBlankSpacerLine = false }, LogLevel.Information, "A.B.C.Service", new EventId(0), "msg");
        string nullCat = Format(new SpacerConsoleFormatterOptions { AddBlankSpacerLine = false }, LogLevel.Information, null, new EventId(0), "msg");

        Assert.Contains("info: Service[0]", trimmed, StringComparison.Ordinal);
        Assert.Contains("info: C.Service[0]", twoSegs, StringComparison.Ordinal);
        Assert.Contains("info: A.B.C.Service[0]", whitelisted, StringComparison.Ordinal);
        Assert.Contains("info: AuthService[0]", nonMatchWhitelist, StringComparison.Ordinal);
        Assert.Contains("info: A.B.C.Service[0]", full, StringComparison.Ordinal);
        Assert.Contains("info: -[0]", nullCat, StringComparison.Ordinal);
    }

    [Fact]
    public void AutoMultilineKeyValues_PreservesBrackets_HandlesEdgeCases_And_AvoidsQuadraticDos()
    {
        var opts = new SpacerConsoleFormatterOptions { AutoMultilineKeyValues = true, AutoMultilineMinPairs = 2, AddBlankSpacerLine = false };
        string output = Format(opts, LogLevel.Information, "Svc", new EventId(1), "req GET /x meta=[a=1 b=2] status=200");
        string[] lines = output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Length);
        Assert.Contains("meta=[a=1 b=2]", lines[1], StringComparison.Ordinal);
        Assert.Contains("status=200", lines[2], StringComparison.Ordinal);

        // Fewer than MinPairs -> stays single line.
        string single = Format(opts, LogLevel.Information, "Svc", new EventId(1), "only a=1");
        Assert.Single(single.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));

        // Unclosed bracket handled cleanly.
        string unclosed = Format(opts, LogLevel.Information, "Svc", new EventId(1), "a=1 b=[2 3");
        Assert.Contains("a=1", unclosed, StringComparison.Ordinal);

        // 64 KiB single-pair + prose payload bypasses reflow cleanly and quickly (no O(n^2) blowup).
        string huge = "a=1 " + string.Join(' ', Enumerable.Repeat("x", 16_000));
        var sw = Stopwatch.StartNew();
        string hugeOut = Format(opts, LogLevel.Information, "Svc", new EventId(1), huge);
        sw.Stop();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"Formatting 64 KiB payload took {sw.Elapsed}");
        Assert.Single(hugeOut.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public void ForceMultilineCategories_SplitsOnSeparators_And_RespectsDotBoundary()
    {
        var opts = new SpacerConsoleFormatterOptions
        {
            ForceMultilineCategories = ["Startup"],
            ForceMultilineSeparators = [], // Falls back to " - "
            AutoMultilineKeyValues = false,
            AddBlankSpacerLine = false,
        };
        string split = Format(opts, LogLevel.Information, "App.Startup", new EventId(1), "Ready - Mode:Prod - Port:8080");
        Assert.Equal(3, split.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries).Length);

        string notMatched = Format(opts, LogLevel.Information, "App.NotStartup", new EventId(1), "Ready - Mode:Prod - Port:8080");
        Assert.Single(notMatched.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public void AllLogLevels_AnsiColors_IndentClamping_And_EmptyMessageWithException()
    {
        string trace = Format(new SpacerConsoleFormatterOptions { UseAnsiColors = true, AddBlankSpacerLine = false }, LogLevel.Trace, "S", new EventId(1), "t");
        string crit = Format(new SpacerConsoleFormatterOptions { UseAnsiColors = true, AddBlankSpacerLine = false }, LogLevel.Critical, "S", new EventId(1), "c");
        string err = Format(new SpacerConsoleFormatterOptions { UseAnsiColors = true, AddBlankSpacerLine = false }, LogLevel.Error, "S", new EventId(1), "e");
        string info = Format(new SpacerConsoleFormatterOptions { UseAnsiColors = true, AddBlankSpacerLine = false }, LogLevel.Information, "S", new EventId(1), "i");
        string unkn = Format(new SpacerConsoleFormatterOptions { UseAnsiColors = true, AddBlankSpacerLine = false }, LogLevel.None, "S", new EventId(1), "u");

        Assert.Contains("\x1b[90mtrace\x1b[0m", trace, StringComparison.Ordinal);
        Assert.Contains("\x1b[1;31mcrit\x1b[0m", crit, StringComparison.Ordinal);
        Assert.Contains("\x1b[31mfail\x1b[0m", err, StringComparison.Ordinal);
        Assert.Contains("\x1b[32minfo\x1b[0m", info, StringComparison.Ordinal);
        Assert.Contains("unkn: S[1]", unkn, StringComparison.Ordinal);

        string clamped = Format(new SpacerConsoleFormatterOptions { ContinuationIndentExtra = 10_000, NestedIndent = -5, AddBlankSpacerLine = false }, LogLevel.Information, "S", new EventId(1), "l1\nl2");
        Assert.Contains("l2", clamped, StringComparison.Ordinal);

        string emptyWithEx = Format(new SpacerConsoleFormatterOptions { AddBlankSpacerLine = false }, LogLevel.Error, "S", new EventId(1), "", new InvalidOperationException("only-ex"));
        Assert.Contains("only-ex", emptyWithEx, StringComparison.Ordinal);
    }

    [Fact]
    public void OptionsOnChange_UpdatesFormatting_And_NullWriterThrows()
    {
        var monitor = new MutableOptionsMonitor<SpacerConsoleFormatterOptions>(new SpacerConsoleFormatterOptions { AddBlankSpacerLine = true });
        using var formatter = new SpacerConsoleFormatter(monitor, new FixedTimeProvider(DateTimeOffset.UnixEpoch));

        var entry = new LogEntry<string>(LogLevel.Information, "App.Svc", new EventId(1), "hello", null, static (s, _) => s);
        Assert.Throws<ArgumentNullException>(() => formatter.Write(in entry, null, null!));

        using var sw1 = new StringWriter();
        formatter.Write(in entry, null, sw1);
        Assert.EndsWith(Environment.NewLine + Environment.NewLine, sw1.ToString(), StringComparison.Ordinal);

        monitor.Update(new SpacerConsoleFormatterOptions { AddBlankSpacerLine = false });
        using var sw2 = new StringWriter();
        formatter.Write(in entry, null, sw2);
        Assert.False(sw2.ToString().EndsWith(Environment.NewLine + Environment.NewLine, StringComparison.Ordinal));
    }

    [Fact]
    public void ShowDate_And_EmptyMessageHandling()
    {
        string dated = Format(new SpacerConsoleFormatterOptions { UseUtcTimestamp = true, ShowDate = true, AddBlankSpacerLine = false }, LogLevel.Information, "Svc", new EventId(1), "ok");
        string empty = Format(new SpacerConsoleFormatterOptions(), LogLevel.Information, "Svc", new EventId(1), "");

        Assert.StartsWith("2026-12-28 14:30:05Z ", dated, StringComparison.Ordinal);
        Assert.Equal(string.Empty, empty);
    }
}
