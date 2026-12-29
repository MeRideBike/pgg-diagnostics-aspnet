using Microsoft.Extensions.Logging;

namespace PGG.Diagnostics.AspNetCore.Threads;

internal static partial class ThreadWatchMessages
{
    [LoggerMessage(
        EventId = 2101,
        Level = LogLevel.Information,
        Message = "ThreadPool snapshot\n  workersUsed={WorkersUsed}\n  workersMax={WorkersMax}\n  workersAvail={WorkersAvail}\n  ioUsed={IoUsed}\n  ioMax={IoMax}\n  ioAvail={IoAvail}\n  tpThreads={ThreadPoolThreads}\n  procThreads={ProcessThreads}\n  pending={Pending}\n  completed={Completed}")]
    public static partial void PoolInfo(
        ILogger logger,
        int workersUsed,
        int workersMax,
        int workersAvail,
        int ioUsed,
        int ioMax,
        int ioAvail,
        int threadPoolThreads,
        int processThreads,
        long pending,
        long completed);

    [LoggerMessage(
        EventId = 2102,
        Level = LogLevel.Warning,
        Message = "ThreadPool pressure\n  reason=low_available_workers\n  workersAvail={WorkersAvail}\n  workersMax={WorkersMax}\n  pending={Pending}")]
    public static partial void PoolWarn(ILogger logger, int workersAvail, int workersMax, long pending);

    [LoggerMessage(
        EventId = 2103,
        Level = LogLevel.Critical,
        Message = "ThreadPool starvation\n  reason=no_available_workers\n  workersAvail=0\n  pending={Pending}")]
    public static partial void PoolCrit(ILogger logger, long pending);

    [LoggerMessage(
        EventId = 2104,
        Level = LogLevel.Error,
        Message = "ThreadWatchdog sample failed")]
    public static partial void SampleFailed(ILogger logger, Exception ex);
}
