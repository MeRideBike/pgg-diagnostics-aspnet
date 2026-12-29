using Microsoft.Extensions.Logging;

namespace PGG.Diagnostics.AspNetCore.Memory;

internal static partial class MemoryWatchMessages
{
    [LoggerMessage(
        EventId = 2201,
        EventName = "MemorySample",
        Level = LogLevel.Information,
        Message = "MemWatch rssMb={RssMb:F1} privMb={PrivMb:F1} heapMb={HeapMb:F1} threads={Threads} gc0={Gc0} gc1={Gc1} gc2={Gc2}")]
    public static partial void SampleInfo(
        ILogger logger,
        double rssMb,
        double privMb,
        double heapMb,
        int threads,
        int gc0,
        int gc1,
        int gc2);

    [LoggerMessage(
        EventId = 2202,
        EventName = "MemoryHighRss",
        Level = LogLevel.Warning,
        Message = "MemWatch high RSS rssMb={RssMb:F1} thresholdMb={ThresholdMb:F1} privMb={PrivMb:F1}")]
    public static partial void HighRssWarning(ILogger logger, double rssMb, double thresholdMb, double privMb);

    [LoggerMessage(
        EventId = 2203,
        EventName = "MemoryHighHeap",
        Level = LogLevel.Warning,
        Message = "MemWatch high managed heap heapMb={HeapMb:F1} thresholdMb={ThresholdMb:F1} gc2={Gc2}")]
    public static partial void HighHeapWarning(ILogger logger, double heapMb, double thresholdMb, int gc2);

    [LoggerMessage(
        EventId = 2204,
        EventName = "MemoryWatchdogSampleFailed",
        Level = LogLevel.Warning,
        Message = "MemWatch sample failed")]
    public static partial void SampleFailed(ILogger logger, Exception ex);
}
