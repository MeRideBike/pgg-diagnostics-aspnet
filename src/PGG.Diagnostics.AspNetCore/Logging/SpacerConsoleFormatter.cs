using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;

namespace PGG.Diagnostics.AspNetCore.Logging;

/// <summary>
/// Readable console formatter supporting dotted-category trimming, sanitized scope rendering,
/// aligned multi-line messages and exceptions, bracket-preserving O(n) <c>key=value</c> reflow,
/// separator-based splitting, optional ANSI level colors, and optional blank spacer lines.
/// </summary>
public sealed class SpacerConsoleFormatter : ConsoleFormatter, IDisposable
{
    /// <summary>Formatter name registered with <see cref="ConsoleLoggerOptions.FormatterName"/>.</summary>
    public const string FormatterName = "spacer";

    private const int MaxIndent = 64;
    private const int MaxAutoReflowLength = 16 * 1024;
    private const int MaxScopeLength = 1024;

    private readonly IDisposable? _optionsReloadToken;
    private readonly TimeProvider _timeProvider;
    private volatile SpacerConsoleFormatterOptions _opts;

    /// <summary>Initializes a new instance of <see cref="SpacerConsoleFormatter"/>.</summary>
    /// <param name="options">Monitored formatter options.</param>
    public SpacerConsoleFormatter(IOptionsMonitor<SpacerConsoleFormatterOptions> options)
        : this(options, TimeProvider.System)
    {
    }

    internal SpacerConsoleFormatter(IOptionsMonitor<SpacerConsoleFormatterOptions> options, TimeProvider timeProvider)
        : base(FormatterName)
    {
        ArgumentNullException.ThrowIfNull(options);
        _timeProvider = timeProvider ?? TimeProvider.System;
        _opts = options.CurrentValue ?? new SpacerConsoleFormatterOptions();
        _optionsReloadToken = options.OnChange(updated => _opts = updated ?? new SpacerConsoleFormatterOptions());
    }

    /// <inheritdoc />
    /// <remarks>
    /// Thread-safe when invoked with per-call <see cref="TextWriter"/> instances (as standard <c>ConsoleLogger</c> does).
    /// Callers passing a shared <see cref="TextWriter"/> across threads must synchronize writes externally.
    /// </remarks>
    public override void Write<TState>(
        in LogEntry<TState> logEntry,
        IExternalScopeProvider? scopeProvider,
        TextWriter textWriter)
    {
        ArgumentNullException.ThrowIfNull(textWriter);

        SpacerConsoleFormatterOptions opts = _opts;
        string msgRaw = logEntry.Formatter?.Invoke(logEntry.State, logEntry.Exception)
            ?? logEntry.State?.ToString()
            ?? string.Empty;

        if (msgRaw.Length == 0 && logEntry.Exception is null)
            return;

        string msg = LogSanitizer.Sanitize(msgRaw, msgRaw.Length, allowNewlines: true);

        DateTimeOffset now = opts.UseUtcTimestamp
            ? _timeProvider.GetUtcNow()
            : _timeProvider.GetLocalNow();

        string stamp = FormatTimestamp(now, opts);

        string levelRaw = LevelToken(logEntry.LogLevel);
        string levelDisplay = opts.UseAnsiColors ? Colorize(logEntry.LogLevel, levelRaw) : levelRaw;

        string catRaw = string.IsNullOrEmpty(logEntry.Category)
            ? "-"
            : LogSanitizer.Sanitize(logEntry.Category, logEntry.Category.Length);
        string cat = KeepFull(catRaw, opts.CategoryWhitelist) ? catRaw : TrimTail(catRaw, opts.TailSegments);

        int plainHeaderLen = stamp.Length + levelRaw.Length + 2 + cat.Length + 1;
        var header = new StringBuilder(plainHeaderLen + 24)
            .Append(stamp)
            .Append(levelDisplay)
            .Append(": ")
            .Append(cat);

        if (opts.ShowEventId)
        {
            string eid = logEntry.EventId.Id.ToString(CultureInfo.InvariantCulture);
            header.Append('[').Append(eid).Append(']');
            plainHeaderLen += eid.Length + 2;
        }

        header.Append(' ');
        string headerStr = header.ToString();

        string? pad = null;
        string GetPad()
        {
            if (pad is not null)
                return pad;
            int padLen = plainHeaderLen + Math.Clamp(opts.ContinuationIndentExtra, 0, MaxIndent);
            pad = new string(' ', padLen);
            return pad;
        }

        // 1) Explicit embedded newlines (including bare '\r')
        if (msg.AsSpan().IndexOfAny('\n', '\r') >= 0)
        {
            using var sr = new StringReader(msg);
            string? line;
            bool first = true;
            while ((line = sr.ReadLine()) is not null)
            {
                textWriter.Write(first ? headerStr : GetPad());
                first = false;
                textWriter.WriteLine(line);
            }

            WriteScopesAndException(scopeProvider, logEntry.Exception, textWriter, GetPad, opts);
            return;
        }

        // 2) Auto multiline for k=v streams (O(n), bounded length, short-circuits without '=')
        if (opts.AutoMultilineKeyValues &&
            msg.Length <= MaxAutoReflowLength &&
            msg.Contains('=', StringComparison.Ordinal) &&
            TryReflowKeyValues(msg, opts.AutoMultilineMinPairs, out string headText, out List<string> pairs))
        {
            string nestedPad = GetPad() + new string(' ', Math.Clamp(opts.NestedIndent, 0, MaxIndent));
            textWriter.Write(headerStr);
            textWriter.WriteLine(headText);
            foreach (string kv in pairs)
            {
                textWriter.Write(nestedPad);
                textWriter.WriteLine(kv);
            }

            WriteScopesAndException(scopeProvider, logEntry.Exception, textWriter, GetPad, opts);
            return;
        }

        // 3) Forced multiline splitting for configured categories
        if (ShouldForceMultiline(catRaw, cat, opts.ForceMultilineCategories) &&
            TryForcedSplit(msg, opts.ForceMultilineSeparators, out string firstChunk, out List<string> chunks))
        {
            string nestedPad = GetPad() + new string(' ', Math.Clamp(opts.NestedIndent, 0, MaxIndent));
            textWriter.Write(headerStr);
            textWriter.WriteLine(firstChunk);
            foreach (string chunk in chunks)
            {
                textWriter.Write(nestedPad);
                textWriter.WriteLine(chunk);
            }

            WriteScopesAndException(scopeProvider, logEntry.Exception, textWriter, GetPad, opts);
            return;
        }

        // 4) Default single line
        textWriter.Write(headerStr);
        textWriter.WriteLine(msg);
        WriteScopesAndException(scopeProvider, logEntry.Exception, textWriter, GetPad, opts);
    }

    /// <inheritdoc />
    public void Dispose() => _optionsReloadToken?.Dispose();

    private static string FormatTimestamp(DateTimeOffset now, SpacerConsoleFormatterOptions opts)
    {
        string fallback = opts.UseUtcTimestamp
            ? (opts.ShowDate ? "yyyy-MM-dd HH:mm:ss'Z' " : "HH:mm:ss'Z' ")
            : (opts.ShowDate ? "yyyy-MM-dd HH:mm:ss " : "HH:mm:ss ");

        string timeFmt = !string.IsNullOrWhiteSpace(opts.TimeFormat)
            ? opts.TimeFormat
            : !string.IsNullOrWhiteSpace(opts.TimestampFormat)
                ? opts.TimestampFormat
                : fallback;

        string stamp;
        try
        {
            stamp = now.ToString(timeFmt, CultureInfo.InvariantCulture);
        }
        catch (FormatException)
        {
            stamp = now.ToString(fallback, CultureInfo.InvariantCulture);
        }

        if (stamp.Length > 0 && !char.IsWhiteSpace(stamp[^1]))
            stamp += ' ';

        return stamp;
    }

    private static void WriteScopesAndException(
        IExternalScopeProvider? scopeProvider,
        Exception? ex,
        TextWriter textWriter,
        Func<string> getPad,
        SpacerConsoleFormatterOptions opts)
    {
        if (opts.IncludeScopes && scopeProvider is not null)
        {
            string pad = getPad();
            scopeProvider.ForEachScope(static (scope, state) =>
            {
                string? raw;
                try
                {
                    raw = scope?.ToString();
                }
                catch
                {
                    raw = "<scope-error>";
                }

                if (string.IsNullOrEmpty(raw))
                    return;

                string safe = LogSanitizer.Sanitize(raw, MaxScopeLength, allowNewlines: true);
                using var sr = new StringReader(safe);
                string? line;
                bool first = true;
                while ((line = sr.ReadLine()) is not null)
                {
                    state.Writer.Write(state.Pad);
                    state.Writer.Write(first ? "=> " : "   ");
                    first = false;
                    state.Writer.WriteLine(line);
                }
            }, (Writer: textWriter, Pad: pad));
        }

        if (ex is not null)
        {
            string pad = getPad();
            string exText = ex.ToString();
            string safeEx = LogSanitizer.Sanitize(exText, exText.Length, allowNewlines: true);
            using var sr = new StringReader(safeEx);
            string? line;
            while ((line = sr.ReadLine()) is not null)
            {
                textWriter.Write(pad);
                textWriter.WriteLine(line);
            }
        }

        if (opts.AddBlankSpacerLine)
            textWriter.WriteLine();
    }

    private static string LevelToken(LogLevel level) => level switch
    {
        LogLevel.Trace => "trace",
        LogLevel.Debug => "dbug",
        LogLevel.Information => "info",
        LogLevel.Warning => "warn",
        LogLevel.Error => "fail",
        LogLevel.Critical => "crit",
        _ => "unkn",
    };

    private static string Colorize(LogLevel level, string token) => level switch
    {
        LogLevel.Trace or LogLevel.Debug => $"\x1b[90m{token}\x1b[0m",
        LogLevel.Information => $"\x1b[32m{token}\x1b[0m",
        LogLevel.Warning => $"\x1b[33m{token}\x1b[0m",
        LogLevel.Error => $"\x1b[31m{token}\x1b[0m",
        LogLevel.Critical => $"\x1b[1;31m{token}\x1b[0m",
        _ => token,
    };

    private static bool MatchesCategorySuffix(string cat, string candidate) =>
        cat.Equals(candidate, StringComparison.Ordinal) ||
        (cat.Length > candidate.Length &&
         cat[cat.Length - candidate.Length - 1] == '.' &&
         cat.EndsWith(candidate, StringComparison.Ordinal));

    private static bool KeepFull(string cat, string[]? whitelist)
    {
        if (whitelist is null || whitelist.Length == 0)
            return false;

        foreach (string w in whitelist)
        {
            if (string.IsNullOrWhiteSpace(w))
                continue;
            if (MatchesCategorySuffix(cat, w))
                return true;
        }

        return false;
    }

    private static string TrimTail(string cat, int tailSegments)
    {
        if (tailSegments <= 0)
            return cat;

        int found = 0;
        for (int i = cat.Length - 1; i >= 0; i--)
        {
            if (cat[i] == '.')
            {
                found++;
                if (found == tailSegments)
                    return cat[(i + 1)..];
            }
        }

        return cat;
    }

    private static bool ShouldForceMultiline(string rawCat, string trimmedCat, string[]? forceList)
    {
        if (forceList is null || forceList.Length == 0)
            return false;

        foreach (string f in forceList)
        {
            if (string.IsNullOrWhiteSpace(f))
                continue;
            if (MatchesCategorySuffix(rawCat, f) || MatchesCategorySuffix(trimmedCat, f))
                return true;
        }

        return false;
    }

    private static bool TryForcedSplit(string message, string[]? separators, out string firstChunk, out List<string> chunks)
    {
        firstChunk = message;
        chunks = [];
        if (string.IsNullOrWhiteSpace(message))
            return false;

        string[] seps = separators is { Length: > 0 } ? separators : [" - "];
        int bestIdx = -1;
        string? bestSep = null;
        foreach (string sp in seps)
        {
            if (string.IsNullOrEmpty(sp))
                continue;
            int idx = message.IndexOf(sp, StringComparison.Ordinal);
            if (idx >= 0 && (bestIdx < 0 || idx < bestIdx))
            {
                bestIdx = idx;
                bestSep = sp;
            }
        }

        if (bestIdx < 0 || bestSep is null)
            return false;

        firstChunk = message[..bestIdx].Trim();
        string rest = message[(bestIdx + bestSep.Length)..];
        foreach (string piece in rest.Split(bestSep, StringSplitOptions.None))
        {
            string trimmed = piece.Trim();
            if (trimmed.Length > 0)
                chunks.Add(trimmed);
        }

        return chunks.Count > 0;
    }

    private static bool TryReflowKeyValues(string message, int minPairs, out string heading, out List<string> pairs)
    {
        heading = string.Empty;
        pairs = [];
        if (string.IsNullOrWhiteSpace(message))
            return false;

        List<string> tokens = TokenizePreservingBrackets(message);
        if (tokens.Count == 0)
            return false;

        int firstKv = -1;
        for (int i = 0; i < tokens.Count; i++)
        {
            if (LooksLikeKv(tokens[i]))
            {
                firstKv = i;
                break;
            }
        }

        if (firstKv < 0)
            return false;

        var current = new StringBuilder();
        for (int i = firstKv; i < tokens.Count; i++)
        {
            string t = tokens[i];
            if (LooksLikeKv(t))
            {
                if (current.Length > 0)
                {
                    pairs.Add(current.ToString());
                    current.Clear();
                }

                current.Append(t);
            }
            else if (current.Length > 0)
            {
                current.Append(' ').Append(t);
            }
            else
            {
                return false;
            }
        }

        if (current.Length > 0)
            pairs.Add(current.ToString());

        if (pairs.Count < Math.Max(1, minPairs))
        {
            pairs.Clear();
            return false;
        }

        if (firstKv > 0)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < firstKv; i++)
            {
                if (i > 0)
                    sb.Append(' ');
                sb.Append(tokens[i]);
            }

            heading = sb.ToString();
        }

        return true;

        static bool LooksLikeKv(string s)
        {
            int idx = s.IndexOf('=', StringComparison.Ordinal);
            return idx > 0 && idx < s.Length - 1;
        }
    }

    private static List<string> TokenizePreservingBrackets(string s)
    {
        var list = new List<string>(16);
        var sb = new StringBuilder();
        int bracket = 0;

        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '[')
                bracket++;
            else if (c == ']' && bracket > 0)
                bracket--;

            if (char.IsWhiteSpace(c) && bracket == 0)
            {
                Flush();
            }
            else
            {
                sb.Append(c);
            }
        }

        Flush();
        return list;

        void Flush()
        {
            if (sb.Length == 0)
                return;
            list.Add(sb.ToString());
            sb.Clear();
        }
    }
}
