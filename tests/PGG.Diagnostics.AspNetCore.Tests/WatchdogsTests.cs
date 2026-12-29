using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PGG.Diagnostics.AspNetCore.Memory;
using PGG.Diagnostics.AspNetCore.Threads;
using Xunit;

namespace PGG.Diagnostics.AspNetCore.Tests;

public sealed class WatchdogsTests
{
    private sealed class MutableTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        private DateTimeOffset _utcNow = utcNow;
        private long _ticks = 100_000_000;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Volatile.Read(ref _ticks);
        public override DateTimeOffset GetUtcNow() => _utcNow;
        public void Advance(TimeSpan delta)
        {
            _utcNow += delta;
            Interlocked.Add(ref _ticks, delta.Ticks);
        }
    }

    [Fact]
    public void ThreadStats_Capture_ReturnsPositiveBounds()
    {
        ThreadStats.Snapshot s = ThreadStats.Capture();
        Assert.True(s.WorkersMax > 0);
        Assert.True(s.WorkersMin > 0);
        Assert.True(s.IoMax > 0);
        Assert.True(s.IoMin > 0);
        Assert.True(s.ProcessThreads > 0);
        Assert.True(s.WorkersUsed >= 0);
        Assert.True(s.IoUsed >= 0);
    }

    [Fact]
    public void ThreadWatchdog_Hysteresis_WarnsCritsAndResetsWithoutSpam()
    {
        var log = new RecordingLogger<ThreadWatchdog>();
        var opts = Options.Create(new ThreadWatchOptions
        {
            WarnAvailPercent = 10,
            WarnConsecutive = 2,
            CritConsecutive = 3,
            InfoEveryNSamples = 2,
        });
        using var wd = new ThreadWatchdog(log, opts, ThreadStats.Capture);

        var low = new ThreadStats.Snapshot(95, 100, 5, 8, 0, 100, 100, 8, 10, 20, 4, 50);
        var zero = new ThreadStats.Snapshot(100, 100, 0, 8, 0, 100, 100, 8, 10, 20, 9, 50);
        var idleZero = new ThreadStats.Snapshot(100, 100, 0, 8, 0, 100, 100, 8, 10, 20, 0, 50);

        wd.EvaluateSample(in idleZero); // pending==0 -> no warn/crit, resets streak
        Assert.Empty(log.Entries);

        wd.EvaluateSample(in low); // sample #2 -> info(2101), lowStreak=1
        Assert.Contains(log.Entries, e => e.EventId.Id == 2101);
        Assert.DoesNotContain(log.Entries, e => e.EventId.Id == 2102);

        wd.EvaluateSample(in low); // lowStreak=2 -> warn(2102) + reset
        Assert.Equal(1, log.Entries.Count(e => e.EventId.Id == 2102));

        wd.EvaluateSample(in zero); // zeroStreak=1
        wd.EvaluateSample(in zero); // zeroStreak=2 (also warn!)
        wd.EvaluateSample(in zero); // zeroStreak=3 -> crit(2103)
        Assert.Equal(1, log.Entries.Count(e => e.EventId.Id == 2103));
        Assert.Equal(2, log.Entries.Count(e => e.EventId.Id == 2102));
    }

    [Fact]
    public void ThreadWatchdog_DetectsRealisticWorkersMinInjectionPressure_And_ZeroPercentExact()
    {
        var log = new RecordingLogger<ThreadWatchdog>();
        var opts = Options.Create(new ThreadWatchOptions
        {
            WarnAvailPercent = 0,
            WarnConsecutive = 2,
            CritConsecutive = 2,
            InfoEveryNSamples = 0,
        });
        using var wd = new ThreadWatchdog(log, opts, ThreadStats.Capture);

        // 1/200 = 0.5% > 0% -> MUST NOT false-positive on WarnAvailPercent = 0 when below WorkersMin.
        var halfPercent = new ThreadStats.Snapshot(199, 200, 1, 500, 0, 100, 100, 8, 200, 220, 5, 100);
        wd.EvaluateSample(in halfPercent);
        wd.EvaluateSample(in halfPercent);
        Assert.Empty(log.Entries);

        // Default 64-bit .NET: WorkersMax = 32767, WorkersMin = 8, all 8 busy, Completed stalled, backlog growing/oscillating!
        var throttled1 = new ThreadStats.Snapshot(8, 32767, 32759, 8, 0, 1000, 1000, 8, 8, 40, 25, 100);
        var throttled2 = new ThreadStats.Snapshot(8, 32767, 32759, 8, 0, 1000, 1000, 8, 8, 40, 40, 100);
        var throttled3 = new ThreadStats.Snapshot(8, 32767, 32759, 8, 0, 1000, 1000, 8, 8, 40, 39, 100); // minor 1-item dip while stalled
        wd.EvaluateSample(in throttled1);
        wd.EvaluateSample(in throttled2);
        wd.EvaluateSample(in throttled3);

        Assert.Contains(log.Entries, e => e.EventId.Id == 2102 && e.Message.Contains("injection_throttling_pressure", StringComparison.Ordinal));
        Assert.Contains(log.Entries, e => e.EventId.Id == 2103 && e.Message.Contains("sustained_saturation_backlog", StringComparison.Ordinal));

        // Draining backlog with rising Completed resets streaks cleanly.
        var draining = new ThreadStats.Snapshot(8, 32767, 32759, 8, 0, 1000, 1000, 8, 8, 40, 2, 500);
        wd.EvaluateSample(in draining);
        Assert.Equal(1, log.Entries.Count(e => e.EventId.Id == 2102));

        // Healthy steady Pending=1 burst and healthy hill-climbing expansion MUST NOT false-positive Critical 2103.
        var healthyLog = new RecordingLogger<ThreadWatchdog>();
        using var healthyWd = new ThreadWatchdog(healthyLog, opts, ThreadStats.Capture);
        for (int i = 0; i < 6; i++)
        {
            var steady = new ThreadStats.Snapshot(8, 32767, 32759, 8, 0, 1000, 1000, 8, 8, 40, 1, 100 + (i * 500));
            healthyWd.EvaluateSample(in steady);
        }
        Assert.Empty(healthyLog.Entries);

        var expand1 = new ThreadStats.Snapshot(8, 32767, 32759, 8, 0, 1000, 1000, 8, 8, 40, 20, 4000);
        var expand2 = new ThreadStats.Snapshot(12, 32767, 32755, 8, 0, 1000, 1000, 8, 12, 44, 20, 4500);
        var expand3 = new ThreadStats.Snapshot(16, 32767, 32751, 8, 0, 1000, 1000, 8, 16, 48, 20, 5200);
        healthyWd.EvaluateSample(in expand1);
        healthyWd.EvaluateSample(in expand2);
        healthyWd.EvaluateSample(in expand3);
        Assert.DoesNotContain(healthyLog.Entries, e => e.EventId.Id == 2103);
    }

    [Fact]
    public void ThreadWatchdog_ClampsInvalidOptions_And_HandlesZeroWorkersMax()
    {
        var log = new RecordingLogger<ThreadWatchdog>();
        var opts = Options.Create(new ThreadWatchOptions
        {
            WarnAvailPercent = 500,
            WarnConsecutive = 0,
            CritConsecutive = -5,
            InfoEveryNSamples = -1,
        });
        using var wd = new ThreadWatchdog(log, opts, ThreadStats.Capture);
        var zeroMax = new ThreadStats.Snapshot(0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 0);
        wd.EvaluateSample(in zeroMax);

        Assert.Contains(log.Entries, e => e.EventId.Id == 2103);
        Assert.DoesNotContain(log.Entries, e => e.EventId.Id == 2101);
    }

    [Fact]
    public async Task ThreadWatchdog_RunsOnDedicatedThread_RestartResets_And_DoubleDisposeSafe()
    {
        var log = new RecordingLogger<ThreadWatchdog>();
        var ranOnDedicated = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;

        var opts = Options.Create(new ThreadWatchOptions { PeriodMs = 100, InfoEveryNSamples = 2 });
        var restarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var wd = new ThreadWatchdog(log, opts, () =>
        {
            int n = Interlocked.Increment(ref calls);
            if (n == 1)
            {
                ranOnDedicated.TrySetResult(!Thread.CurrentThread.IsThreadPoolThread && Thread.CurrentThread.Name == "PGG.ThreadWatchdog");
                throw new InvalidOperationException("transient sample failure");
            }
            if (n >= 3)
                restarted.TrySetResult();
            return new ThreadStats.Snapshot(1, 10, 9, 4, 0, 10, 10, 4, 2, 5, 0, 1);
        });

        await wd.StartAsync(CancellationToken.None);
        await wd.StartAsync(CancellationToken.None); // idempotent double start
        Assert.True(await ranOnDedicated.Task.WaitAsync(TimeSpan.FromSeconds(3)));

        await Task.Delay(160);
        await wd.StopAsync(CancellationToken.None);
        await wd.StopAsync(CancellationToken.None); // idempotent double stop

        int infoBeforeRestart = log.Entries.Count(e => e.EventId.Id == 2101);
        // Restart runs with a fresh WatchState and emits a fresh info sample on sample #2.
        await wd.StartAsync(CancellationToken.None);
        await restarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await Task.Delay(160);
        wd.Dispose();
        wd.Dispose(); // idempotent double dispose

        Assert.Contains(log.Entries, e => e.EventId.Id == 2104);
        Assert.True(log.Entries.Count(e => e.EventId.Id == 2101) >= infoBeforeRestart);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => wd.StartAsync(CancellationToken.None));
    }

    [Fact]
    public void MemoryWatchdog_ValidatesThresholds_And_CooldownRateLimitsIndependently()
    {
        var log = new RecordingLogger<MemoryWatchdog>();
        Assert.Throws<ArgumentOutOfRangeException>(() => new MemoryWatchdog(log, Options.Create(new MemoryWatchOptions { WarnRssMb = double.NaN }), () => default));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MemoryWatchdog(log, Options.Create(new MemoryWatchOptions { WarnRssMb = double.PositiveInfinity }), () => default));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MemoryWatchdog(log, Options.Create(new MemoryWatchOptions { WarnHeapMb = -1 }), () => default));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MemoryWatchdog(log, Options.Create(new MemoryWatchOptions { WarnCooldown = TimeSpan.FromSeconds(-1) }), () => default));

        var tp = new MutableTimeProvider(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
        var opts = Options.Create(new MemoryWatchOptions { WarnRssMb = 100, WarnHeapMb = 50, WarnCooldown = TimeSpan.FromMinutes(1) });
        using var wd = new MemoryWatchdog(log, opts, () => default, tp);

        // Exact >= boundary triggers.
        var exact = new MemoryWatchdog.MemorySnapshot(100, 120, 50, 12, 5, 2, 1);
        wd.EvaluateSample(in exact);
        Assert.Equal(1, log.Entries.Count(e => e.EventId.Id == 2202));
        Assert.Equal(1, log.Entries.Count(e => e.EventId.Id == 2203));

        // Within cooldown -> suppressed.
        tp.Advance(TimeSpan.FromSeconds(30));
        wd.EvaluateSample(in exact);
        Assert.Equal(1, log.Entries.Count(e => e.EventId.Id == 2202));
        Assert.Equal(1, log.Entries.Count(e => e.EventId.Id == 2203));

        // After cooldown -> emits again.
        tp.Advance(TimeSpan.FromSeconds(35));
        wd.EvaluateSample(in exact);
        Assert.Equal(2, log.Entries.Count(e => e.EventId.Id == 2202));
        Assert.Equal(2, log.Entries.Count(e => e.EventId.Id == 2203));
    }

    [Fact]
    public async Task MemoryWatchdog_SkipsCaptureWhenInactive_And_HandlesLiveCaptureAndFailure()
    {
        int calls = 0;
        var silentLog = new RecordingLogger<MemoryWatchdog> { MinimumLevel = LogLevel.Error };
        using var inactive = new MemoryWatchdog(silentLog, Options.Create(new MemoryWatchOptions { PeriodMs = 100 }), () =>
        {
            Interlocked.Increment(ref calls);
            return default;
        });
        await inactive.StartAsync(CancellationToken.None);
        await Task.Delay(150);
        await inactive.StopAsync(CancellationToken.None);
        Assert.Equal(0, calls);

        // Live CaptureLive() path + pre-canceled token.
        var liveLog = new RecordingLogger<MemoryWatchdog>();
        using var live = new MemoryWatchdog(liveLog, Options.Create(new MemoryWatchOptions { PeriodMs = 100 }));
        await live.StartAsync(CancellationToken.None);
        await Task.Delay(100);
        await live.StopAsync(CancellationToken.None);
        Assert.Contains(liveLog.Entries, e => e.EventId.Id == 2201);

        var failLog = new RecordingLogger<MemoryWatchdog>();
        int failCalls = 0;
        using var failing = new MemoryWatchdog(failLog, Options.Create(new MemoryWatchOptions { PeriodMs = 100 }), () =>
        {
            if (Interlocked.Increment(ref failCalls) == 1)
                throw new InvalidOperationException("mem fail");
            return new MemoryWatchdog.MemorySnapshot(10, 10, 5, 2, 0, 0, 0);
        });
        await failing.StartAsync(CancellationToken.None);
        await Task.Delay(250);
        await failing.StopAsync(CancellationToken.None);
        Assert.Contains(failLog.Entries, e => e.EventId.Id == 2204);
        Assert.Contains(failLog.Entries, e => e.EventId.Id == 2201);
    }
}
