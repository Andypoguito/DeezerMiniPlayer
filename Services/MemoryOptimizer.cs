using System;
using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;

namespace DeezerMiniPlayer.Services;

public static class MemoryOptimizer
{
    private static long _lastTrimTicks;

    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    public static void CompactManagedHeap(bool trimOsWorkingSet = false)
    {
        var now = Environment.TickCount64;
        if (!trimOsWorkingSet && now - _lastTrimTicks < 20_000)
            return;

        _lastTrimTicks = now;

        try
        {
            if (trimOsWorkingSet)
            {
                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(2, GCCollectionMode.Optimized, blocking: false, compacting: true);

                if (OperatingSystem.IsWindows())
                {
                    using var current = Process.GetCurrentProcess();
                    EmptyWorkingSet(current.Handle);
                }
            }
            else
            {
                // Non-blocking background collection so UI animations never stutter
                GC.Collect(1, GCCollectionMode.Optimized, blocking: false);
            }
        }
        catch
        {
            // Ignore
        }
    }
}
