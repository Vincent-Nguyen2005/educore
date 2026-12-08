using System.Runtime;
using System.Runtime.InteropServices;

/// <summary>
/// Timer precision helpers for the open-loop dispatcher. Windows' default timer tick is about 15.6 ms; asking for 1 ms
/// (timeBeginPeriod) makes Thread.Sleep(1) sleep about 1 ms, so the dispatcher only needs to spin for the last few
/// milliseconds before a due time. The dispatcher thread is raised to TIME_CRITICAL so ordinary threads (the generator's
/// own HTTP work, the Docker VM) cannot preempt it, and the GC is asked not to pause it during the burst. None of this
/// changes the schedule or the recorded start time: sentAt is still read from the stopwatch at the real send.
/// </summary>
internal static class DispatchTiming
{
    [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint period);
    [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint period);
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentThread();
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetThreadPriority(IntPtr thread, int priority);
    private const int ThreadPriorityTimeCritical = 15;

    /// <summary>1 ms system timer resolution until disposed (Windows only; no-op elsewhere).</summary>
    public static IDisposable HighResolutionTimer()
    {
        if (!OperatingSystem.IsWindows() || timeBeginPeriod(1) != 0) return new Scope(null);
        return new Scope(() => timeEndPeriod(1));
    }

    /// <summary>Raises the calling thread to TIME_CRITICAL on Windows; returns whether it worked.</summary>
    public static bool MakeCurrentThreadTimeCritical()
    {
        if (OperatingSystem.IsWindows()) return SetThreadPriority(GetCurrentThread(), ThreadPriorityTimeCritical);
        Thread.CurrentThread.Priority = ThreadPriority.Highest;
        return false;
    }

    /// <summary>
    /// Asks the GC not to collect during the burst (a collection suspends every managed thread, including the dispatcher).
    /// Tries a no-GC region of decreasing size and falls back to SustainedLowLatency. Returns a description and a scope
    /// that restores the previous mode.
    /// </summary>
    public static (string Mode, long NoGcBytes, IDisposable Scope) QuietGc()
    {
        var previous = GCSettings.LatencyMode;
        foreach (var mb in new long[] { 1024, 512, 256, 128 })
        {
            try
            {
                if (GC.TryStartNoGCRegion(mb * 1024 * 1024))
                    return ("NoGCRegion", mb * 1024 * 1024, new Scope(() =>
                    {
                        if (GCSettings.LatencyMode == GCLatencyMode.NoGCRegion) GC.EndNoGCRegion();
                        GCSettings.LatencyMode = previous;
                    }));
            }
            catch (ArgumentOutOfRangeException) { }
            catch (InvalidOperationException) { break; }
        }
        GCSettings.LatencyMode = GCLatencyMode.SustainedLowLatency;
        return ("SustainedLowLatency", 0, new Scope(() => GCSettings.LatencyMode = previous));
    }

    /// <summary>Waits until <paramref name="dueSeconds"/>: sleeps (1 ms ticks) while more than <paramref name="spinSeconds"/> remain, then spins.</summary>
    public static void WaitUntil(System.Diagnostics.Stopwatch watch, double dueSeconds, double spinSeconds)
    {
        while (true)
        {
            var remaining = dueSeconds - watch.Elapsed.TotalSeconds;
            if (remaining <= 0) return;
            if (remaining > spinSeconds) Thread.Sleep(1);
            else Thread.SpinWait(10);
        }
    }

    private sealed class Scope(Action? onDispose) : IDisposable
    {
        private Action? _onDispose = onDispose;
        public void Dispose() { Interlocked.Exchange(ref _onDispose, null)?.Invoke(); }
    }
}
