using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PGG.Diagnostics.AspNetCore.Tasks;
using Xunit;

namespace PGG.Diagnostics.AspNetCore.Tests;

public sealed class UniversalRefresherTests
{
    private sealed class ScopedMarker
    {
        public Guid Id { get; } = Guid.NewGuid();
    }

    private sealed class InvalidIntervalTask : IRefreshTask
    {
        public string Name => "invalid";
        public TimeSpan Interval => TimeSpan.Zero;
        public Task ExecuteAsync(IServiceProvider scopedServices, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class ThrowingBackoffTask : IRefreshTask
    {
        private int _reads;
        public string Name => "throwing-backoff";
        public TimeSpan Interval => TimeSpan.FromMilliseconds(30);
        public TimeSpan? ErrorBackoff =>
            Interlocked.Increment(ref _reads) == 1 ? null : throw new InvalidOperationException("bad getter");
        public Task ExecuteAsync(IServiceProvider scopedServices, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("tick fail");
    }

    private sealed class DelegateRefreshTask(
        string name,
        TimeSpan interval,
        Func<IServiceProvider, CancellationToken, Task> body,
        TimeSpan? initialDelay = null,
        TimeSpan? errorBackoff = null) : IRefreshTask
    {
        public string Name { get; } = name;
        public TimeSpan Interval { get; } = interval;
        public TimeSpan? InitialDelay { get; } = initialDelay;
        public TimeSpan? ErrorBackoff { get; } = errorBackoff;
        public Task ExecuteAsync(IServiceProvider scopedServices, CancellationToken cancellationToken) =>
            body(scopedServices, cancellationToken);
    }

    [Fact]
    public void Constructor_ValidatesBounds_And_WarnsOnDuplicateNames()
    {
        using var sp = new ServiceCollection().BuildServiceProvider();
        var scopeFactory = sp.GetRequiredService<IServiceScopeFactory>();
        var log = new RecordingLogger<UniversalRefresher>();
        var opts = Options.Create(new UniversalRefresherOptions());

        Assert.Throws<ArgumentOutOfRangeException>(() => new UniversalRefresher(scopeFactory, log, [new InvalidIntervalTask()], opts));
        Assert.Throws<ArgumentOutOfRangeException>(() => new UniversalRefresher(scopeFactory, log, [new DelegateRefreshTask("huge", TimeSpan.FromDays(60), (_, _) => Task.CompletedTask)], opts));
        Assert.Throws<ArgumentOutOfRangeException>(() => new UniversalRefresher(scopeFactory, log, [new DelegateRefreshTask("neg-init", TimeSpan.FromSeconds(1), (_, _) => Task.CompletedTask, initialDelay: TimeSpan.FromSeconds(-1))], opts));
        Assert.Throws<ArgumentOutOfRangeException>(() => new UniversalRefresher(scopeFactory, log, [new DelegateRefreshTask("neg-back", TimeSpan.FromSeconds(1), (_, _) => Task.CompletedTask, errorBackoff: TimeSpan.FromSeconds(-1))], opts));
        Assert.Throws<ArgumentException>(() => new UniversalRefresher(scopeFactory, log, [new DelegateRefreshTask("  ", TimeSpan.FromSeconds(1), (_, _) => Task.CompletedTask)], opts));
        Assert.Throws<ArgumentNullException>(() => new UniversalRefresher(scopeFactory, log, [null!], opts));
        Assert.Throws<ArgumentOutOfRangeException>(() => new UniversalRefresher(scopeFactory, log, [], Options.Create(new UniversalRefresherOptions { DefaultErrorBackoff = TimeSpan.FromSeconds(-1) })));

        using var dup = new UniversalRefresher(
            scopeFactory,
            log,
            [
                new DelegateRefreshTask("same", TimeSpan.FromSeconds(1), (_, _) => Task.CompletedTask),
                new DelegateRefreshTask("same", TimeSpan.FromSeconds(1), (_, _) => Task.CompletedTask),
            ],
            opts);
        Assert.Contains(log.Entries, e => e.EventId.Id == 2306);
    }

    [Fact]
    public async Task ExecuteAsync_EmptyTaskList_And_MaxJitterDoesNotOverflow()
    {
        using var sp = new ServiceCollection().BuildServiceProvider();
        var log = new RecordingLogger<UniversalRefresher>();

        using var empty = new UniversalRefresher(sp.GetRequiredService<IServiceScopeFactory>(), log, [], Options.Create(new UniversalRefresherOptions()));
        await empty.StartAsync(CancellationToken.None);
        await empty.StopAsync(CancellationToken.None);

        // MaxStartupJitterMs == int.MaxValue must NOT overflow to int.MinValue.
        using var maxJitter = new UniversalRefresher(
            sp.GetRequiredService<IServiceScopeFactory>(),
            log,
            [new DelegateRefreshTask("max-jitter", TimeSpan.FromSeconds(10), (_, _) => Task.CompletedTask)],
            Options.Create(new UniversalRefresherOptions { MaxStartupJitterMs = int.MaxValue }));
        await maxJitter.StartAsync(CancellationToken.None);
        await Task.Delay(50);
        await maxJitter.StopAsync(CancellationToken.None);
        Assert.DoesNotContain(log.Entries, e => e.EventId.Id == 2305);
    }

    [Fact]
    public async Task ExecuteAsync_CreatesFreshScopePerTick_Logs2303_And_SkipsOverlap()
    {
        using var sp = new ServiceCollection().AddScoped<ScopedMarker>().BuildServiceProvider();
        var scopeIds = new ConcurrentBag<Guid>();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int runCount = 0;

        var task = new DelegateRefreshTask("overlap", TimeSpan.FromMilliseconds(40), async (services, _) =>
        {
            scopeIds.Add(services.GetRequiredService<ScopedMarker>().Id);
            int n = Interlocked.Increment(ref runCount);
            if (n == 1)
            {
                firstEntered.TrySetResult();
                await gate.Task;
            }
            else
            {
                secondDone.TrySetResult();
            }
        });

        var log = new RecordingLogger<UniversalRefresher>();
        using var refresher = new UniversalRefresher(
            sp.GetRequiredService<IServiceScopeFactory>(),
            log,
            [task],
            Options.Create(new UniversalRefresherOptions { MaxStartupJitterMs = 0 }));

        await refresher.StartAsync(CancellationToken.None);
        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await Task.Delay(130);
        gate.TrySetResult();
        await secondDone.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await Task.Delay(30);
        await refresher.StopAsync(CancellationToken.None);

        Assert.Contains(log.Entries, e => e.EventId.Id == 2302);
        Assert.Contains(log.Entries, e => e.EventId.Id == 2303);
        Assert.True(scopeIds.Count >= 2);
        Assert.Equal(scopeIds.Count, scopeIds.Distinct().Count());
    }

    [Fact]
    public async Task ExecuteAsync_BacksOffOnError_SaturatesMaxBackoff_And_IsolatesFaultingTask()
    {
        using var sp = new ServiceCollection().BuildServiceProvider();
        var log = new RecordingLogger<UniversalRefresher>();
        int runCount = 0;
        bool inFlightCompleted = false;
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var healthyRan = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var backoffTask = new DelegateRefreshTask(
            "backoff-test",
            TimeSpan.FromMilliseconds(40),
            async (_, _) =>
            {
                int n = Interlocked.Increment(ref runCount);
                if (n == 1)
                    throw new InvalidOperationException("transient");

                secondStarted.TrySetResult();
                await Task.Delay(120, CancellationToken.None);
                inFlightCompleted = true;
            },
            errorBackoff: TimeSpan.FromMilliseconds(120));

        var maxBackoffTask = new DelegateRefreshTask(
            "saturate-test",
            TimeSpan.FromMilliseconds(30),
            (_, _) => throw new InvalidOperationException("once-forever"),
            errorBackoff: TimeSpan.MaxValue);

        var healthyTask = new DelegateRefreshTask(
            "healthy",
            TimeSpan.FromMilliseconds(30),
            (_, _) =>
            {
                healthyRan.TrySetResult();
                return Task.CompletedTask;
            });

        using var refresher = new UniversalRefresher(
            sp.GetRequiredService<IServiceScopeFactory>(),
            log,
            [backoffTask, maxBackoffTask, new ThrowingBackoffTask(), healthyTask],
            Options.Create(new UniversalRefresherOptions { MaxStartupJitterMs = 0 }));

        await refresher.StartAsync(CancellationToken.None);
        await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await healthyRan.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await refresher.StopAsync(CancellationToken.None);

        Assert.True(inFlightCompleted);
        Assert.Contains(log.Entries, e => e.EventId.Id == 2304 && e.Message.Contains("backoff-test", StringComparison.Ordinal));
        Assert.Contains(log.Entries, e => e.EventId.Id == 2304 && e.Message.Contains("saturate-test", StringComparison.Ordinal));
        Assert.Contains(log.Entries, e => e.EventId.Id == 2305 && e.Message.Contains("throwing-backoff", StringComparison.Ordinal));
    }

    [Fact]
    public void AddRefreshTask_RegistersTaskAndHostedServiceIdempotently()
    {
        var services = new ServiceCollection();
        services.AddRefreshTask<InvalidIntervalTask>();
        services.AddRefreshTask<InvalidIntervalTask>();

        Assert.Single(services, d => d.ServiceType == typeof(IRefreshTask));
        Assert.Single(services, d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(UniversalRefresher));
    }
}
