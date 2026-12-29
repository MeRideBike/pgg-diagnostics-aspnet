using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace PGG.Diagnostics.AspNetCore.Tests;

internal sealed record CapturedLog(LogLevel Level, EventId EventId, string Message, Exception? Exception);

internal sealed class RecordingLogger<T> : ILogger<T>
{
    public ConcurrentQueue<CapturedLog> Entries { get; } = new();
    public LogLevel MinimumLevel { get; set; } = LogLevel.Trace;

    public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;

    public bool IsEnabled(LogLevel logLevel) => logLevel >= MinimumLevel && logLevel != LogLevel.None;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel))
            return;
        Entries.Enqueue(new CapturedLog(logLevel, eventId, formatter(state, exception), exception));
    }

    private sealed class NullScope : IDisposable
    {
        public static readonly NullScope Instance = new();
        public void Dispose() { }
    }
}
