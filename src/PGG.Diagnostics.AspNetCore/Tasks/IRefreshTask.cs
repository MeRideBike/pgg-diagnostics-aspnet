namespace PGG.Diagnostics.AspNetCore.Tasks;

/// <summary>
/// Contract for a recurring background task executed by <see cref="UniversalRefresher"/>.
/// Each execution receives a freshly created scoped <see cref="IServiceProvider"/>.
/// </summary>
public interface IRefreshTask
{
    /// <summary>Gets the human-readable name used in logs.</summary>
    string Name { get; }

    /// <summary>Gets the positive interval between ticks.</summary>
    TimeSpan Interval { get; }

    /// <summary>Gets an optional fixed delay before the first tick (startup jitter is still applied).</summary>
    TimeSpan? InitialDelay => null;

    /// <summary>Gets an optional backoff delay applied after a failed execution (<c>null</c> uses <see cref="UniversalRefresherOptions.DefaultErrorBackoff"/>).</summary>
    TimeSpan? ErrorBackoff => null;

    /// <summary>Executes one tick of work using a per-tick scoped service provider.</summary>
    /// <param name="scopedServices">Scoped <see cref="IServiceProvider"/> created specifically for this tick.</param>
    /// <param name="cancellationToken">Token signaled when the host is stopping.</param>
    Task ExecuteAsync(IServiceProvider scopedServices, CancellationToken cancellationToken);
}
