using Microsoft.Extensions.Logging;

namespace PGG.Diagnostics.AspNetCore.Middleware;

internal static partial class RequestLogMessages
{
    [LoggerMessage(
        EventId = 1001,
        EventName = "RequestInfo",
        Level = LogLevel.Information,
        Message = "req {Method} {Path} durMs={ElapsedMs} status={Status} ip={Ip} user={User} ua={Ua}")]
    public static partial void RequestInfo(ILogger logger, string method, string path, double elapsedMs, int status, string ip, string user, string ua);

    [LoggerMessage(
        EventId = 1002,
        EventName = "RequestWarn",
        Level = LogLevel.Warning,
        Message = "req {Method} {Path} durMs={ElapsedMs} status={Status} ip={Ip} user={User} ua={Ua}")]
    public static partial void RequestWarn(ILogger logger, string method, string path, double elapsedMs, int status, string ip, string user, string ua);

    [LoggerMessage(
        EventId = 1003,
        EventName = "RequestError",
        Level = LogLevel.Error,
        Message = "req {Method} {Path} durMs={ElapsedMs} status={Status} ip={Ip} user={User} ua={Ua}")]
    public static partial void RequestError(ILogger logger, string method, string path, double elapsedMs, int status, string ip, string user, string ua, Exception ex);

    [LoggerMessage(
        EventId = 1011,
        EventName = "RequestInfoPretty",
        Level = LogLevel.Information,
        Message = "req {Method} {Path}\n  durMs: {ElapsedMs}\n  status: {Status}\n  ip: {Ip}\n  user: {User}\n  ua: {Ua}")]
    public static partial void RequestInfoPretty(ILogger logger, string method, string path, double elapsedMs, int status, string ip, string user, string ua);

    [LoggerMessage(
        EventId = 1012,
        EventName = "RequestWarnPretty",
        Level = LogLevel.Warning,
        Message = "req {Method} {Path}\n  durMs: {ElapsedMs}\n  status: {Status}\n  ip: {Ip}\n  user: {User}\n  ua: {Ua}")]
    public static partial void RequestWarnPretty(ILogger logger, string method, string path, double elapsedMs, int status, string ip, string user, string ua);

    [LoggerMessage(
        EventId = 1004,
        EventName = "RequestThreadPoolSnapshot",
        Level = LogLevel.Information,
        Message = "ThreadPool snapshot\n  workersUsed={WorkersUsed}/{WorkersMax} avail={WorkersAvail}\n  ioUsed={IoUsed}/{IoMax}\n  threads={ProcessThreads}\n  pending={Pending}")]
    public static partial void ThreadPoolInfo(
        ILogger logger,
        int workersUsed,
        int workersMax,
        int workersAvail,
        int ioUsed,
        int ioMax,
        int processThreads,
        long pending);

    [LoggerMessage(
        EventId = 1005,
        EventName = "RequestAborted",
        Level = LogLevel.Information,
        Message = "req {Method} {Path} durMs={ElapsedMs} status={Status} ip={Ip} user={User} ua={Ua} aborted=true")]
    public static partial void RequestAborted(ILogger logger, string method, string path, double elapsedMs, int status, string ip, string user, string ua);
}
