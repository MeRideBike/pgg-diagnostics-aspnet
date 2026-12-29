using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace PGG.Diagnostics.AspNetCore.Tasks;

internal static partial class RefresherMessages
{
    [LoggerMessage(EventId = 2301, Level = LogLevel.Information, Message = "Refresher task {TaskName} starting with interval {Interval} and initialDelay {InitialDelay}")]
    public static partial void TaskStarting(ILogger logger, string taskName, TimeSpan interval, TimeSpan initialDelay);

    [LoggerMessage(EventId = 2302, Level = LogLevel.Warning, Message = "Refresher task {TaskName} skipped tick (previous run still in progress)")]
    public static partial void TickSkipped(ILogger logger, string taskName);

    [LoggerMessage(EventId = 2303, Level = LogLevel.Debug, Message = "Refresher task {TaskName} executed in {ElapsedMs}ms")]
    public static partial void TickSucceeded(ILogger logger, string taskName, long elapsedMs);

    [LoggerMessage(EventId = 2304, Level = LogLevel.Error, Message = "Refresher task {TaskName} failed; backing off for {Backoff}")]
    public static partial void TickFailed(ILogger logger, string taskName, TimeSpan backoff, Exception ex);
}

/// <summary>
/// Hosted service that runs each registered <see cref="IRefreshTask"/> on its own <see cref="PeriodicTimer"/>
/// loop with startup jitter, non-overlapping tick skipping, per-tick <see cref="AsyncServiceScope"/> isolation,
/// error backoff, and graceful shutdown that awaits in-flight runs.
/// </summary>
public sealed class UniversalRefresher : BackgroundService
{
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

        foreach (IRefreshTask task in _tasks)
        {
            ArgumentNullException.ThrowIfNull(task);
            if (task.Interval <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(tasks), task.Interval, $"Refresh task '{task.Name}' must have a positive Interval.");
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
        int maxJitter = Math.Max(0, _opts.MaxStartupJitterMs);
        TimeSpan jitter = maxJitter > 0 ? TimeSpan.FromMilliseconds(Random.Shared.Next(0, maxJitter + 1)) : TimeSpan.Zero;
        TimeSpan initialDelay = (task.InitialDelay ?? TimeSpan.Zero) + jitter;

        RefresherMessages.TaskStarting(_log, task.Name, task.Interval, initialDelay);

        Task<DateTimeOffset?>? inFlight = null;
        DateTimeOffset backoffUntil = DateTimeOffset.MinValue;

        try
        {
            if (initialDelay > TimeSpan.Zero)
                await Task.Delay(initialDelay, _timeProvider, ct).ConfigureAwait(false);

            using var timer = new PeriodicTimer(task.Interval, _timeProvider);
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (inFlight is not null)
                {
                    if (!inFlight.IsCompleted)
                    {
                        RefresherMessages.TickSkipped(_log, task.Name);
                        continue;
                    }

                    DateTimeOffset? maybeBackoff = await inFlight.ConfigureAwait(false);
                    if (maybeBackoff.HasValue)
                        backoffUntil = maybeBackoff.Value;
                    inFlight = null;
                }

                if (_timeProvider.GetUtcNow() < backoffUntil)
                    continue;

                inFlight = ExecuteOnceAsync(task, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Normal graceful shutdown.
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
            }
        }
    }

    private async Task<DateTimeOffset?> ExecuteOnceAsync(IRefreshTask task, CancellationToken ct)
    {
        long startTimestamp = Stopwatch.GetTimestamp();
        try
        {
            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            await task.ExecuteAsync(scope.ServiceProvider, ct).ConfigureAwait(false);
            long elapsedMs = (long)Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;
            RefresherMessages.TickSucceeded(_log, task.Name, elapsedMs);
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
            RefresherMessages.TickFailed(_log, task.Name, backoff, ex);
            return backoff > TimeSpan.Zero ? _timeProvider.GetUtcNow() + backoff : null;
        }
    }
}
