using System.Diagnostics;

namespace PGG.Diagnostics.AspNetCore.Threads;

/// <summary>Captures lightweight ThreadPool and process thread telemetry snapshots.</summary>
public static class ThreadStats
{
    /// <summary>Immutable point-in-time snapshot of ThreadPool and process thread counts.</summary>
    /// <param name="WorkersUsed">Busy worker threads (<c>max - available</c>, clamped non-negative).</param>
    /// <param name="WorkersMax">Maximum worker threads.</param>
    /// <param name="WorkersAvail">Available worker threads.</param>
    /// <param name="WorkersMin">Configured minimum worker threads before hill-climbing throttling applies.</param>
    /// <param name="IoUsed">Busy completion-port I/O threads (clamped non-negative).</param>
    /// <param name="IoMax">Maximum completion-port I/O threads.</param>
    /// <param name="IoAvail">Available completion-port I/O threads.</param>
    /// <param name="IoMin">Configured minimum completion-port I/O threads.</param>
    /// <param name="ThreadPoolThreads">Current number of threads owned by the ThreadPool.</param>
    /// <param name="ProcessThreads">Current total OS threads in the process.</param>
    /// <param name="Pending">Number of work items currently queued on the ThreadPool.</param>
    /// <param name="Completed">Total work items processed by the ThreadPool since startup.</param>
    public readonly record struct Snapshot(
        int WorkersUsed,
        int WorkersMax,
        int WorkersAvail,
        int WorkersMin,
        int IoUsed,
        int IoMax,
        int IoAvail,
        int IoMin,
        int ThreadPoolThreads,
        int ProcessThreads,
        long Pending,
        long Completed);

    /// <summary>Captures a live ThreadPool and process thread snapshot while properly disposing the process handle.</summary>
    /// <returns>The captured <see cref="Snapshot"/>.</returns>
    public static Snapshot Capture()
    {
        ThreadPool.GetMaxThreads(out int wMax, out int ioMax);
        ThreadPool.GetAvailableThreads(out int wAvail, out int ioAvail);
        ThreadPool.GetMinThreads(out int wMin, out int ioMin);
        int wUsed = Math.Max(0, wMax - wAvail);
        int ioUsed = Math.Max(0, ioMax - ioAvail);

        using var proc = Process.GetCurrentProcess();
        int procThreads = proc.Threads.Count;

        return new Snapshot(
            wUsed,
            wMax,
            wAvail,
            wMin,
            ioUsed,
            ioMax,
            ioAvail,
            ioMin,
            ThreadPool.ThreadCount,
            procThreads,
            ThreadPool.PendingWorkItemCount,
            ThreadPool.CompletedWorkItemCount);
    }
}
