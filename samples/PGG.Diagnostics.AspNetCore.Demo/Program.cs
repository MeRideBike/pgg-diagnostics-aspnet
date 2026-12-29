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

internal sealed class HeartbeatRefreshTask : IRefreshTask
{
    public string Name => "demo-heartbeat";
    public TimeSpan Interval => TimeSpan.FromMilliseconds(250);

    public Task ExecuteAsync(IServiceProvider scopedServices, CancellationToken cancellationToken)
    {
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

        var builder = WebApplication.CreateBuilder(args);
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
            opts.PeriodMs = smokeTest ? 200 : 2_000;
            opts.InfoEveryNSamples = smokeTest ? 1 : 15;
        });
        builder.Services.AddMemoryWatchdog(opts =>
        {
            opts.PeriodMs = smokeTest ? 250 : 30_000;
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

        if (!smokeTest)
        {
            await app.RunAsync().ConfigureAwait(false);
            return 0;
        }

        await app.StartAsync().ConfigureAwait(false);
        try
        {
            string baseAddress = app.Urls.First();
            using var http = new HttpClient { BaseAddress = new Uri(baseAddress) };
            using var okResp = await http.GetAsync(new Uri("/ok", UriKind.Relative)).ConfigureAwait(false);
            okResp.EnsureSuccessStatusCode();

            using var healthResp = await http.GetAsync(new Uri("/healthz", UriKind.Relative)).ConfigureAwait(false);
            healthResp.EnsureSuccessStatusCode();

            using var slowResp = await http.GetAsync(new Uri("/slow", UriKind.Relative)).ConfigureAwait(false);
            slowResp.EnsureSuccessStatusCode();

            using var boomResp = await http.GetAsync(new Uri("/boom", UriKind.Relative)).ConfigureAwait(false);
            if (boomResp.StatusCode != System.Net.HttpStatusCode.InternalServerError)
                throw new InvalidOperationException($"Expected 500 from /boom, got {(int)boomResp.StatusCode}");

            await Task.Delay(350).ConfigureAwait(false);
        }
        finally
        {
            await app.StopAsync().ConfigureAwait(false);
        }

        Console.WriteLine("PGG.Diagnostics.AspNetCore smoke test passed.");
        return 0;
    }
}
