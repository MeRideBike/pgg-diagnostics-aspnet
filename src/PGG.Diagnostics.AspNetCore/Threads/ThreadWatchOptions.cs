namespace PGG.Diagnostics.AspNetCore.Threads;

/// <summary>Configuration options for <see cref="ThreadWatchdog"/>.</summary>
public sealed class ThreadWatchOptions
{
    /// <summary>Gets or sets the sampling interval in milliseconds (clamped to at least <c>100</c> ms).</summary>
    public int PeriodMs { get; set; } = 2_000;

    /// <summary>Gets or sets the available worker percentage threshold (<c>0..100</c>) that increments the warning streak when work is pending.</summary>
    public int WarnAvailPercent { get; set; } = 10;

    /// <summary>Gets or sets consecutive low-availability samples required before emitting a warning (clamped to at least <c>1</c>).</summary>
    public int WarnConsecutive { get; set; } = 3;

    /// <summary>Gets or sets consecutive zero-availability samples required before emitting a critical alert (clamped to at least <c>1</c>).</summary>
    public int CritConsecutive { get; set; } = 6;

    /// <summary>Gets or sets how often (in samples) to emit an informational snapshot (<c>0</c> disables periodic info logs).</summary>
    public int InfoEveryNSamples { get; set; } = 15;
}
