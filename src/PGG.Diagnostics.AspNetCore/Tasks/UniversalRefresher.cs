using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PGG.Diagnostics.AspNetCore.Logging;

namespace PGG.Diagnostics.AspNetCore.Tasks;

internal static partial class RefresherMessages
{
    [LoggerMessage(EventId = 2301, EventName = "RefreshTaskStarting", Level = LogLevel.Information, Message = "Refresher task {TaskName} starting with interval {Interval} and initialDelay {InitialDelay}")]
    public static partial void TaskStarting(ILogger logger, string taskName, TimeSpan interval, TimeSpan initialDelay);

    [LoggerMessage(EventId = 2302, EventName = "RefreshTickSkipped", Level = LogLevel.Warning, Message = "Refresher task {TaskName} skipped tick (previous run still in progress)")]
    public static partial void TickSkipped(ILogger logger, string taskName);

    [LoggerMessage(EventId = 2303, EventName = "RefreshTickSucceeded", Level = LogLevel.Debug, Message = "Refresher task {TaskName} executed in {ElapsedMs}ms")]
    public static partial void TickSucceeded(ILogger logger, string taskName, long elapsedMs);

    [LoggerMessage(EventId = 2304, EventName = "RefreshTickFailed", Level = LogLevel.Error, Message = "Refresher task {TaskName} failed; backing off for {Backoff}")]
    public static partial void TickFailed(ILogger logger, string taskName, TimeSpan backoff, Exception ex);

    [LoggerMessage(EventId = 2305, EventName = "RefreshLoopFailed", Level = LogLevel.Error, Message = "Refresher task {TaskName} loop terminated unexpectedly")]
    public static partial void LoopFailed(ILogger logger, string taskName, Exception ex);

    [LoggerMessage(EventId = 2306, EventName = "DuplicateRefreshTaskName", Level = LogLevel.Warning, Message = "Multiple refresh tasks share name '{TaskName}'; prefer unique names for log correlation")]
    public static partial void DuplicateTaskName(ILogger logger, string taskName);
}

/// <summary>
/// Hosted service that runs each registered <see cref="IRefreshTask"/> on its own <see cref="PeriodicTimer"/>
/// loop with startup jitter, non-overlapping tick skipping, per-tick <see cref="AsyncServiceScope"/> isolation,
/// error backoff, and graceful shutdown that awaits in-flight runs (bounded by <c>HostOptions.ShutdownTimeout</c>).
/// </summary>
public sealed class UniversalRefresher : BackgroundService
{
    private const int MaxTaskNameLength = 128;
    internal static readonly TimeSpan MaxTimerDelay = TimeSpan.FromMilliseconds(uint.MaxValue - 2);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<UniversalRefresher> _log;
    private readonly IRefreshTask[] _tasks;
    private readonly UniversalRefresherOptions _opts;
    private readonly TimeProvider _timeProvider;

    /// <summary>Initializes a new instance of <see cref="UniversalRefresher"/>.</summary>
    /// <param name="scopeFactory">Factory creating an isolated scope for every task execution.</param>
    /// <param name="log">Target logger.</param>
    /// <param name="tasks">Registered refresh tasks.</param>
    /// <param name="options">Refresher configuration options.</param>
    public UniversalRefresher(
        IServiceScopeFactory scopeFactory,
        ILogger<UniversalRefresher> log,
        IEnumerable<IRefreshTask> tasks,
        IOptions<UniversalRefresherOptions> options)
        : this(scopeFactory, log, tasks, options, TimeProvider.System)
    {
    }

    internal UniversalRefresher(
        IServiceScopeFactory scopeFactory,
        ILogger<UniversalRefresher> log,
        IEnumerable<IRefreshTask> tasks,
        IOptions<UniversalRefresherOptions> options,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(scopeFactory);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(tasks);
        ArgumentNullException.ThrowIfNull(options);

        _scopeFactory = scopeFactory;
        _log = log;
        _tasks = tasks.ToArray();
        _opts = options.Value ?? new UniversalRefresherOptions();
        _timeProvider = timeProvider ?? TimeProvider.System;

        if (_opts.DefaultErrorBackoff < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options), _opts.DefaultErrorBackoff, "DefaultErrorBackoff must be non-negative.");

        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (IRefreshTask task in _tasks)
        {
            ArgumentNullException.ThrowIfNull(task);
            if (string.IsNullOrWhiteSpace(task.Name))
                throw new ArgumentException("Refresh task Name must not be null, empty, or whitespace.", nameof(tasks));

            if (task.Interval <= TimeSpan.Zero || task.Interval > MaxTimerDelay)
                throw new ArgumentOutOfRangeException(nameof(tasks), task.Interval, $"Refresh task '{task.Name}' Interval must be > 0 and <= {MaxTimerDelay.TotalMilliseconds}ms.");

            if (task.InitialDelay is { } init && (init < TimeSpan.Zero || init > MaxTimerDelay))
                throw new ArgumentOutOfRangeException(nameof(tasks), init, $"Refresh task '{task.Name}' InitialDelay must be >= 0 and <= {MaxTimerDelay.TotalMilliseconds}ms.");

            if (task.ErrorBackoff is { } backoff && backoff < TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(tasks), backoff, $"Refresh task '{task.Name}' ErrorBackoff must be non-negative.");

            if (!seenNames.Add(task.Name))
                RefresherMessages.DuplicateTaskName(_log, LogSanitizer.Sanitize(task.Name, MaxTaskNameLength));
        }
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_tasks.Length == 0)
            return;

        Task[] loops = new Task[_tasks.Length];
        for (int i = 0; i < _tasks.Length; i++)
            loops[i] = RunTaskLoopAsync(_tasks[i], stoppingToken);

        await Task.WhenAll(loops).ConfigureAwait(false);
    }

    private async Task RunTaskLoopAsync(IRefreshTask task, CancellationToken ct)
    {
        string safeName = LogSanitizer.Sanitize(task.Name, MaxTaskNameLength);
        Task<DateTimeOffset?>? inFlight = null;

        try
        {
            int maxJitter = Math.Max(0, _opts.MaxStartupJitterMs);
            TimeSpan jitter = maxJitter > 0
                ? TimeSpan.FromMilliseconds(Random.Shared.NextInt64(0, (long)maxJitter + 1))
                : TimeSpan.Zero;

            TimeSpan rawInitial = task.InitialDelay ?? TimeSpan.Zero;
            TimeSpan initialDelay = rawInitial > MaxTimerDelay - jitter ? MaxTimerDelay : rawInitial + jitter;

            RefresherMessages.TaskStarting(_log, safeName, task.Interval, initialDelay);

            DateTimeOffset backoffUntil = DateTimeOffset.MinValue;

            if (initialDelay > TimeSpan.Zero)
                await Task.Delay(initialDelay, _timeProvider, ct).ConfigureAwait(false);

            using var timer = new PeriodicTimer(task.Interval, _timeProvider);
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (inFlight is not null)
                {
                    if (!inFlight.IsCompleted)
                    {
                        RefresherMessages.TickSkipped(_log, safeName);
                        continue;
                    }

                    Task<DateTimeOffset?> completed = inFlight;
                    inFlight = null;
                    DateTimeOffset? maybeBackoff = await completed.ConfigureAwait(false);
                    if (maybeBackoff.HasValue)
                        backoffUntil = maybeBackoff.Value;
                }

                if (_timeProvider.GetUtcNow() < backoffUntil)
                    continue;

                inFlight = ExecuteOnceAsync(task, safeName, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Normal graceful shutdown.
        }
        catch (Exception ex)
        {
            RefresherMessages.LoopFailed(_log, safeName, ex);
        }
        finally
        {
            if (inFlight is not null)
            {
                try
                {
                    _ = await inFlight.ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    // In-flight task observed shutdown cancellation.
                }
                catch (Exception ex)
                {
                    RefresherMessages.LoopFailed(_log, safeName, ex);
                }
            }
        }
    }

    private async Task<DateTimeOffset?> ExecuteOnceAsync(IRefreshTask task, string safeName, CancellationToken ct)
    {
        long startTimestamp = _timeProvider.GetTimestamp();
        try
        {
            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            await task.ExecuteAsync(scope.ServiceProvider, ct).ConfigureAwait(false);
            long elapsedMs = (long)_timeProvider.GetElapsedTime(startTimestamp).TotalMilliseconds;
            RefresherMessages.TickSucceeded(_log, safeName, elapsedMs);
            return null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex)
        {
            TimeSpan rawBackoff = task.ErrorBackoff ?? _opts.DefaultErrorBackoff;
            TimeSpan backoff = rawBackoff > TimeSpan.Zero ? rawBackoff : TimeSpan.Zero;
            RefresherMessages.TickFailed(_log, safeName, backoff, ex);

            if (backoff <= TimeSpan.Zero)
                return null;

            DateTimeOffset now = _timeProvider.GetUtcNow();
            return backoff >= DateTimeOffset.MaxValue - now
                ? DateTimeOffset.MaxValue
                : now + backoff;
        }
    }
}
