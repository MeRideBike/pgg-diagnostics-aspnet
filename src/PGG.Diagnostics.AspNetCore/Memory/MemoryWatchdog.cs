using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace PGG.Diagnostics.AspNetCore.Memory;

/// <summary>Periodically logs process RSS, private memory, managed heap, thread count, and GC generation counts.</summary>
public sealed class MemoryWatchdog : BackgroundService
{
    private const int MinPeriodMs = 100;
    private const double BytesPerMiB = 1024.0 * 1024.0;

    private readonly ILogger<MemoryWatchdog> _log;
    private readonly MemoryWatchOptions _opts;
    private readonly Func<MemorySnapshot> _capture;
    private readonly TimeProvider _timeProvider;

    private long _lastRssWarnTs = long.MinValue;
    private long _lastHeapWarnTs = long.MinValue;

    internal readonly record struct MemorySnapshot(
        double RssMb,
        double PrivMb,
        double HeapMb,
        int Threads,
        int Gc0,
        int Gc1,
        int Gc2);

    /// <summary>Initializes a new instance of <see cref="MemoryWatchdog"/>.</summary>
    /// <param name="log">Target logger.</param>
    /// <param name="opts">Watchdog options.</param>
    public MemoryWatchdog(ILogger<MemoryWatchdog> log, IOptions<MemoryWatchOptions> opts)
        : this(log, opts, CaptureLive, TimeProvider.System)
    {
    }

    internal MemoryWatchdog(
        ILogger<MemoryWatchdog> log,
        IOptions<MemoryWatchOptions> opts,
        Func<MemorySnapshot> capture,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(opts);
        ArgumentNullException.ThrowIfNull(capture);

        _log = log;
        _opts = opts.Value ?? new MemoryWatchOptions();
        _capture = capture;
        _timeProvider = timeProvider ?? TimeProvider.System;

        ValidateThreshold(_opts.WarnRssMb, nameof(MemoryWatchOptions.WarnRssMb));
        ValidateThreshold(_opts.WarnHeapMb, nameof(MemoryWatchOptions.WarnHeapMb));
        if (_opts.WarnCooldown < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(opts), _opts.WarnCooldown, "WarnCooldown must be non-negative.");
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (stoppingToken.IsCancellationRequested)
            return;

        await Task.Yield();

        int periodMs = Math.Max(MinPeriodMs, _opts.PeriodMs);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(periodMs), _timeProvider);

        try
        {
            do
            {
                bool shouldSample = _log.IsEnabled(LogLevel.Information)
                    || (_opts.WarnRssMb > 0 && _log.IsEnabled(LogLevel.Warning))
                    || (_opts.WarnHeapMb > 0 && _log.IsEnabled(LogLevel.Warning));

                if (shouldSample)
                {
                    try
                    {
                        MemorySnapshot s = _capture();
                        EvaluateSample(in s);
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        MemoryWatchMessages.SampleFailed(_log, ex);
                    }
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }

    internal void EvaluateSample(in MemorySnapshot s)
    {
        MemoryWatchMessages.SampleInfo(_log, s.RssMb, s.PrivMb, s.HeapMb, s.Threads, s.Gc0, s.Gc1, s.Gc2);

        long nowTs = _timeProvider.GetTimestamp();
        TimeSpan cooldown = _opts.WarnCooldown;

        if (_opts.WarnRssMb > 0 && s.RssMb >= _opts.WarnRssMb &&
            (cooldown == TimeSpan.Zero || _lastRssWarnTs == long.MinValue || _timeProvider.GetElapsedTime(_lastRssWarnTs, nowTs) >= cooldown))
        {
            _lastRssWarnTs = nowTs;
            MemoryWatchMessages.HighRssWarning(_log, s.RssMb, _opts.WarnRssMb, s.PrivMb);
        }

        if (_opts.WarnHeapMb > 0 && s.HeapMb >= _opts.WarnHeapMb &&
            (cooldown == TimeSpan.Zero || _lastHeapWarnTs == long.MinValue || _timeProvider.GetElapsedTime(_lastHeapWarnTs, nowTs) >= cooldown))
        {
            _lastHeapWarnTs = nowTs;
            MemoryWatchMessages.HighHeapWarning(_log, s.HeapMb, _opts.WarnHeapMb, s.Gc2);
        }
    }

    private static void ValidateThreshold(double value, string paramName)
    {
        if (double.IsNaN(value) || double.IsInfinity(value) || value < 0)
            throw new ArgumentOutOfRangeException(paramName, value, "Memory warning threshold must be finite and non-negative.");
    }

    private static MemorySnapshot CaptureLive()
    {
        using var proc = Process.GetCurrentProcess();
        return new MemorySnapshot(
            proc.WorkingSet64 / BytesPerMiB,
            proc.PrivateMemorySize64 / BytesPerMiB,
            GC.GetTotalMemory(false) / BytesPerMiB,
            proc.Threads.Count,
            GC.CollectionCount(0),
            GC.CollectionCount(1),
            GC.CollectionCount(2));
    }
}
