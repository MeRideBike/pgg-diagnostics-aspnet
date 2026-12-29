namespace PGG.Diagnostics.AspNetCore.Tasks;

/// <summary>Configuration options for <see cref="UniversalRefresher"/>.</summary>
public sealed class UniversalRefresherOptions
{
    /// <summary>Gets or sets the maximum random startup jitter in milliseconds (<c>0</c> disables jitter).</summary>
    public int MaxStartupJitterMs { get; set; } = 500;

    /// <summary>Gets or sets the default delay after a task throws an exception when <see cref="IRefreshTask.ErrorBackoff"/> is <c>null</c>.</summary>
    public TimeSpan DefaultErrorBackoff { get; set; } = TimeSpan.FromSeconds(5);
}
