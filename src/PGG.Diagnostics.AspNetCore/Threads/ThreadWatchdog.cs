using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace PGG.Diagnostics.AspNetCore.Threads;

/// <summary>
/// Monitors ThreadPool availability and pending work on a dedicated background OS thread
/// so that actual ThreadPool starvation cannot stall or blind the watchdog itself.
/// </summary>
public sealed class ThreadWatchdog : IHostedService, IDisposable
{
    private const int MinPeriodMs = 100;
    private static readonly TimeSpan StopJoinTimeout = TimeSpan.FromSeconds(5);

    private readonly ILogger<ThreadWatchdog> _log;
    private readonly ThreadWatchOptions _opts;
    private readonly Func<ThreadStats.Snapshot> _capture;

    private readonly object _lifecycleLock = new();
    private CancellationTokenSource? _cts;
    private Thread? _thread;

    private int _lowAvailStreak;
    private int _zeroAvailStreak;
    private long _sampleIndex;
    private bool _disposed;

    /// <summary>Initializes a new instance of <see cref="ThreadWatchdog"/>.</summary>
    /// <param name="log">Target logger.</param>
    /// <param name="opts">Watchdog options.</param>
    public ThreadWatchdog(ILogger<ThreadWatchdog> log, IOptions<ThreadWatchOptions> opts)
        : this(log, opts, ThreadStats.Capture)
    {
    }

    internal ThreadWatchdog(
        ILogger<ThreadWatchdog> log,
        IOptions<ThreadWatchOptions> opts,
        Func<ThreadStats.Snapshot> capture)
    {
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(opts);
        ArgumentNullException.ThrowIfNull(capture);

        _log = log;
        _opts = opts.Value ?? new ThreadWatchOptions();
        _capture = capture;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_lifecycleLock)
        {
            if (_thread is not null)
                return Task.CompletedTask;

            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            _thread = new Thread(() => RunLoop(ct))
            {
                Name = "PGG.ThreadWatchdog",
                IsBackground = true,
            };
            _thread.Start();
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        CancellationTokenSource? cts;
        Thread? thread;

        lock (_lifecycleLock)
        {
            cts = _cts;
            thread = _thread;
            _cts = null;
            _thread = null;
        }

        if (cts is null)
            return Task.CompletedTask;

        try
        {
            cts.Cancel();
            bool joined = thread is null || thread.Join(StopJoinTimeout);
            if (joined)
                cts.Dispose();
        }
        catch (ObjectDisposedException)
        {
            // Already disposed during concurrent teardown.
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        StopAsync(CancellationToken.None).GetAwaiter().GetResult();
    }

    internal void EvaluateSample(in ThreadStats.Snapshot s)
    {
        int infoEvery = Math.Max(0, _opts.InfoEveryNSamples);
        int warnPct = Math.Clamp(_opts.WarnAvailPercent, 0, 100);
        int warnConsec = Math.Max(1, _opts.WarnConsecutive);
        int critConsec = Math.Max(1, _opts.CritConsecutive);

        if (infoEvery > 0)
        {
            _sampleIndex++;
            if (_sampleIndex % infoEvery == 0)
            {
                ThreadWatchMessages.PoolInfo(
                    _log,
                    s.WorkersUsed,
                    s.WorkersMax,
                    s.WorkersAvail,
                    s.IoUsed,
                    s.IoMax,
                    s.IoAvail,
                    s.ThreadPoolThreads,
                    s.ProcessThreads,
                    s.Pending,
                    s.Completed);
            }
        }

        long availPct = s.WorkersMax <= 0 ? 100L : (long)s.WorkersAvail * 100L / s.WorkersMax;
        if (availPct <= warnPct && s.Pending > 0)
        {
            _lowAvailStreak++;
            if (_lowAvailStreak >= warnConsec)
            {
                ThreadWatchMessages.PoolWarn(_log, s.WorkersAvail, s.WorkersMax, s.Pending);
                _lowAvailStreak = 0;
            }
        }
        else
        {
            _lowAvailStreak = 0;
        }

        if (s.WorkersAvail == 0 && s.Pending > 0)
        {
            _zeroAvailStreak++;
            if (_zeroAvailStreak >= critConsec)
            {
                ThreadWatchMessages.PoolCrit(_log, s.Pending);
                _zeroAvailStreak = 0;
            }
        }
        else
        {
            _zeroAvailStreak = 0;
        }
    }

    private void RunLoop(CancellationToken ct)
    {
        int periodMs = Math.Max(MinPeriodMs, _opts.PeriodMs);

        while (!ct.IsCancellationRequested)
        {
            try
            {
                ThreadStats.Snapshot snapshot = _capture();
                EvaluateSample(in snapshot);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                ThreadWatchMessages.SampleFailed(_log, ex);
            }

            if (ct.WaitHandle.WaitOne(periodMs))
                break;
        }
    }
}
