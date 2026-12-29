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

    private sealed class DelegateRefreshTask(
        string name,
        TimeSpan interval,
        Func<IServiceProvider, CancellationToken, Task> body,
        TimeSpan? errorBackoff = null) : IRefreshTask
    {
        public string Name { get; } = name;
        public TimeSpan Interval { get; } = interval;
        public TimeSpan? ErrorBackoff { get; } = errorBackoff;
        public Task ExecuteAsync(IServiceProvider scopedServices, CancellationToken cancellationToken) =>
            body(scopedServices, cancellationToken);
    }

    [Fact]
    public void Constructor_RejectsNonPositiveInterval()
    {
        var services = new ServiceCollection().BuildServiceProvider();
        var log = new RecordingLogger<UniversalRefresher>();
        var opts = Options.Create(new UniversalRefresherOptions());

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new UniversalRefresher(services.GetRequiredService<IServiceScopeFactory>(), log, [new InvalidIntervalTask()], opts));
    }

    [Fact]
    public async Task ExecuteAsync_CreatesFreshScopePerTick_And_SkipsOverlap()
    {
        using var sp = new ServiceCollection().AddScoped<ScopedMarker>().BuildServiceProvider();
        var scopeIds = new ConcurrentBag<Guid>();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int runCount = 0;

        var task = new DelegateRefreshTask("overlap", TimeSpan.FromMilliseconds(40), async (services, _) =>
        {
            scopeIds.Add(services.GetRequiredService<ScopedMarker>().Id);
            if (Interlocked.Increment(ref runCount) == 1)
            {
                firstEntered.TrySetResult();
                await gate.Task;
            }
        });

        var log = new RecordingLogger<UniversalRefresher>();
        using var refresher = new UniversalRefresher(
            sp.GetRequiredService<IServiceScopeFactory>(),
            log,
            [task],
            Options.Create(new UniversalRefresherOptions { MaxStartupJitterMs = 0 }));

        using var cts = new CancellationTokenSource();
        await refresher.StartAsync(cts.Token);
        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await Task.Delay(120); // Allow overlapping tick(s) to skip
        gate.TrySetResult();
        await Task.Delay(120); // Allow a second distinct scoped run
        await refresher.StopAsync(CancellationToken.None);

        Assert.Contains(log.Entries, e => e.EventId.Id == 2302);
        Assert.True(scopeIds.Count >= 2);
        Assert.Equal(scopeIds.Count, scopeIds.Distinct().Count());
    }

    [Fact]
    public async Task ExecuteAsync_BacksOffOnError_And_AwaitsInFlightOnShutdown()
    {
        using var sp = new ServiceCollection().BuildServiceProvider();
        var log = new RecordingLogger<UniversalRefresher>();
        int runCount = 0;
        bool inFlightCompleted = false;
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var task = new DelegateRefreshTask(
            "backoff-test",
            TimeSpan.FromMilliseconds(40),
            async (_, _) =>
            {
                int n = Interlocked.Increment(ref runCount);
                if (n == 1)
                    throw new InvalidOperationException("transient");

                secondStarted.TrySetResult();
                await Task.Delay(150, CancellationToken.None);
                inFlightCompleted = true;
            },
            errorBackoff: TimeSpan.FromMilliseconds(160));

        using var refresher = new UniversalRefresher(
            sp.GetRequiredService<IServiceScopeFactory>(),
            log,
            [task],
            Options.Create(new UniversalRefresherOptions { MaxStartupJitterMs = 0 }));

        await refresher.StartAsync(CancellationToken.None);
        await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await refresher.StopAsync(CancellationToken.None);

        Assert.True(inFlightCompleted);
        Assert.Contains(log.Entries, e => e.EventId.Id == 2304);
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
