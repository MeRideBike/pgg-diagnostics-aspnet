using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace PGG.Diagnostics.AspNetCore.Threads;

/// <summary>
/// Monitors ThreadPool availability and injection-throttling pressure on a dedicated background OS thread
/// so that actual ThreadPool starvation cannot stall or blind the watchdog itself.
/// Detects both <c>WorkersMax</c> exhaustion and realistic <c>WorkersMin</c> hill-climbing backlog pressure.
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
    private TaskCompletionSource? _exitedTcs;
    private bool _disposed;

    private sealed class WatchState
    {
        public int LowAvailStreak;
        public int CritStreak;
        public long SampleIndex;
        public long PrevPending;
        public long PrevCompleted;
        public int PrevThreadPoolThreads;
        public bool HasPrev;
    }

    private readonly WatchState _testState = new();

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
        cancellationToken.ThrowIfCancellationRequested();

        lock (_lifecycleLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_thread is { IsAlive: true })
                return Task.CompletedTask;

            var cts = new CancellationTokenSource();
            var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var state = new WatchState();
            var thread = new Thread(() => RunLoop(exited, state, cts.Token))
            {
                Name = "PGG.ThreadWatchdog",
                IsBackground = true,
            };

            try
            {
                thread.Start();
            }
            catch
            {
                cts.Dispose();
                throw;
            }

            _cts = cts;
            _thread = thread;
            _exitedTcs = exited;
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        CancellationTokenSource? cts;
        TaskCompletionSource? exited;

        lock (_lifecycleLock)
        {
            cts = _cts;
            exited = _exitedTcs;
            _cts = null;
            _thread = null;
            _exitedTcs = null;
        }

        if (cts is null)
            return;

        try
        {
            await cts.CancelAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        bool joined = true;
        if (exited is not null)
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(StopJoinTimeout);
            try
            {
                await exited.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                joined = false;
                if (!cancellationToken.IsCancellationRequested)
                    ThreadWatchMessages.JoinTimeout(_log, (int)StopJoinTimeout.TotalMilliseconds);
            }
        }

        if (joined)
            cts.Dispose();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        CancellationTokenSource? cts;
        Thread? thread;

        lock (_lifecycleLock)
        {
            if (_disposed)
                return;
            _disposed = true;
            cts = _cts;
            thread = _thread;
            _cts = null;
            _thread = null;
            _exitedTcs = null;
        }

        if (cts is null)
            return;

        try
        {
            cts.Cancel();
            bool joined = thread is null || thread.Join(StopJoinTimeout);
            if (joined)
                cts.Dispose();
            else
                ThreadWatchMessages.JoinTimeout(_log, (int)StopJoinTimeout.TotalMilliseconds);
        }
        catch (ObjectDisposedException)
        {
            // Already disposed during concurrent teardown.
        }
    }

    internal void EvaluateSample(in ThreadStats.Snapshot s) => EvaluateSample(in s, _testState);

    private void EvaluateSample(in ThreadStats.Snapshot s, WatchState state)
    {
        int infoEvery = Math.Max(0, _opts.InfoEveryNSamples);
        int warnPct = Math.Clamp(_opts.WarnAvailPercent, 0, 100);
        int warnConsec = Math.Max(1, _opts.WarnConsecutive);
        int critConsec = Math.Max(1, _opts.CritConsecutive);

        if (infoEvery > 0)
        {
            state.SampleIndex++;
            if (state.SampleIndex % infoEvery == 0)
            {
                ThreadWatchMessages.PoolInfo(
                    _log,
                    s.WorkersUsed,
                    s.WorkersMin,
                    s.WorkersMax,
                    s.WorkersAvail,
                    s.IoUsed,
                    s.IoMin,
                    s.IoMax,
                    s.IoAvail,
                    s.ThreadPoolThreads,
                    s.ProcessThreads,
                    s.Pending,
                    s.Completed);
            }
        }

        bool workersExhausted = s.WorkersAvail == 0 && s.Pending > 0;
        bool lowAvailMax = s.WorkersMax > 0
            ? (long)s.WorkersAvail * 100L <= (long)warnPct * s.WorkersMax
            : s.Pending > 0;

        int minBacklog = Math.Max(s.WorkersMin, 1);
        bool atMinWorkers = s.WorkersMin > 0 && s.WorkersUsed >= s.WorkersMin && s.Pending >= minBacklog;
        bool stalledOrGrowing = state.HasPrev && (
            s.Completed <= state.PrevCompleted ||
            s.ThreadPoolThreads <= state.PrevThreadPoolThreads ||
            s.Pending > state.PrevPending);
        bool injectionPressure = atMinWorkers && stalledOrGrowing;

        if ((lowAvailMax || injectionPressure || workersExhausted) && s.Pending > 0)
        {
            state.LowAvailStreak++;
            if (state.LowAvailStreak >= warnConsec)
            {
                string reason = workersExhausted
                    ? "no_available_workers"
                    : lowAvailMax
                        ? "low_available_workers"
                        : "injection_throttling_pressure";
                ThreadWatchMessages.PoolWarn(_log, reason, s.WorkersUsed, s.WorkersMin, s.WorkersAvail, s.WorkersMax, s.ThreadPoolThreads, s.Pending);
                state.LowAvailStreak = 0;
            }
        }
        else
        {
            state.LowAvailStreak = 0;
        }

        // Avoid Critical false positives on healthy steady Pending=1 bursts or active ThreadPool hill-climbing expansion.
        bool severeSaturation = s.WorkersMin > 0
            && s.ThreadPoolThreads >= s.WorkersMin
            && s.WorkersUsed >= s.ThreadPoolThreads
            && s.Pending >= minBacklog
            && state.HasPrev
            && (s.Completed <= state.PrevCompleted
                || (s.ThreadPoolThreads <= state.PrevThreadPoolThreads && s.Pending >= Math.Max(s.WorkersMin * 2, 1)));

        if (workersExhausted || severeSaturation)
        {
            state.CritStreak++;
            if (state.CritStreak >= critConsec)
            {
                string reason = workersExhausted ? "no_available_workers" : "sustained_saturation_backlog";
                ThreadWatchMessages.PoolCrit(_log, reason, s.WorkersUsed, s.WorkersAvail, s.ThreadPoolThreads, s.Pending);
                state.CritStreak = 0;
            }
        }
        else
        {
            state.CritStreak = 0;
        }

        state.PrevPending = s.Pending;
        state.PrevCompleted = s.Completed;
        state.PrevThreadPoolThreads = s.ThreadPoolThreads;
        state.HasPrev = true;
    }

    private void RunLoop(TaskCompletionSource exited, WatchState state, CancellationToken ct)
    {
        int periodMs = Math.Max(MinPeriodMs, _opts.PeriodMs);

        try
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    ThreadStats.Snapshot snapshot = _capture();
                    EvaluateSample(in snapshot, state);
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
        finally
        {
            exited.TrySetResult();
        }
    }
}
