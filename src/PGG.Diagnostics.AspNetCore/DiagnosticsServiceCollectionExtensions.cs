using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;
using PGG.Diagnostics.AspNetCore.Logging;
using PGG.Diagnostics.AspNetCore.Memory;
using PGG.Diagnostics.AspNetCore.Middleware;
using PGG.Diagnostics.AspNetCore.Tasks;
using PGG.Diagnostics.AspNetCore.Threads;

namespace PGG.Diagnostics.AspNetCore;

/// <summary>Service registration and pipeline extension methods for <c>PGG.Diagnostics.AspNetCore</c>.</summary>
public static class DiagnosticsServiceCollectionExtensions
{
    /// <summary>Registers <see cref="SpacerConsoleFormatter"/> and sets it as the active console logger formatter.</summary>
    /// <param name="builder">Logging builder.</param>
    /// <param name="configure">Optional formatter configuration delegate.</param>
    /// <returns>The updated <see cref="ILoggingBuilder"/>.</returns>
    public static ILoggingBuilder AddPggSpacerConsole(
        this ILoggingBuilder builder,
        Action<SpacerConsoleFormatterOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddConsole(opts => opts.FormatterName = SpacerConsoleFormatter.FormatterName);
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<ConsoleFormatter, SpacerConsoleFormatter>());
        builder.Services.AddOptions<SpacerConsoleFormatterOptions>();
        if (configure is not null)
            builder.Services.Configure(configure);
        return builder;
    }

    /// <summary>Registers <see cref="ThreadWatchdog"/> running on a dedicated background OS thread.</summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configure">Optional watchdog configuration delegate.</param>
    /// <returns>The updated <see cref="IServiceCollection"/>.</returns>
    public static IServiceCollection AddThreadWatchdog(
        this IServiceCollection services,
        Action<ThreadWatchOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddOptions<ThreadWatchOptions>();
        if (configure is not null)
            services.Configure(configure);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Microsoft.Extensions.Hosting.IHostedService, ThreadWatchdog>());
        return services;
    }

    /// <summary>Registers <see cref="MemoryWatchdog"/>.</summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configure">Optional watchdog configuration delegate.</param>
    /// <returns>The updated <see cref="IServiceCollection"/>.</returns>
    public static IServiceCollection AddMemoryWatchdog(
        this IServiceCollection services,
        Action<MemoryWatchOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddOptions<MemoryWatchOptions>();
        if (configure is not null)
            services.Configure(configure);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Microsoft.Extensions.Hosting.IHostedService, MemoryWatchdog>());
        return services;
    }

    /// <summary>Registers options for <see cref="RequestLogMiddleware"/> using a delegate.</summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configure">Optional configuration delegate.</param>
    /// <returns>The updated <see cref="IServiceCollection"/>.</returns>
    public static IServiceCollection AddPggRequestLogging(
        this IServiceCollection services,
        Action<RequestLogOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddOptions<RequestLogOptions>();
        if (configure is not null)
            services.Configure(configure);
        return services;
    }

    /// <summary>Registers options for <see cref="RequestLogMiddleware"/> bound to a configuration section.</summary>
    /// <param name="services">Service collection.</param>
    /// <param name="section">Configuration section containing <see cref="RequestLogOptions"/> keys.</param>
    /// <returns>The updated <see cref="IServiceCollection"/>.</returns>
    [RequiresUnreferencedCode("Configuration binding uses reflection. Prefer AddPggRequestLogging(Action<RequestLogOptions>) for NativeAOT/trimmed apps.")]
    [RequiresDynamicCode("Configuration binding requires dynamic code generation. Prefer AddPggRequestLogging(Action<RequestLogOptions>) for NativeAOT apps.")]
    public static IServiceCollection AddPggRequestLogging(
        this IServiceCollection services,
        IConfigurationSection section)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(section);
        services.Configure<RequestLogOptions>(section);
        return services;
    }

    /// <summary>Adds <see cref="RequestLogMiddleware"/> to the ASP.NET Core request pipeline.</summary>
    /// <param name="app">Application builder.</param>
    /// <returns>The updated <see cref="IApplicationBuilder"/>.</returns>
    public static IApplicationBuilder UsePggRequestLogging(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.UseMiddleware<RequestLogMiddleware>();
    }

    /// <summary>Registers <see cref="UniversalRefresher"/> to execute all registered <see cref="IRefreshTask"/> instances.</summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configure">Optional refresher options delegate.</param>
    /// <returns>The updated <see cref="IServiceCollection"/>.</returns>
    public static IServiceCollection AddUniversalRefresher(
        this IServiceCollection services,
        Action<UniversalRefresherOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddOptions<UniversalRefresherOptions>();
        if (configure is not null)
            services.Configure(configure);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Microsoft.Extensions.Hosting.IHostedService, UniversalRefresher>());
        return services;
    }

    /// <summary>Registers an <see cref="IRefreshTask"/> implementation and ensures <see cref="UniversalRefresher"/> is registered.</summary>
    /// <typeparam name="TTask">Concrete refresh task type.</typeparam>
    /// <param name="services">Service collection.</param>
    /// <returns>The updated <see cref="IServiceCollection"/>.</returns>
    public static IServiceCollection AddRefreshTask<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TTask>(
        this IServiceCollection services)
        where TTask : class, IRefreshTask
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddUniversalRefresher();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IRefreshTask, TTask>());
        return services;
    }
}
