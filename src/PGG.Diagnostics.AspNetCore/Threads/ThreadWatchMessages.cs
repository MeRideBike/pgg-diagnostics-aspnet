using Microsoft.Extensions.Logging;

namespace PGG.Diagnostics.AspNetCore.Threads;

internal static partial class ThreadWatchMessages
{
    [LoggerMessage(
        EventId = 2101,
        EventName = "ThreadPoolSnapshot",
        Level = LogLevel.Information,
        Message = "ThreadPool snapshot\n  workersUsed={WorkersUsed}\n  workersMin={WorkersMin}\n  workersMax={WorkersMax}\n  workersAvail={WorkersAvail}\n  ioUsed={IoUsed}\n  ioMin={IoMin}\n  ioMax={IoMax}\n  ioAvail={IoAvail}\n  tpThreads={ThreadPoolThreads}\n  procThreads={ProcessThreads}\n  pending={Pending}\n  completed={Completed}")]
    public static partial void PoolInfo(
        ILogger logger,
        int workersUsed,
        int workersMin,
        int workersMax,
        int workersAvail,
        int ioUsed,
        int ioMin,
        int ioMax,
        int ioAvail,
        int threadPoolThreads,
        int processThreads,
        long pending,
        long completed);

    [LoggerMessage(
        EventId = 2102,
        EventName = "ThreadPoolPressure",
        Level = LogLevel.Warning,
        Message = "ThreadPool pressure\n  reason={Reason}\n  workersUsed={WorkersUsed}\n  workersMin={WorkersMin}\n  workersAvail={WorkersAvail}\n  workersMax={WorkersMax}\n  tpThreads={ThreadPoolThreads}\n  pending={Pending}")]
    public static partial void PoolWarn(
        ILogger logger,
        string reason,
        int workersUsed,
        int workersMin,
        int workersAvail,
        int workersMax,
        int threadPoolThreads,
        long pending);

    [LoggerMessage(
        EventId = 2103,
        EventName = "ThreadPoolStarvation",
        Level = LogLevel.Critical,
        Message = "ThreadPool starvation\n  reason={Reason}\n  workersUsed={WorkersUsed}\n  workersAvail={WorkersAvail}\n  tpThreads={ThreadPoolThreads}\n  pending={Pending}")]
    public static partial void PoolCrit(
        ILogger logger,
        string reason,
        int workersUsed,
        int workersAvail,
        int threadPoolThreads,
        long pending);

    [LoggerMessage(
        EventId = 2104,
        EventName = "ThreadWatchdogSampleFailed",
        Level = LogLevel.Error,
        Message = "ThreadWatchdog sample failed")]
    public static partial void SampleFailed(ILogger logger, Exception ex);

    [LoggerMessage(
        EventId = 2105,
        EventName = "ThreadWatchdogJoinTimeout",
        Level = LogLevel.Warning,
        Message = "ThreadWatchdog background thread did not exit within {TimeoutMs}ms during shutdown")]
    public static partial void JoinTimeout(ILogger logger, int timeoutMs);
}
