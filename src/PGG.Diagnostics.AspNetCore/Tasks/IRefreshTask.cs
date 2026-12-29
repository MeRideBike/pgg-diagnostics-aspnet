namespace PGG.Diagnostics.AspNetCore.Tasks;

/// <summary>
/// Contract for a recurring background task executed by <see cref="UniversalRefresher"/>.
/// Each execution receives a freshly created scoped <see cref="IServiceProvider"/>.
/// </summary>
/// <remarks>
/// <para>
/// <strong>Singleton lifetime:</strong> <c>AddRefreshTask&lt;TTask&gt;</c> registers implementations as singletons.
/// Do <em>not</em> constructor-inject scoped services (such as <c>DbContext</c>); resolve them from
/// <c>scopedServices</c> inside <see cref="ExecuteAsync"/>.
/// </para>
/// <para>
/// <strong>First-tick timing:</strong> Because <see cref="PeriodicTimer"/> waits one full <see cref="Interval"/>
/// before signaling its first tick, the first execution occurs at <c>InitialDelay + startupJitter + Interval</c>.
/// </para>
/// <para>
/// <strong>Default interface methods:</strong> Wrapper or decorator classes implementing <see cref="IRefreshTask"/>
/// must explicitly forward <see cref="InitialDelay"/> and <see cref="ErrorBackoff"/>; otherwise they silently revert to <c>null</c>.
/// </para>
/// </remarks>
public interface IRefreshTask
{
    /// <summary>Gets the non-blank human-readable name used in logs (prefer unique names for log correlation).</summary>
    string Name { get; }

    /// <summary>Gets the positive interval between ticks (maximum <c>uint.MaxValue - 2</c> ms, ~49.7 days).</summary>
    TimeSpan Interval { get; }

    /// <summary>
    /// Gets an optional non-negative delay added before the <see cref="PeriodicTimer"/> starts waiting for its first tick
    /// (first execution occurs at <c>InitialDelay + startupJitter + Interval</c>).
    /// </summary>
    TimeSpan? InitialDelay => null;

    /// <summary>Gets an optional non-negative backoff delay applied after a failed execution (<c>null</c> uses <see cref="UniversalRefresherOptions.DefaultErrorBackoff"/>).</summary>
    TimeSpan? ErrorBackoff => null;

    /// <summary>
    /// Executes one tick of work using a per-tick scoped service provider.
    /// Avoid blocking synchronously before the first <c>await</c>; synchronous blocking delays tick skipping (<c>EventId 2302</c>) for this task.
    /// </summary>
    /// <param name="scopedServices">Scoped <see cref="IServiceProvider"/> created specifically for this tick.</param>
    /// <param name="cancellationToken">Token signaled when the host is stopping.</param>
    Task ExecuteAsync(IServiceProvider scopedServices, CancellationToken cancellationToken);
}
