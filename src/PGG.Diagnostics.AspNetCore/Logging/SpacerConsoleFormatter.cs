using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;

namespace PGG.Diagnostics.AspNetCore.Logging;

/// <summary>
/// Readable console formatter supporting dotted-category trimming, scope rendering,
/// aligned multi-line messages and exceptions, bracket-preserving <c>key=value</c> reflow,
/// separator-based splitting, optional ANSI level colors, and optional blank spacer lines.
/// </summary>
public sealed class SpacerConsoleFormatter : ConsoleFormatter, IDisposable
{
    /// <summary>Formatter name registered with <see cref="ConsoleLoggerOptions.FormatterName"/>.</summary>
    public const string FormatterName = "spacer";

    private readonly IDisposable? _optionsReloadToken;
    private readonly TimeProvider _timeProvider;
    private SpacerConsoleFormatterOptions _opts;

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
    public override void Write<TState>(
        in LogEntry<TState> logEntry,
        IExternalScopeProvider? scopeProvider,
        TextWriter textWriter)
    {
        ArgumentNullException.ThrowIfNull(textWriter);

        var opts = _opts;
        string msg = logEntry.Formatter?.Invoke(logEntry.State, logEntry.Exception)
            ?? logEntry.State?.ToString()
            ?? string.Empty;

        if (msg.Length == 0 && logEntry.Exception is null)
            return;

        DateTimeOffset now = opts.UseUtcTimestamp
            ? _timeProvider.GetUtcNow()
            : _timeProvider.GetLocalNow();

        string timeFmt = ResolveTimeFormat(opts);
        string stamp = now.ToString(timeFmt, CultureInfo.InvariantCulture);

        string levelRaw = LevelToken(logEntry.LogLevel);
        string levelDisplay = opts.UseAnsiColors ? Colorize(logEntry.LogLevel, levelRaw) : levelRaw;

        string catRaw = string.IsNullOrEmpty(logEntry.Category) ? "-" : logEntry.Category;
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

        int padLen = plainHeaderLen + Math.Max(0, opts.ContinuationIndentExtra);
        string pad = new(' ', padLen);
        string nestedPad = pad + new string(' ', Math.Max(0, opts.NestedIndent));

        // 1) Explicit embedded newlines
        if (msg.Contains('\n', StringComparison.Ordinal))
        {
            using var sr = new StringReader(msg);
            string? line;
            bool first = true;
            while ((line = sr.ReadLine()) is not null)
            {
                textWriter.Write(first ? headerStr : pad);
                first = false;
                textWriter.WriteLine(line);
            }

            WriteScopesAndException(scopeProvider, logEntry.Exception, textWriter, pad, opts);
            return;
        }

        // 2) Auto multiline for k=v streams
        if (opts.AutoMultilineKeyValues &&
            TryReflowKeyValues(msg, opts.AutoMultilineMinPairs, out string headText, out List<string> pairs))
        {
            textWriter.Write(headerStr);
            textWriter.WriteLine(headText);
            foreach (string kv in pairs)
            {
                textWriter.Write(nestedPad);
                textWriter.WriteLine(kv);
            }

            WriteScopesAndException(scopeProvider, logEntry.Exception, textWriter, pad, opts);
            return;
        }

        // 3) Forced multiline splitting for configured categories
        if (ShouldForceMultiline(catRaw, cat, opts.ForceMultilineCategories) &&
            TryForcedSplit(msg, opts.ForceMultilineSeparators, out string firstChunk, out List<string> chunks))
        {
            textWriter.Write(headerStr);
            textWriter.WriteLine(firstChunk);
            foreach (string chunk in chunks)
            {
                textWriter.Write(nestedPad);
                textWriter.WriteLine(chunk);
            }

            WriteScopesAndException(scopeProvider, logEntry.Exception, textWriter, pad, opts);
            return;
        }

        // 4) Default single line
        textWriter.Write(headerStr);
        textWriter.WriteLine(msg);
        WriteScopesAndException(scopeProvider, logEntry.Exception, textWriter, pad, opts);
    }

    /// <inheritdoc />
    public void Dispose() => _optionsReloadToken?.Dispose();

    private static string ResolveTimeFormat(SpacerConsoleFormatterOptions opts)
    {
        if (!string.IsNullOrWhiteSpace(opts.TimeFormat))
            return opts.TimeFormat;
        if (!string.IsNullOrWhiteSpace(opts.TimestampFormat))
            return opts.TimestampFormat;
        if (opts.UseUtcTimestamp)
            return opts.ShowDate ? "yyyy-MM-dd HH:mm:ss'Z' " : "HH:mm:ss'Z' ";
        return opts.ShowDate ? "yyyy-MM-dd HH:mm:ss " : "HH:mm:ss ";
    }

    private static void WriteScopesAndException(
        IExternalScopeProvider? scopeProvider,
        Exception? ex,
        TextWriter textWriter,
        string pad,
        SpacerConsoleFormatterOptions opts)
    {
        if (opts.IncludeScopes && scopeProvider is not null)
        {
            scopeProvider.ForEachScope(static (scope, state) =>
            {
                string? s = scope?.ToString();
                if (!string.IsNullOrEmpty(s))
                {
                    state.Writer.Write(state.Pad);
                    state.Writer.Write("=> ");
                    state.Writer.WriteLine(s);
                }
            }, (Writer: textWriter, Pad: pad));
        }

        if (ex is not null)
        {
            using var sr = new StringReader(ex.ToString());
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

    private static bool KeepFull(string cat, string[]? whitelist)
    {
        if (whitelist is null || whitelist.Length == 0)
            return false;

        foreach (string w in whitelist)
        {
            if (string.IsNullOrWhiteSpace(w))
                continue;
            if (cat.Equals(w, StringComparison.Ordinal) || cat.EndsWith(w, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private static string TrimTail(string cat, int tailSegments)
    {
        if (tailSegments <= 0)
            return cat;

        string[] parts = cat.Split('.');
        if (parts.Length <= tailSegments)
            return cat;

        return string.Join('.', parts[^tailSegments..]);
    }

    private static bool ShouldForceMultiline(string rawCat, string trimmedCat, string[]? forceList)
    {
        if (forceList is null || forceList.Length == 0)
            return false;

        foreach (string f in forceList)
        {
            if (string.IsNullOrWhiteSpace(f))
                continue;
            if (rawCat.EndsWith(f, StringComparison.Ordinal) || trimmedCat.EndsWith(f, StringComparison.Ordinal))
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

        for (int i = firstKv; i < tokens.Count; i++)
        {
            string t = tokens[i];
            if (LooksLikeKv(t))
                pairs.Add(t);
            else if (pairs.Count > 0)
                pairs[^1] = pairs[^1] + " " + t;
            else
                return false;
        }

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
