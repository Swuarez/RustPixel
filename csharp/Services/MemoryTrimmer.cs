using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace OpenPixel.Services
{
    // ========================================================================
    // Gives memory back to Windows when the app goes quiet.
    //
    // It used to force a full, blocking, compacting collection twice on every
    // call, and callers asked for it every few seconds. Seven full collections
    // in six seconds was the largest single cost outside the island frame, and
    // it showed up as three unnamed worker threads. A routine trim now lets the
    // garbage collector do its own work; only a caller that asks for it (the
    // Clean RAM button, minIntervalMs 0) forces a full collection.
    // ========================================================================
    internal static class MemoryTrimmer
    {
        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetProcessWorkingSetSize(IntPtr hProcess, IntPtr dwMinimumWorkingSetSize, IntPtr dwMaximumWorkingSetSize);

        private static long _lastTrimMs;
        private static int _trimRunning;
        private static long _lastCollectMs;

        public static void RequestTrim(bool collect = true, int minIntervalMs = 60000)
        {
            long now = Environment.TickCount64;
            long prev = Interlocked.Read(ref _lastTrimMs);
            if (now - prev < minIntervalMs) return;
            if (Interlocked.CompareExchange(ref _trimRunning, 1, 0) != 0) return;
            Interlocked.Exchange(ref _lastTrimMs, now);

            bool forced = minIntervalMs <= 0;

            _ = Task.Run(() =>
            {
                try { IslandMainForm.JobThreads[WindowsSystemHooks.CurrentOsThreadId()] = "memory-trim"; } catch { }
                try
                {
                    if (collect)
                    {
                        if (forced)
                        {
                            // The user pressed Clean RAM: do the full sweep once.
                            GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                            GC.WaitForPendingFinalizers();
                        }
                        else
                        {
                            // At most one background sweep a minute, and only when the
                            // managed heap has something to give back.
                            long last = Interlocked.Read(ref _lastCollectMs);
                            if (Environment.TickCount64 - last >= 60000 &&
                                GC.GetTotalMemory(false) >= 64L * 1024 * 1024)
                            {
                                Interlocked.Exchange(ref _lastCollectMs, Environment.TickCount64);
                                GC.Collect(2, GCCollectionMode.Optimized, blocking: false, compacting: false);
                            }
                        }
                    }
                    SetProcessWorkingSetSize(GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1));
                }
                catch { }
                finally
                {
                    Interlocked.Exchange(ref _trimRunning, 0);
                }
            });
        }
    }
}
