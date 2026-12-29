using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;
using PGG.Diagnostics.AspNetCore.Logging;
using PGG.Diagnostics.AspNetCore.Memory;
using PGG.Diagnostics.AspNetCore.Middleware;
using PGG.Diagnostics.AspNetCore.Tasks;
using PGG.Diagnostics.AspNetCore.Threads;
using Xunit;

namespace PGG.Diagnostics.AspNetCore.Tests;

public sealed class DiagnosticsServiceCollectionExtensionsTests
{
    [Fact]
    public void AllExtensions_ThrowOnNullArguments()
    {
        IServiceCollection? nullServices = null;
        ILoggingBuilder? nullLogging = null;
        IApplicationBuilder? nullApp = null;
        IConfigurationSection section = new ConfigurationBuilder().Build().GetSection("missing");

        Assert.Throws<ArgumentNullException>(() => nullLogging!.AddPggSpacerConsole());
        Assert.Throws<ArgumentNullException>(() => nullLogging!.AddPggSpacerConsole(section));
        Assert.Throws<ArgumentNullException>(() => nullServices!.AddThreadWatchdog());
        Assert.Throws<ArgumentNullException>(() => nullServices!.AddMemoryWatchdog());
        Assert.Throws<ArgumentNullException>(() => nullServices!.AddPggRequestLogging());
        Assert.Throws<ArgumentNullException>(() => nullServices!.AddPggRequestLogging(section));
        Assert.Throws<ArgumentNullException>(() => nullApp!.UsePggRequestLogging());
        Assert.Throws<ArgumentNullException>(() => nullServices!.AddUniversalRefresher());
    }

    [Fact]
    public void HostedServiceRegistrations_AreIdempotent_And_ConfigureDelegates()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddThreadWatchdog(o => o.PeriodMs = 500);
        services.AddThreadWatchdog(o => o.WarnConsecutive = 4);
        services.AddMemoryWatchdog(o => o.WarnRssMb = 256);
        services.AddMemoryWatchdog();
        services.AddUniversalRefresher(o => o.MaxStartupJitterMs = 100);
        services.AddUniversalRefresher();
        services.AddPggRequestLogging(o => o.SlowRequestMs = 250);

        Assert.Single(services, d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(ThreadWatchdog));
        Assert.Single(services, d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(MemoryWatchdog));
        Assert.Single(services, d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(UniversalRefresher));

        using var sp = services.BuildServiceProvider();
        Assert.Equal(500, sp.GetRequiredService<IOptions<ThreadWatchOptions>>().Value.PeriodMs);
        Assert.Equal(4, sp.GetRequiredService<IOptions<ThreadWatchOptions>>().Value.WarnConsecutive);
        Assert.Equal(256, sp.GetRequiredService<IOptions<MemoryWatchOptions>>().Value.WarnRssMb);
        Assert.Equal(100, sp.GetRequiredService<IOptions<UniversalRefresherOptions>>().Value.MaxStartupJitterMs);
        Assert.Equal(250, sp.GetRequiredService<IOptions<RequestLogOptions>>().Value.SlowRequestMs);
    }

    private sealed class ReloadableConfigSource : IConfigurationSource
    {
        public Dictionary<string, string?> Initial { get; } = [];
        public ReloadableConfigProvider? Provider { get; private set; }
        public IConfigurationProvider Build(IConfigurationBuilder builder) => Provider = new ReloadableConfigProvider(Initial);
    }

    private sealed class ReloadableConfigProvider(Dictionary<string, string?> initial) : ConfigurationProvider
    {
        public void SetAndReload(string key, string? value)
        {
            Data[key] = value;
            OnReload();
        }

        public override void Load()
        {
            Data = new Dictionary<string, string?>(initial, StringComparer.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void ConfigurationSectionOverloads_ReplaceArrays_IgnoreScalar_And_SupportLiveReload()
    {
        var reloadSource = new ReloadableConfigSource();
        reloadSource.Initial["Fmt:AddBlankSpacerLine"] = "false";
        reloadSource.Initial["Fmt:CategoryWhitelist:0"] = "My.Special";
        reloadSource.Initial["Fmt:ForceMultilineCategories:0"] = "Boot";
        reloadSource.Initial["Fmt:ForceMultilineSeparators:0"] = " | ";

        IConfigurationRoot config = new ConfigurationBuilder()
            .Add(reloadSource)
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Req:SlowRequestMs"] = "300",
                ["Req:ExcludedPaths:0"] = "/custom-health",
                ["Req:UserClaimTypes:0"] = "accountId",
                ["Req:UserClaimTypes:1"] = "aid",
                ["Req:TrustedProxies:0"] = "10.0.0.0/8",
                ["ScalarReq:ExcludedPaths"] = "/accidental-scalar",
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging(b => b.AddPggSpacerConsole(config.GetSection("Fmt")));
        services.AddPggRequestLogging(config.GetSection("Req"));

        var scalarServices = new ServiceCollection();
        scalarServices.AddPggRequestLogging(config.GetSection("ScalarReq"));

        using var sp = services.BuildServiceProvider();
        using var scalarSp = scalarServices.BuildServiceProvider();

        RequestLogOptions req = sp.GetRequiredService<IOptions<RequestLogOptions>>().Value;
        Assert.Equal(300, req.SlowRequestMs);
        Assert.Equal(["/custom-health"], req.ExcludedPaths);
        Assert.Equal(["accountId", "aid"], req.UserClaimTypes);
        Assert.Equal(["10.0.0.0/8"], req.TrustedProxies);

        // Accidental scalar string MUST NOT wipe default ExcludedPaths array.
        RequestLogOptions scalarReq = scalarSp.GetRequiredService<IOptions<RequestLogOptions>>().Value;
        Assert.Contains("/health", scalarReq.ExcludedPaths);

        IOptionsMonitor<SpacerConsoleFormatterOptions> fmtMonitor = sp.GetRequiredService<IOptionsMonitor<SpacerConsoleFormatterOptions>>();
        Assert.False(fmtMonitor.CurrentValue.AddBlankSpacerLine);
        Assert.Equal(["My.Special"], fmtMonitor.CurrentValue.CategoryWhitelist);
        Assert.Equal(["Boot"], fmtMonitor.CurrentValue.ForceMultilineCategories);
        Assert.Equal([" | "], fmtMonitor.CurrentValue.ForceMultilineSeparators);
        Assert.Contains(sp.GetServices<ConsoleFormatter>(), f => f is SpacerConsoleFormatter);

        // Live reload via IConfigurationRoot propagates through ConfigurationChangeTokenSource.
        reloadSource.Provider!.SetAndReload("Fmt:AddBlankSpacerLine", "true");
        Assert.True(fmtMonitor.CurrentValue.AddBlankSpacerLine);
    }

    [Fact]
    public void AddPggSpacerConsole_ActionOverload_RegistersFormatterAndLogsCleanly()
    {
        using var factory = LoggerFactory.Create(b =>
            b.AddPggSpacerConsole(o =>
            {
                o.AddBlankSpacerLine = false;
                o.IncludeScopes = true;
            }));
        ILogger log = factory.CreateLogger("Test.Cat");
        using var scope = log.BeginScope("corrId=123");
        log.Log(LogLevel.Information, new EventId(1), "Smoke message key=val", null, static (s, _) => s);
    }

    [Fact]
    public async Task UsePggRequestLogging_WiresMiddlewareIntoPipeline()
    {
        var captured = new RecordingLogger<RequestLogMiddleware>();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<ILogger<RequestLogMiddleware>>(captured);
        builder.Services.AddPggRequestLogging(o => o.LogThreadPoolSnapshot = false);
        var app = builder.Build();
        app.UsePggRequestLogging();
        app.MapGet("/ping", () => "pong");

        await app.StartAsync();
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri(app.Urls.First()), Timeout = TimeSpan.FromSeconds(5) };
            string body = await http.GetStringAsync(new Uri("/ping", UriKind.Relative));
            Assert.Equal("pong", body);
            Assert.Contains(captured.Entries, e => e.EventId.Id == 1001 && e.Message.Contains("/ping", StringComparison.Ordinal));
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }
}
