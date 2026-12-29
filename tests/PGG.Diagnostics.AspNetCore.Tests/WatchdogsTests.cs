using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PGG.Diagnostics.AspNetCore.Memory;
using PGG.Diagnostics.AspNetCore.Threads;
using Xunit;

namespace PGG.Diagnostics.AspNetCore.Tests;

public sealed class WatchdogsTests
{
    [Fact]
    public void ThreadStats_Capture_ReturnsPositiveBounds()
    {
        ThreadStats.Snapshot s = ThreadStats.Capture();
        Assert.True(s.WorkersMax > 0);
        Assert.True(s.IoMax > 0);
        Assert.True(s.ProcessThreads > 0);
        Assert.True(s.WorkersUsed >= 0);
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

        var low = new ThreadStats.Snapshot(95, 100, 5, 0, 100, 100, 10, 20, 4, 50);
        var zero = new ThreadStats.Snapshot(100, 100, 0, 0, 100, 100, 10, 20, 9, 50);
        var idleZero = new ThreadStats.Snapshot(100, 100, 0, 0, 100, 100, 10, 20, 0, 50);

        wd.EvaluateSample(in idleZero); // pending==0 -> no warn/crit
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
        var zeroMax = new ThreadStats.Snapshot(0, 0, 0, 0, 0, 0, 0, 1, 1, 0);
        wd.EvaluateSample(in zeroMax);

        Assert.Contains(log.Entries, e => e.EventId.Id == 2103);
        Assert.DoesNotContain(log.Entries, e => e.EventId.Id == 2101);
    }

    [Fact]
    public async Task ThreadWatchdog_RunsOnDedicatedThread_LogsFailures_And_StopsCleanly()
    {
        var log = new RecordingLogger<ThreadWatchdog>();
        var ranOnDedicated = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;

        var opts = Options.Create(new ThreadWatchOptions { PeriodMs = 100, InfoEveryNSamples = 1 });
        var wd = new ThreadWatchdog(log, opts, () =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                ranOnDedicated.TrySetResult(!Thread.CurrentThread.IsThreadPoolThread && Thread.CurrentThread.Name == "PGG.ThreadWatchdog");
                throw new InvalidOperationException("transient sample failure");
            }
            return new ThreadStats.Snapshot(1, 10, 9, 0, 10, 10, 2, 5, 0, 1);
        });

        await wd.StartAsync(CancellationToken.None);
        await wd.StartAsync(CancellationToken.None); // idempotent double start
        Assert.True(await ranOnDedicated.Task.WaitAsync(TimeSpan.FromSeconds(3)));

        await Task.Delay(180);
        await wd.StopAsync(CancellationToken.None);
        wd.Dispose();

        Assert.Contains(log.Entries, e => e.EventId.Id == 2104);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => wd.StartAsync(CancellationToken.None));
    }

    [Fact]
    public void MemoryWatchdog_EmitsInfo_And_ThresholdWarningsOnlyWhenExceeded()
    {
        var log = new RecordingLogger<MemoryWatchdog>();
        var opts = Options.Create(new MemoryWatchOptions { WarnRssMb = 100, WarnHeapMb = 50 });
        using var wd = new MemoryWatchdog(log, opts, () => default);

        var ok = new MemoryWatchdog.MemorySnapshot(80, 90, 30, 12, 5, 2, 1);
        wd.EvaluateSample(in ok);
        Assert.Single(log.Entries, e => e.EventId.Id == 2201);
        Assert.DoesNotContain(log.Entries, e => e.EventId.Id is 2202 or 2203);

        var high = new MemoryWatchdog.MemorySnapshot(150, 180, 60, 12, 6, 3, 2);
        wd.EvaluateSample(in high);
        Assert.Contains(log.Entries, e => e.EventId.Id == 2202);
        Assert.Contains(log.Entries, e => e.EventId.Id == 2203);
    }

    [Fact]
    public async Task MemoryWatchdog_HandlesFailure_And_CancelsCleanly()
    {
        var log = new RecordingLogger<MemoryWatchdog>();
        int calls = 0;
        using var wd = new MemoryWatchdog(
            log,
            Options.Create(new MemoryWatchOptions { PeriodMs = 100 }),
            () =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                    throw new InvalidOperationException("mem fail");
                return new MemoryWatchdog.MemorySnapshot(10, 10, 5, 2, 0, 0, 0);
            });

        using var cts = new CancellationTokenSource();
        await wd.StartAsync(cts.Token);
        await Task.Delay(250);
        await wd.StopAsync(CancellationToken.None);

        Assert.Contains(log.Entries, e => e.EventId.Id == 2204);
        Assert.Contains(log.Entries, e => e.EventId.Id == 2201);
    }
}
