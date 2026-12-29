using System.Text.Json.Serialization;
using PGG.Diagnostics.AspNetCore;
using PGG.Diagnostics.AspNetCore.Logging;
using PGG.Diagnostics.AspNetCore.Tasks;
using PGG.Diagnostics.AspNetCore.Threads;

namespace PGG.Diagnostics.AspNetCore.Demo;

internal sealed record DemoPayload(string Service, int ActiveWorkers, string? Note = null);

[JsonSourceGenerationOptions(WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(DemoPayload))]
internal sealed partial class DemoJsonContext : JsonSerializerContext;

internal sealed class SmokeTelemetryCounter : ILoggerProvider
{
    private int _threadWatchSamples;
    private int _memoryWatchSamples;
    private int _requestErrors;
    private int _heartbeatTicks;

    public int ThreadWatchSamples => Volatile.Read(ref _threadWatchSamples);
    public int MemoryWatchSamples => Volatile.Read(ref _memoryWatchSamples);
    public int RequestErrors => Volatile.Read(ref _requestErrors);
    public int HeartbeatTicks => Volatile.Read(ref _heartbeatTicks);

    public bool AllObserved =>
        ThreadWatchSamples >= 1 &&
        MemoryWatchSamples >= 1 &&
        RequestErrors >= 1 &&
        HeartbeatTicks >= 1;

    public void RecordHeartbeat() => Interlocked.Increment(ref _heartbeatTicks);

    public ILogger CreateLogger(string categoryName) => new CounterLogger(this);

    public void Dispose()
    {
    }

    private sealed class CounterLogger(SmokeTelemetryCounter owner) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            switch (eventId.Id)
            {
                case 1003:
                    Interlocked.Increment(ref owner._requestErrors);
                    break;
                case 2101:
                    Interlocked.Increment(ref owner._threadWatchSamples);
                    break;
                case 2201:
                    Interlocked.Increment(ref owner._memoryWatchSamples);
                    break;
            }
        }
    }
}

internal sealed class HeartbeatRefreshTask(SmokeTelemetryCounter? counter = null) : IRefreshTask
{
    public string Name => "demo-heartbeat";
    public TimeSpan Interval => TimeSpan.FromMilliseconds(250);

    public Task ExecuteAsync(IServiceProvider scopedServices, CancellationToken cancellationToken)
    {
        counter?.RecordHeartbeat();
        var logger = scopedServices.GetRequiredService<ILogger<HeartbeatRefreshTask>>();
        var snap = ThreadStats.Capture();
        logger.LogObject(
            LogLevel.Information,
            "Demo heartbeat snapshot",
            new DemoPayload("pgg-diagnostics-demo", snap.WorkersUsed),
            DemoJsonContext.Default.DemoPayload);
        return Task.CompletedTask;
    }
}

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        bool smokeTest = args.Contains("--smoke-test", StringComparer.OrdinalIgnoreCase);
        string[] hostArgs = smokeTest
            ? args.Where(a => !string.Equals(a, "--smoke-test", StringComparison.OrdinalIgnoreCase)).ToArray()
            : args;

        SmokeTelemetryCounter? smokeCounter = smokeTest ? new SmokeTelemetryCounter() : null;

        var builder = WebApplication.CreateBuilder(hostArgs);
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Information);
        builder.Logging.AddPggSpacerConsole(opts =>
        {
            opts.TailSegments = 1;
            opts.AddBlankSpacerLine = true;
            opts.IncludeScopes = true;
            opts.AutoMultilineKeyValues = true;
            opts.UseUtcTimestamp = true;
        });

        if (smokeCounter is not null)
        {
            builder.Logging.AddProvider(smokeCounter);
            builder.Services.AddSingleton(smokeCounter);
        }

        builder.Services.AddPggRequestLogging(opts =>
        {
            opts.SlowRequestMs = 50;
            opts.SampleEveryN = 2;
            opts.LogThreadPoolSnapshot = true;
            opts.TrustForwardedHeaders = false;
            opts.PrettyRequests = false;
        });
        builder.Services.AddThreadWatchdog(opts =>
        {
            opts.PeriodMs = smokeTest ? 150 : 2_000;
            opts.InfoEveryNSamples = smokeTest ? 1 : 15;
        });
        builder.Services.AddMemoryWatchdog(opts =>
        {
            opts.PeriodMs = smokeTest ? 200 : 30_000;
            opts.WarnRssMb = 0;
        });
        builder.Services.AddUniversalRefresher(opts => opts.MaxStartupJitterMs = smokeTest ? 25 : 500);
        builder.Services.AddRefreshTask<HeartbeatRefreshTask>();

        if (smokeTest)
            builder.WebHost.UseUrls("http://127.0.0.1:0");

        var app = builder.Build();
        app.UsePggRequestLogging();

        app.MapGet("/healthz", () => Results.Ok(new { status = "ok" }));
        app.MapGet("/ok", () => Results.Ok(new { message = "Hello from PGG.Diagnostics.AspNetCore!" }));
        app.MapGet("/slow", async (CancellationToken ct) =>
        {
            await Task.Delay(80, ct).ConfigureAwait(false);
            return Results.Ok(new { message = "Simulated slow response" });
        });
        app.MapGet("/boom", () => Results.Problem("Simulated error", statusCode: StatusCodes.Status500InternalServerError));
        app.MapGet("/throw", (Func<IResult>)(() => throw new InvalidOperationException("Simulated unhandled exception")));

        if (!smokeTest)
        {
            await app.RunAsync().ConfigureAwait(false);
            return 0;
        }

        await app.StartAsync().ConfigureAwait(false);
        try
        {
            string baseAddress = app.Urls.First();
            using var http = new HttpClient
            {
                BaseAddress = new Uri(baseAddress),
                Timeout = TimeSpan.FromSeconds(10),
            };

            using var okResp = await http.GetAsync(new Uri("/ok", UriKind.Relative)).ConfigureAwait(false);
            okResp.EnsureSuccessStatusCode();

            using var healthResp = await http.GetAsync(new Uri("/healthz", UriKind.Relative)).ConfigureAwait(false);
            healthResp.EnsureSuccessStatusCode();

            using var slowResp = await http.GetAsync(new Uri("/slow", UriKind.Relative)).ConfigureAwait(false);
            slowResp.EnsureSuccessStatusCode();

            using var boomResp = await http.GetAsync(new Uri("/boom", UriKind.Relative)).ConfigureAwait(false);
            if (boomResp.StatusCode != System.Net.HttpStatusCode.InternalServerError)
                throw new InvalidOperationException($"Expected 500 from /boom, got {(int)boomResp.StatusCode}");

            using var throwResp = await http.GetAsync(new Uri("/throw", UriKind.Relative)).ConfigureAwait(false);
            if (throwResp.StatusCode != System.Net.HttpStatusCode.InternalServerError)
                throw new InvalidOperationException($"Expected 500 from /throw, got {(int)throwResp.StatusCode}");

            DateTimeOffset deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(5);
            while (!smokeCounter!.AllObserved && DateTimeOffset.UtcNow < deadline)
                await Task.Delay(50).ConfigureAwait(false);

            if (!smokeCounter.AllObserved)
            {
                throw new TimeoutException(
                    $"Smoke test telemetry incomplete: threadWatch={smokeCounter.ThreadWatchSamples}, " +
                    $"memoryWatch={smokeCounter.MemoryWatchSamples}, requestErrors={smokeCounter.RequestErrors}, " +
                    $"heartbeats={smokeCounter.HeartbeatTicks}.");
            }
        }
        finally
        {
            await app.StopAsync().ConfigureAwait(false);
        }

        Console.WriteLine("PGG.Diagnostics.AspNetCore smoke test passed.");
        return 0;
    }
}
