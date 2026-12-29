namespace PGG.Diagnostics.AspNetCore.Memory;

/// <summary>Configuration options for <see cref="MemoryWatchdog"/>.</summary>
public sealed class MemoryWatchOptions
{
    /// <summary>Gets or sets the sampling interval in milliseconds (clamped to at least <c>100</c> ms).</summary>
    public int PeriodMs { get; set; } = 30_000;

    /// <summary>Gets or sets the working-set (RSS) warning threshold in MiB (<c>0</c> disables warnings; must be finite and non-negative).</summary>
    public double WarnRssMb { get; set; }

    /// <summary>Gets or sets the managed GC heap warning threshold in MiB (<c>0</c> disables warnings; must be finite and non-negative).</summary>
    public double WarnHeapMb { get; set; }

    /// <summary>Gets or sets minimum time between repeated threshold warnings (<c>0</c> logs on every breached sample).</summary>
    public TimeSpan WarnCooldown { get; set; } = TimeSpan.FromMinutes(1);
}
