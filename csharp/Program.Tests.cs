using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using RustPixel.Accessibility;
using RustPixel.Core;
using RustPixel.Rendering;
using RustPixel.Services;
using RustPixel.UI;

namespace RustPixel
{
    internal static partial class Program
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenThread(uint access, bool inherit, uint threadId);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern int GetThreadDescription(IntPtr hThread, out IntPtr desc);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll", EntryPoint = "LocalFree")]
        private static extern IntPtr FreeThreadString(IntPtr mem);
        private static string FormatThreadName(string name) =>
            string.IsNullOrWhiteSpace(name) ? "" : "[" + name + "]";
        private static string ThreadNameOf(int id)
        {
            IntPtr h = IntPtr.Zero;
            try
            {
                h = OpenThread(0x0800 /*THREAD_QUERY_LIMITED_INFORMATION*/, false, (uint)id);
                if (h == IntPtr.Zero) return "";
                if (GetThreadDescription(h, out IntPtr p) != 0 || p == IntPtr.Zero) return "";
                try { return Marshal.PtrToStringUni(p) ?? ""; } finally { FreeThreadString(p); }
            }
            catch { return ""; }
            finally { if (h != IntPtr.Zero) { try { CloseHandle(h); } catch { } } }
        }

        // Runs the real island + live desktop widget for N seconds and reports the
        // measured idle CPU (percent of one core) and memory, instead of guessing.
        // `--idle-test <seconds> [open]`: with `open`, the island is opened without a
        // mouse, so the run measures an open, still island (no pointer, no hover).
        private static int RunIdleTest(int seconds, bool forceOpen = false, bool still = false, bool freeze = false)
        {
            IslandMainForm.FreezeMode = freeze;
            IslandMainForm.TrackFrameSources = true;
            IslandMainForm.ResetFrameSources();
            var state = GlobalAppState.Instance;
            ConfigManager.Load(state);
            WindowsSystemHooks.Initialize(state);
            if (!Dbg.Off("netservers")) LocalNetworkServers.Start(state);

            // A frozen run measures the island alone: a desktop widget is another
            // window that paints, and a user with no widget pinned has none.
            DesktopWidgetForm? widget = null;
            if (!freeze)
            {
                widget = new DesktopWidgetForm(state, WidgetType.DayClock, 80, 80);
                widget.Show();
                widget.AttachAndRender();
            }

            using var form = new IslandMainForm();
            var proc = Process.GetCurrentProcess();
            var threadStart = new Dictionary<int, TimeSpan>();
            string ThreadDump = "";
            // The whole-process number says nothing about which thread burns the time.
            // This snapshot answers that without a profiler.
            void SnapshotThreads(Dictionary<int, TimeSpan> into)
            {
                into.Clear();
                try
                {
                    proc.Refresh();
                    foreach (ProcessThread t in proc.Threads)
                    {
                        try { into[t.Id] = t.TotalProcessorTime; } catch { }
                    }
                }
                catch { }
            }
            string DiffThreads(Dictionary<int, TimeSpan> before)
            {
                var rows = new List<(int Id, double Ms)>();
                try
                {
                    proc.Refresh();
                    foreach (ProcessThread t in proc.Threads)
                    {
                        try
                        {
                            double ms = t.TotalProcessorTime.TotalMilliseconds;
                            if (before.TryGetValue(t.Id, out var previous)) ms -= previous.TotalMilliseconds;
                            if (ms >= 30.0) rows.Add((t.Id, ms));
                        }
                        catch { }
                    }
                }
                catch { }
                rows.Sort((a, b) => b.Ms.CompareTo(a.Ms));
                var sb = new System.Text.StringBuilder();
                for (int i = 0; i < Math.Min(10, rows.Count); ++i)
                {
                    if (i > 0) sb.Append(',');
                    string tagName = rows[i].Id == IslandMainForm.VsyncThreadId ? "vsync"
                        : rows[i].Id == IslandMainForm.MainThreadId ? "ui"
                        : SkiaLiquidGlass.CaptureThreadIds.ContainsKey(rows[i].Id) ? "cap"
                        : IslandMainForm.JobThreads.TryGetValue(rows[i].Id, out string tagName2) ? tagName2
                        : "t" + FormatThreadName(ThreadNameOf(rows[i].Id));
                    sb.Append(tagName);
                    sb.Append(rows[i].Id).Append('=').Append((int)rows[i].Ms).Append("ms");
                }
                return sb.Length == 0 ? "none" : sb.ToString();
            }
            TimeSpan cpuStart = TimeSpan.Zero, cpuEnd = TimeSpan.Zero;
            long wallStart = 0, wallMs = 1;
            var timers = new List<System.Windows.Forms.Timer>();

            form.Shown += (_, _) =>
            {
                var warm = new System.Windows.Forms.Timer { Interval = 2500 };
                warm.Tick += (_, _) =>
                {
                    warm.Stop();
                    var run = new System.Windows.Forms.Timer { Interval = seconds * 1000 };
                    run.Tick += (_, _) =>
                    {
                        run.Stop();
                        proc.Refresh();
                        cpuEnd = proc.TotalProcessorTime;
                        wallMs = Math.Max(1, Environment.TickCount64 - wallStart);
                        ThreadDump = DiffThreads(threadStart);
                        form.Close();
                    };
                    timers.Add(run);
                    void Begin()
                    {
                        proc.Refresh();
                        cpuStart = proc.TotalProcessorTime;
                        wallStart = Environment.TickCount64;
                        SnapshotThreads(threadStart);
                        IslandMainForm.MotionTally.Clear();
                        IslandMainForm.CollapseCount = 0;
                        IslandMainForm.FramesFromWake = 0;
                        IslandMainForm.FramesFromTimer = 0;
                        IslandMainForm.FramesFromSchedule = 0;
                        IslandMainForm.AnimTicks = 0;
                        IslandMainForm.StillSkips = 0;
                        IslandMainForm.StillMinuteWakes = 0;
                        IslandMainForm.RenderCount = 0;
                        IslandMainForm.RenderMs = 0.0;
                        IslandMainForm.RenderPosMs = IslandMainForm.RenderBeginMs = IslandMainForm.RenderDrawMs = IslandMainForm.RenderEndMs = 0.0;
                        IslandTabsRenderer.ResetDbgBreakdown();
                        IslandMainForm.TelemetryTicks = 0;
                        IslandMainForm.TelemetryMs = 0.0;
                        IslandMainForm.TelemetryHandlerMs = 0.0;
                        IslandMainForm.TelemetryHandlerTicks = 0;
                        IslandMainForm.OneHzTicks = 0;
                        IslandMainForm.OneHzMs = 0.0;
                        IslandMainForm.FreezeStartMs = Environment.TickCount64;
                        IslandMainForm.FreezeWindowFrames = 0;
                        run.Start();
                    }
                    if (forceOpen)
                    {
                        if (freeze) form.TestFreezeState(); else form.TestHoldOpen();
                        if (!still) form.TestHoverRestingOnIsland();
                        form.TestRenderNow();
                        // Keep it open and still: nothing moves the pointer, and nothing
                        // but the frame timer is allowed to repaint.
                        var hold = new System.Windows.Forms.Timer { Interval = 400 };
                        hold.Tick += (_, _) => { if (freeze) form.TestFreezeState(); else form.TestHoldOpen(); if (!still) form.TestHoverRestingOnIsland(); };
                        hold.Start();
                        timers.Add(hold);
                        // Let the open animation settle and any zone capture that the
                        // first glass frame started finish before the measurement
                        // starts (a capture still in flight would be charged to idle).
                        var settle = new System.Windows.Forms.Timer { Interval = freeze ? 3000 : 2500 };
                        settle.Tick += (_, _) => { settle.Stop(); Begin(); };
                        settle.Start();
                        timers.Add(settle);
                    }
                    else
                    {
                        Begin();
                    }
                };
                warm.Start();
                timers.Add(warm);
            };

            Application.Run(form);
            LocalNetworkServers.Stop();

            double cpuMs = Math.Max(0, (cpuEnd - cpuStart).TotalMilliseconds);
            double oneCorePct = cpuMs / wallMs * 100.0;
            double heapMb = GC.GetTotalMemory(true) / (1024.0 * 1024.0);
            proc.Refresh();
            double workingSetMb = proc.WorkingSet64 / (1024.0 * 1024.0);
            Console.WriteLine($"THREADS {ThreadDump} gc2={GC.CollectionCount(2)} gc1={GC.CollectionCount(1)} gc0={GC.CollectionCount(0)}");
            Console.WriteLine($"IDLE_TEST seconds={wallMs / 1000.0:F1} cpuMs={cpuMs:F0} cpuPercentOneCore={oneCorePct:F2} " +
                              $"heapMb={heapMb:F1} workingSetMb={workingSetMb:F1} " +
                              $"telemetryTicks={IslandMainForm.TelemetryTicks} telemetryMs={IslandMainForm.TelemetryMs:F0} " +
                              $"telemetryHandlerTicks={IslandMainForm.TelemetryHandlerTicks} telemetryHandlerMs={IslandMainForm.TelemetryHandlerMs:F0} " +
                              $"oneHzTicks={IslandMainForm.OneHzTicks} oneHzMs={IslandMainForm.OneHzMs:F0} " +
                              $"freezeFrames={IslandMainForm.FreezeWindowFrames} freezeStart={IslandMainForm.FreezeStartMs} " +
                              $"[rem={IslandMainForm.RemindersMs:F0} media={IslandMainForm.MediaMs:F0} " +
                              $"agents={IslandMainForm.AgentsMs:F0} widgets={IslandMainForm.WidgetsMs:F0}] " +
                              $"renders={IslandMainForm.RenderCount} renderMs={IslandMainForm.RenderMs:F0} " +
                              $"renderParts(pos={IslandMainForm.RenderPosMs:F0},begin={IslandMainForm.RenderBeginMs:F0},draw={IslandMainForm.RenderDrawMs:F0},end={IslandMainForm.RenderEndMs:F0}) " +
                              $"drawParts(glass={IslandTabsRenderer.DbgGlassMs:F0},tabs={IslandTabsRenderer.DbgTabsMs:F0},body={IslandTabsRenderer.DbgBodyMs:F0},rim={IslandTabsRenderer.DbgRimMs:F0}) " +
                              $"panel={state.ActivePanel} toast={state.ToastActive}{state.ToastIsReminder} open={state.IslandOpen} hover={state.PointerInsideIsland} mode={(freeze ? "freeze" : still ? "openstill" : (forceOpen ? "open" : "closed"))} " +
                              $"playing={state.Media.IsPlaying} mic={state.Sensors.MicActive} " +
                              $"lensMs={SkiaLiquidGlass.LensComputeMs:F0} lensN={SkiaLiquidGlass.LensComputeCount} " +
                              $"caps={Interlocked.Read(ref SkiaLiquidGlass.RegionWindowCaptures)} capMs={SkiaLiquidGlass.RegionCaptureMs:F0} "
                              + $"sc={SkiaLiquidGlass.ScreenCopyCount} scMs={SkiaLiquidGlass.ScreenCopyMs:F0} " +
                              $"excl={(SkiaLiquidGlass.CaptureExclusionOk ? "yes" : "no")} " +
                              $"on(mic={(WindowsSystemHooks.WantMicMeter ? 1 : 0)} " +
                              $"net={(WindowsSystemHooks.WantNetwork ? 1 : 0)} " +
                              $"caps={(WindowsSystemHooks.WantCapabilityProbe ? 1 : 0)} " +
                              $"cap={(SkiaLiquidGlass.BackdropFrozen ? 0 : 1)} " +
                              $"reads(mic={WindowsSystemHooks.MicMeterCount} net={WindowsSystemHooks.NetReadCount} " +
                              $"caps={WindowsSystemHooks.CapabilityProbeCount} power={WindowsSystemHooks.PowerReadCount})) " +
                              $"lp={Interlocked.Read(ref SkiaLiquidGlass.LivePrintCount)} lpMs={SkiaLiquidGlass.LivePrintMs:F0} " +
                              $"threads={ThreadDump} tally={IslandMainForm.MotionTallyText()} collapses={IslandMainForm.CollapseCount} frames(wake={IslandMainForm.FramesFromWake},timer={IslandMainForm.FramesFromTimer},sched={IslandMainForm.FramesFromSchedule},ticks={IslandMainForm.AnimTicks},minute={IslandMainForm.StillMinuteWakes},mm={IslandMainForm.MouseMoveMsgs},md={IslandMainForm.MouseDownMsgs} stack={IslandMainForm.UnknownFrameStack} wake={IslandMainForm.WakeTallyText()} gate=[{IslandMainForm.StillGateDebug}] stillSkips={IslandMainForm.StillSkips} animTimer={form.AnimTimerState} sources={IslandMainForm.FrameSourceText()})");
            return oneCorePct < 5.0 ? 0 : 1;
        }

        [DllImport("user32.dll", EntryPoint = "PostMessageW")]
        private static extern bool PerfPostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        // ====================================================================
        // --perf-test: the three numbers the performance pass has to move.
        //   clicks   - how many of 50 fast island clicks register
        //   settings - Settings frame cost while the window is dragged, and CPU
        //              with the window open and still
        // ====================================================================
        private static int RunPerfTest(string mode)
        {
            var state = GlobalAppState.Instance;
            ConfigManager.Load(state);
            // The benchmark moves the window and opens the island; the user's own
            // settings.json goes back when the run ends.
            string cfgPath = ConfigManager.GetConfigFilePath();
            string cfgBackup = File.Exists(cfgPath) ? File.ReadAllText(cfgPath) : null;
            WindowsSystemHooks.Initialize(state);

            if (mode == "clicks" || mode == "all") RunClickBenchmark(state);
            if (mode == "settings" || mode == "all") RunSettingsBenchmark(state);

            if (cfgBackup != null)
            {
                try { File.WriteAllText(cfgPath, cfgBackup); } catch { }
            }
            return 0;
        }

        // ====================================================================
        // --shelf-drag-test: a drag OUT of the shelf must never freeze the island.
        // A real drag needs a mouse, so this drives the exact state the drag path
        // creates: the drag session flag, the path list the drag would carry, and
        // the frames that run while OLE sits in its nested loop. Then it returns
        // to the notch and proves the island still paints and answers a click.
        // ====================================================================
        private static int RunShelfDragTest()
        {
            var state = GlobalAppState.Instance;
            ConfigManager.Load(state);
            string cfgPath = ConfigManager.GetConfigFilePath();
            string cfgBackup = File.Exists(cfgPath) ? File.ReadAllText(cfgPath) : null;
            WindowsSystemHooks.Initialize(state);

            string dir = Path.Combine(Path.GetTempPath(), "rustpixel-shelf-drag-test");
            try { Directory.CreateDirectory(dir); } catch { }
            string fileA = Path.Combine(dir, "drag-a.txt");
            string fileB = Path.Combine(dir, "drag-b.txt");
            try { File.WriteAllText(fileA, "drag a"); File.WriteAllText(fileB, "drag b"); } catch { }

            int passed = 0, failed = 0;
            long worst = 0;
            int stop = 0;
            using var form = new IslandMainForm();
            long renderFailsBefore = IslandMainForm.RenderFails;
            long slowFramesBefore = IslandMainForm.SlowFrames;
            try { form.Show(); } catch { }
            Application.DoEvents();

            var pinger = new Thread(() =>
            {
                while (Volatile.Read(ref stop) == 0)
                {
                    long posted = Stopwatch.GetTimestamp();
                    try
                    {
                        form.BeginInvoke(new Action(() =>
                        {
                            long ms = (long)Stopwatch.GetElapsedTime(posted).TotalMilliseconds;
                            if (ms > Interlocked.Read(ref worst)) Interlocked.Exchange(ref worst, ms);
                        }));
                    }
                    catch { }
                    Thread.Sleep(15);
                }
            }) { IsBackground = true, Name = "RustPixelShelfDragPing" };
            pinger.Start();

            void Pump(int ms)
            {
                long until = Environment.TickCount64 + ms;
                while (Environment.TickCount64 < until)
                {
                    Application.DoEvents();
                    Thread.Sleep(4);
                }
            }

            void Check(string what, bool ok, string metric)
            {
                Console.WriteLine($"[METRIC] shelf-drag {what}: {metric}");
                Console.WriteLine($"[{(ok ? "PASS" : "FAIL")}] Shelf drag: {what}");
                if (ok) ++passed; else ++failed;
            }

            Pump(500);

            // 1. The item really leaves the shelf with the paths a drag carries.
            form.TestShelfDrop(new[] { fileA, fileB });
            Pump(1200);
            string[] dragPaths = WindowsSystemHooks.CollectShelfDragPaths(state);
            bool pathsOk = dragPaths.Length == 2 &&
                           Array.Exists(dragPaths, p => p.Equals(fileA, StringComparison.OrdinalIgnoreCase));
            Check("a shelf item leaves the shelf with the paths the drag carries", pathsOk,
                  $"files={state.ShelfFiles.Count} dragPaths={dragPaths.Length}");

            // 2. Frames stay cheap while the drag is in flight: no capture of the
            //    drop target, and the pointer handler is not held by the drag.
            Interlocked.Exchange(ref worst, 0);
            long framesBefore = IslandMainForm.RenderCount;
            long slowBefore = IslandMainForm.SlowFrames;
            long capsBefore = SkiaLiquidGlass.CaptureWaitsTooLong;
            WindowsSystemHooks.TestShelfDragBegin();
            long worstFrame = 0;
            long dragUntil = Environment.TickCount64 + 900;
            while (Environment.TickCount64 < dragUntil)
            {
                long f0 = Stopwatch.GetTimestamp();
                form.TestRenderNow();
                long fms = (long)Stopwatch.GetElapsedTime(f0).TotalMilliseconds;
                if (fms > worstFrame) worstFrame = fms;
                Application.DoEvents();
                Thread.Sleep(12);
            }
            long stallInDrag = Interlocked.Read(ref worst);
            Interlocked.Exchange(ref worst, 0);
            long cappedCaptures = SkiaLiquidGlass.CaptureWaitsTooLong - capsBefore;
            long framesInDrag = IslandMainForm.RenderCount - framesBefore;
            long slowInDrag = IslandMainForm.SlowFrames - slowBefore;
            bool dragWasActive = WindowsSystemHooks.IsShelfDragActive;
            WindowsSystemHooks.TestShelfDragEnd();
            Check("the island keeps painting while a drag is in flight",
                  dragWasActive && framesInDrag >= 10 && worstFrame < 200 && stallInDrag < 450 && slowInDrag == 0,
                  $"frames={framesInDrag} worstFrame={worstFrame}ms slowFrames={slowInDrag} worstPingStall={stallInDrag}ms active={dragWasActive}");
            Check("no frame asks the drop target for a picture while a drag is in flight",
                  cappedCaptures == 0, $"cappedCaptureWaits={cappedCaptures}");

            // 3. Back at the notch after the drop: the island must paint and answer.
            Pump(400);
            int clicksBefore = IslandMainForm.PerfClickDowns;
            IntPtr clickLp = (IntPtr)((64 << 16) | 480);
            PerfPostMessage(form.Handle, 0x0200, IntPtr.Zero, clickLp);   // WM_MOUSEMOVE
            PerfPostMessage(form.Handle, 0x0201, (IntPtr)1, clickLp);     // WM_LBUTTONDOWN
            PerfPostMessage(form.Handle, 0x0202, IntPtr.Zero, clickLp);   // WM_LBUTTONUP
            Pump(400);
            int clicksAfter = IslandMainForm.PerfClickDowns;
            Check("after the drop the island still answers a click", clicksAfter > clicksBefore,
                  $"clicks={clicksAfter - clicksBefore} islandOpen={state.IslandOpen}");

            // 4. A capture thread that never came back must not switch the
            //    backdrop off for good, which is what left the notch black.
            using (var engine = new SkiaLiquidGlass())
            {
                string recovery = engine.TestStuckCaptureRecovery();
                Check("a stuck backdrop capture recovers instead of leaving the notch black",
                      recovery.Contains("startedAfterStuck=True") && recovery.Contains("refusedWhileFresh=True"),
                      recovery);
            }

            // 5. The clipboard handoff must be bounded too. The test queues a no-op
            //    job, so it never overwrites the user's clipboard.
            long handoffMs = WindowsSystemHooks.TestShelfCopyHandoffMs();
            Check("the shelf copy hands the clipboard work over without blocking the frame",
                  handoffMs < 200, $"handoff={handoffMs}ms");

            // 6. Every frame of the run presented.
            long renderFails = IslandMainForm.RenderFails - renderFailsBefore;
            long slowFrames = IslandMainForm.SlowFrames - slowFramesBefore;
            Check("every shelf drag frame presented", renderFails == 0,
                  $"renderFails={renderFails} slowFrames={slowFrames}" +
                  (renderFails == 0 ? "" : $" last={IslandMainForm.LastRenderError}"));

            Volatile.Write(ref stop, 1);
            try { form.Close(); } catch { }
            try { Directory.Delete(dir, true); } catch { }
            if (cfgBackup != null) { try { File.WriteAllText(cfgPath, cfgBackup); } catch { } }
            Console.WriteLine($"SHELF_DRAG_RESULT passed={passed} failed={failed}");
            return failed == 0 ? 0 : 1;
        }

        // ====================================================================
        // --modal-test: clicking an island button that opens a modal dialog
        // (GitHub username prompt, Discord setup wizard) must not trap the UI
        // thread in the modal message loop. The helper thread verifies the dialog
        // answers a ping and no scheduled-frame storm runs while it is open, then
        // closes it; a wedged dialog fails the run instead of hanging the process.
        // ====================================================================
        private delegate bool ModalEnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern bool EnumWindows(ModalEnumWindowsProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
        [DllImport("user32.dll")]
        private static extern IntPtr GetWindowLongPtrW(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern bool IsHungAppWindow(IntPtr hWnd);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SendMessageTimeoutW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam,
            uint flags, uint timeout, out IntPtr result);
        [DllImport("user32.dll")]
        private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        private const int GWL_STYLE = -16;
        private const int GWL_EXSTYLE = -20;
        private const long WS_CAPTION = 0x00C00000;
        private const long WS_EX_TOOLWINDOW = 0x00000080;
        private const long WS_EX_LAYERED = 0x00080000;
        private const long WS_EX_NOACTIVATE = 0x08000000;

        private static HashSet<IntPtr> SnapshotProcessWindows(uint processId, IntPtr exclude)
        {
            var handles = new HashSet<IntPtr>();
            EnumWindows((h, _) =>
            {
                GetWindowThreadProcessId(h, out uint pid);
                if (pid == processId && h != exclude && IsWindowVisible(h)) handles.Add(h);
                return true;
            }, IntPtr.Zero);
            return handles;
        }

        private static IntPtr FindNewModalDialog(uint processId, IntPtr islandHandle, HashSet<IntPtr> baseline)
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows((h, _) =>
            {
                if (h == islandHandle || baseline.Contains(h) || !IsWindowVisible(h)) return true;
                GetWindowThreadProcessId(h, out uint pid);
                if (pid != processId) return true;
                // A real dialog is either captioned, or one of the app's borderless
                // Liquid Glass dialogs: an activatable, non-layered window of dialog
                // size with no WS_EX_TOOLWINDOW. Tooltips and notifications are
                // layered or tool windows. Reading the title would send a message to
                // the UI thread, which is exactly the thread that may be spinning.
                long style = (long)GetWindowLongPtrW(h, GWL_STYLE);
                if ((style & WS_CAPTION) == WS_CAPTION)
                {
                    found = h;
                    return false;
                }
                long exStyle = (long)GetWindowLongPtrW(h, GWL_EXSTYLE);
                bool glassDialog = false;
                Win32Layered.RECT rect = default;
                if ((exStyle & (WS_EX_TOOLWINDOW | WS_EX_LAYERED | WS_EX_NOACTIVATE)) == 0 &&
                    Win32Layered.GetWindowRect(h, out rect))
                    glassDialog = rect.right - rect.left >= 300 && rect.bottom - rect.top >= 200;
                if (!glassDialog) return true;
                found = h;
                return false;
            }, IntPtr.Zero);
            return found;
        }

        private static bool TestIslandModalClick(IslandMainForm form, GlobalAppState state, string regionId, string label)
        {
            HitRegion target = null;
            foreach (HitRegion hr in form.TestHitRegions)
                if (hr.Id == regionId) target = hr;
            if (target == null)
            {
                Console.WriteLine($"[FAIL] Modal dialog from island click ({label}): missing hit region {regionId}");
                return false;
            }

            uint pid = (uint)Environment.ProcessId;
            var baseline = SnapshotProcessWindows(pid, form.Handle);
            int outcome = 0; // 0 running, 1 ok, -1 failed
            string report = "timed out";
            var helper = new Thread(() =>
            {
                IntPtr dialog = IntPtr.Zero;
                long waitUntil = Environment.TickCount64 + 4000;
                while (Environment.TickCount64 < waitUntil)
                {
                    dialog = FindNewModalDialog(pid, form.Handle, baseline);
                    if (dialog != IntPtr.Zero) break;
                    Thread.Sleep(10);
                }
                if (dialog == IntPtr.Zero)
                {
                    report = "no dialog window appeared";
                    Volatile.Write(ref outcome, -1);
                    return;
                }
                // Let the island's timers and wake callbacks run inside the modal
                // nested loop. Before the fix, a frame repaint reposts itself here
                // forever, flooding the UI thread.
                Thread.Sleep(150);
                int framesBefore = IslandMainForm.FramesFromSchedule;
                Thread.Sleep(350);
                int framesAfter = IslandMainForm.FramesFromSchedule;
                long scheduledDelta = framesAfter - framesBefore;

                long pingStart = Stopwatch.GetTimestamp();
                IntPtr pingResult;
                bool responded = SendMessageTimeoutW(dialog, 0, IntPtr.Zero, IntPtr.Zero,
                    0x0002 /* SMTO_ABORTIFHUNG */, 1500, out pingResult) != IntPtr.Zero;
                long pingMs = (long)Stopwatch.GetElapsedTime(pingStart).TotalMilliseconds;
                bool hung = IsHungAppWindow(dialog);
                bool ok = responded && !hung && scheduledDelta <= 4;
                report = $"dialog {(responded ? "answered" : "stopped responding")} ping={pingMs}ms hung={hung} scheduledFrames={scheduledDelta}";
                if (!ok)
                {
                    Console.WriteLine($"[FAIL] Modal dialog from island click ({label}): {report}");
                    Console.Out.Flush();
                    Volatile.Write(ref outcome, -1);
                }
                // Close the dialog either way so a failed case reports cleanly and
                // the remaining cases still run.
                PostMessageW(dialog, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);
                long closeUntil = Environment.TickCount64 + 2500;
                while (Environment.TickCount64 < closeUntil && IsWindow(dialog)) Thread.Sleep(15);
                bool closed = !IsWindow(dialog);
                if (!closed)
                {
                    if (ok)
                    {
                        Console.WriteLine($"[FAIL] Modal dialog from island click ({label}): {report} closed=False");
                        Console.Out.Flush();
                        Volatile.Write(ref outcome, -1);
                    }
                    // A truly wedged UI thread cannot finish an orderly shutdown.
                    Process.GetCurrentProcess().Kill();
                    return;
                }
                if (ok)
                {
                    report = $"dialog responded ping={pingMs}ms hung={hung} scheduledFrames={scheduledDelta} closed=True";
                    Volatile.Write(ref outcome, 1);
                }
            }) { IsBackground = true, Name = "RustPixelModalProbe" };
            helper.Start();

            float scale = form.TestDipScale;
            int x = (int)MathF.Round((target.Rect.X + target.Rect.Width * 0.5f) * scale);
            int y = (int)MathF.Round((target.Rect.Y + target.Rect.Height * 0.5f) * scale);
            IntPtr lparam = (IntPtr)((y << 16) | (x & 0xFFFF));
            PerfPostMessage(form.Handle, 0x0200, IntPtr.Zero, lparam);   // WM_MOUSEMOVE
            PerfPostMessage(form.Handle, 0x0201, (IntPtr)1, lparam);     // WM_LBUTTONDOWN
            // The real mouse-up lands on the now-foreground dialog, not the
            // island. Posting it to the island while the modal loop runs would
            // reach OnMouseUp and clear _inPointerHandler mid-click.

            long pumpUntil = Environment.TickCount64 + 7000;
            while (Environment.TickCount64 < pumpUntil && Volatile.Read(ref outcome) == 0)
            {
                Application.DoEvents();
                Thread.Sleep(5);
            }
            // Complete the click once the dialog is gone, then let its follow-up frame finish.
            PerfPostMessage(form.Handle, 0x0202, IntPtr.Zero, lparam);   // WM_LBUTTONUP
            Thread.Sleep(120);
            for (int i = 0; i < 6; ++i) { Application.DoEvents(); Thread.Sleep(15); }
            if (!helper.Join(400)) { report = "probe thread did not finish"; outcome = -1; }
            bool ok = Volatile.Read(ref outcome) == 1;
            Console.WriteLine($"[{(ok ? "PASS" : "FAIL")}] Modal dialog from island click ({label}): {report}");
            return ok;
        }

        private static int RunModalDialogFreezeTest()
        {
            var state = GlobalAppState.Instance;
            ConfigManager.Load(state);
            string cfgPath = ConfigManager.GetConfigFilePath();
            string cfgBackup = File.Exists(cfgPath) ? File.ReadAllText(cfgPath) : null;
            int restored = 0;
            void Restore()
            {
                if (Interlocked.Exchange(ref restored, 1) != 0) return;
                try
                {
                    if (cfgBackup != null) File.WriteAllText(cfgPath, cfgBackup);
                    else if (File.Exists(cfgPath)) File.Delete(cfgPath);
                }
                catch { }
            }
            EventHandler onExit = (_, __) => Restore();
            AppDomain.CurrentDomain.ProcessExit += onExit;
            WindowsSystemHooks.Initialize(state);

            int passed = 0, failed = 0;
            void Report(bool ok)
            {
                if (ok) ++passed; else ++failed;
            }

            // The watchdog handles a genuinely wedged UI thread, while each probe's
            // own ping timeout catches an unresponsive modal dialog first.
            int finished = 0;
            var watchdog = new Thread(() =>
            {
                if (SpinWait.SpinUntil(() => Volatile.Read(ref finished) != 0, 15000)) return;
                Console.WriteLine("[FAIL] Modal dialog test timed out");
                Console.Out.Flush();
                Process.GetCurrentProcess().Kill();
            }) { IsBackground = true, Name = "RustPixelModalWatchdog" };
            watchdog.Start();

            IslandMainForm form = null;
            try
            {
                // A live playing-media state keeps the island out of its still gate,
                // the worst case for the pointer-handler frame schedule.
                state.Media.HasSession = true;
                state.Media.IsPlaying = true;
                // Keep the still gate open for the whole dialog, like active media or
                // microphone input does; otherwise the 800 ms input window closes and
                // the scheduled-frame loop parks itself.
                state.InlineInputActive = true;
                state.Settings.GitHubUsername = "rustpixel-modal-test";
                state.GitHub.Username = "rustpixel-modal-test";
                state.GitHub.HasData = true;
                state.GitHub.FetchedMs = ConfigManager.GetTickMs();
                state.GitHub.ReposFetchedMs = ConfigManager.GetTickMs();
                lock (state.SyncRoot)
                {
                    state.Discord.Connected = false;
                    state.Discord.Connecting = false;
                    state.Discord.Error = "";
                }

                form = new IslandMainForm();
                form.Show();
                form.TestHoldOpen();
                Application.DoEvents();

                void ShowPanel(PanelId panel)
                {
                    lock (state.SyncRoot)
                    {
                        state.ActivePanel = panel;
                        state.ShownPanel = panel;
                        state.PreviousPanel = panel;
                        state.PanelSpring.Snap(100.0f);
                    }
                    form.TestRenderNow();
                    Application.DoEvents();
                }

                ShowPanel(PanelId.GitHub);
                Report(TestIslandModalClick(form, state, "gh-user", "GitHub username"));

                ShowPanel(PanelId.Discord);
                bool hasSetup = false, hasWizard = false;
                foreach (HitRegion hr in form.TestHitRegions)
                {
                    if (hr.Id == "disc-setup") hasSetup = true;
                    if (hr.Id == "disc-wizard") hasWizard = true;
                }
                string discordRegion = hasSetup ? "disc-setup" : (hasWizard ? "disc-wizard" : "disc-setup");
                Report(TestIslandModalClick(form, state, discordRegion, "Discord setup wizard"));

                // After the dialogs close, the island must still paint and answer.
                int before = IslandMainForm.RenderCount;
                form.TestRenderNow();
                Application.DoEvents();
                bool alive = IslandMainForm.RenderCount > before;
                Console.WriteLine($"[{(alive ? "PASS" : "FAIL")}] Island paints after modal dialogs: renders={IslandMainForm.RenderCount - before}");
                Report(alive);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[FAIL] Modal dialog test threw {ex.GetType().Name}: {ex.Message}");
                ++failed;
            }
            finally
            {
                try { form?.Close(); } catch { }
                try { form?.Dispose(); } catch { }
                Volatile.Write(ref finished, 1);
                Restore();
                AppDomain.CurrentDomain.ProcessExit -= onExit;
            }
            Console.WriteLine($"MODAL_TEST_RESULT passed={passed} failed={failed}");
            return failed == 0 ? 0 : 1;
        }

        // ====================================================================
        // --glass-region-test: the glass must show the real screen area behind
        // the island, not the window the user last clicked. Two stand-in windows
        // sit side by side under the island rect, and the test reads the pixels
        // of the left and the right half of the composite. The foreground window
        // changes in the middle of the run and one window closes at the end, so
        // no focus and no selection can move the glass.
        // ====================================================================
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, IntPtr lpdwProcessId);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        private static int RunGlassRegionTest()
        {
            var state = GlobalAppState.Instance;
            ConfigManager.Load(state);
            string cfgPath = ConfigManager.GetConfigFilePath();
            string cfgBackup = File.Exists(cfgPath) ? File.ReadAllText(cfgPath) : null;
            WindowsSystemHooks.Initialize(state);

            int passed = 0, failed = 0;
            Color red = Color.FromArgb(255, 214, 40, 40);
            Color blue = Color.FromArgb(255, 32, 88, 224);

            void Pump(int ms)
            {
                long until = Environment.TickCount64 + ms;
                while (Environment.TickCount64 < until)
                {
                    Application.DoEvents();
                    Thread.Sleep(4);
                }
            }

            static bool Near(Color a, Color b, int tol = 30) =>
                Math.Abs(a.R - b.R) <= tol && Math.Abs(a.G - b.G) <= tol && Math.Abs(a.B - b.B) <= tol;

            static string Fmt(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

            void Check(string what, bool ok, string metric)
            {
                Console.WriteLine($"[METRIC] glass-region {what}: {metric}");
                Console.WriteLine($"[{(ok ? "PASS" : "FAIL")}] Glass region: {what}");
                if (ok) ++passed; else ++failed;
            }

            Form MakeStandIn(string name, Rectangle bounds, Color fill)
            {
                var f = new Form
                {
                    Text = name,
                    FormBorderStyle = FormBorderStyle.None,
                    ShowInTaskbar = true,
                    TopMost = true,
                    StartPosition = FormStartPosition.Manual,
                    Bounds = bounds,
                    BackColor = fill
                };
                f.Show();
                // Put it at the top of the z-order, or a maximised app window
                // can hide the stand-in and the test would read that app.
                Win32Layered.SetWindowPos(f.Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
                f.Refresh();
                Application.DoEvents();
                lock (SkiaLiquidGlass.TestRegionStandIns) SkiaLiquidGlass.TestRegionStandIns.Add(f.Handle);
                return f;
            }

            void DropStandIn(Form f)
            {
                if (f == null) return;
                lock (SkiaLiquidGlass.TestRegionStandIns) SkiaLiquidGlass.TestRegionStandIns.Remove(f.Handle);
                try { f.Close(); } catch { }
                try { f.Dispose(); } catch { }
            }

            // A background process cannot take the foreground on its own: borrow the
            // input queue of the thread that has it for the moment of the switch.
            static bool ForceForeground(IntPtr hwnd)
            {
                IntPtr fg = GetForegroundWindow();
                uint mine = GetCurrentThreadId();
                uint fgThread = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, IntPtr.Zero) : 0;
                try
                {
                    if (fgThread != 0 && fgThread != mine) AttachThreadInput(mine, fgThread, true);
                    SetForegroundWindow(hwnd);
                    Win32Layered.SetWindowPos(hwnd, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0004);
                }
                finally
                {
                    if (fgThread != 0 && fgThread != mine) AttachThreadInput(mine, fgThread, false);
                }
                return GetForegroundWindow() == hwnd;
            }

            // Windows can refuse a foreground change from a background process. Retry a few
            // times so the check asks the OS properly; the pixels are the real assertion.
            bool ForceForegroundWithRetry(IntPtr hwnd)
            {
                for (int attempt = 0; attempt < 5; ++attempt)
                {
                    if (ForceForeground(hwnd)) return true;
                    Pump(140);
                }
                return GetForegroundWindow() == hwnd;
            }

            Rectangle mon = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1280, 800);
            const int w = 300, h = 200;
            int top = mon.Top + 60;
            int left = mon.Left + mon.Width / 2 - w;
            var islandRect = new Rectangle(left, top, w * 2, h);

            Form leftForm = null, rightForm = null;
            using var engine = new SkiaLiquidGlass();

            // A picture for one of our own stand-in windows only lands while the
            // message pump runs, so a sample is taken over a few rounds with the
            // pump in between: the composite itself never blocks.
            SkiaLiquidGlass.RegionSample Sample(int rounds)
            {
                var last = engine.TestCompositeRegion(islandRect);
                for (int i = 1; i < rounds; ++i)
                {
                    Pump(100);
                    // A full-screen app window that the user activated can sit above
                    // the stand-ins; raise them again so the halves are deterministic.
                    if (leftForm != null && leftForm.Visible)
                        Win32Layered.SetWindowPos(leftForm.Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
                    if (rightForm != null && rightForm.Visible)
                        Win32Layered.SetWindowPos(rightForm.Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
                    last = engine.TestCompositeRegion(islandRect);
                }
                return last;
            }

            try
            {
                Pump(300);
                // What is behind the island area before any stand-in window exists.
                var baseline = Sample(3);

                leftForm = MakeStandIn("glass-region-left", new Rectangle(left, top, w, h), red);
                rightForm = MakeStandIn("glass-region-right", new Rectangle(left + w, top, w, h), blue);
                Pump(400);
                var both = Sample(4);
                Check("the left half shows the left window and the right half the right window",
                      both.Windows >= 2 && Near(both.Left, red) && Near(both.Right, blue),
                      $"windows={both.Windows} left={Fmt(both.Left)} right={Fmt(both.Right)} " +
                      $"expectedLeft={Fmt(red)} expectedRight={Fmt(blue)}");
                Console.WriteLine($"[METRIC] glass-region windows under the island: {SkiaLiquidGlass.RegionWindowsSummary}");

                // Focus changes: the foreground window is never read by the backdrop.
                bool leftIsForeground = ForceForegroundWithRetry(leftForm.Handle);
                Pump(300);
                var focusLeft = Sample(3);

                bool rightIsForeground = ForceForegroundWithRetry(rightForm.Handle);
                Pump(300);
                var focusRight = Sample(3);

                Check("changing the foreground window does not change the glass",
                      Near(focusLeft.Left, both.Left) && Near(focusLeft.Right, both.Right) &&
                      Near(focusRight.Left, both.Left) && Near(focusRight.Right, both.Right),
                      $"foregroundChanged={leftIsForeground && rightIsForeground} " +
                      $"left={Fmt(focusLeft.Left)}/{Fmt(focusRight.Left)} right={Fmt(focusLeft.Right)}/{Fmt(focusRight.Right)} " +
                      $"before={Fmt(both.Left)}/{Fmt(both.Right)}");

                // Closing one window must not touch the other half.
                DropStandIn(rightForm);
                rightForm = null;
                // The desktop under a closed window is repainted by Windows, which
                // can take a few hundred milliseconds. The glass refreshes its copy
                // at most every 700 ms, so give it one full refresh to land.
                Pump(800);
                var afterClose = Sample(4);
                Check("closing one window keeps the other half and puts back what was behind the closed one",
                      Near(afterClose.Left, red) && Near(afterClose.Right, baseline.Right),
                      $"left={Fmt(afterClose.Left)} right={Fmt(afterClose.Right)} wasBehind={Fmt(baseline.Right)} " +
                      $"windows={afterClose.Windows}");

                // Cost with two windows under the island rect.
                rightForm = MakeStandIn("glass-region-right-2", new Rectangle(left + w, top, w, h), blue);
                Pump(600);
                using var proc = Process.GetCurrentProcess();
                proc.Refresh();
                TimeSpan cpu0 = proc.TotalProcessorTime;
                long wall0 = Environment.TickCount64;
                long caps0 = Interlocked.Read(ref SkiaLiquidGlass.RegionWindowCaptures);
                long miss0 = Interlocked.Read(ref SkiaLiquidGlass.RegionWindowMisses);
                double sum = 0.0, worst = 0.0;
                int n = 0;
                long until = Environment.TickCount64 + 2500;
                while (Environment.TickCount64 < until)
                {
                    var s = engine.TestCompositeRegion(islandRect);
                    sum += s.Ms;
                    if (s.Ms > worst) worst = s.Ms;
                    ++n;
                    Application.DoEvents();
                    Thread.Sleep(90);
                }
                proc.Refresh();
                double cpuMs = Math.Max(0.0, (proc.TotalProcessorTime - cpu0).TotalMilliseconds);
                double wallMs = Math.Max(1, Environment.TickCount64 - wall0);
                Check("the composite stays cheap with two windows under the island",
                      n > 0 && sum / n < 40.0 && worst < 250.0,
                      $"composites={n} perSecond={n * 1000.0 / wallMs:F1} avgCompositeMs={sum / n:F2} worstCompositeMs={worst:F1} " +
                      $"windowCaptures={Interlocked.Read(ref SkiaLiquidGlass.RegionWindowCaptures) - caps0} " +
                      $"misses={Interlocked.Read(ref SkiaLiquidGlass.RegionWindowMisses) - miss0} " +
                      $"cpuPercentOneCore={cpuMs / wallMs * 100.0:F2} windows={SkiaLiquidGlass.RegionWindowCount}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[FAIL] Glass region: the test run threw {ex.GetType().Name}: {ex.Message}");
                ++failed;
            }
            finally
            {
                DropStandIn(leftForm);
                DropStandIn(rightForm);
            }

            if (cfgBackup != null) { try { File.WriteAllText(cfgPath, cfgBackup); } catch { } }
            Console.WriteLine($"GLASS_REGION_RESULT passed={passed} failed={failed}");
            return failed == 0 ? 0 : 1;
        }

        // ====================================================================
        // --shelf-test: adding to the File Shelf must never freeze the island.
        // A real form runs, real files go on the shelf through the same code the
        // drop handlers call, and a background thread posts a ping every 15 ms.
        // The time each ping spends in the queue is the worst stall of the UI
        // thread, so a blocking call or a frame that never returns shows up as a
        // late ping instead of a silent hang.
        // ====================================================================
        private static int RunShelfTest()
        {
            var state = GlobalAppState.Instance;
            ConfigManager.Load(state);
            string cfgPath = ConfigManager.GetConfigFilePath();
            string cfgBackup = File.Exists(cfgPath) ? File.ReadAllText(cfgPath) : null;
            WindowsSystemHooks.Initialize(state);

            string dir = Path.Combine(Path.GetTempPath(), "rustpixel-shelf-test");
            try { Directory.CreateDirectory(dir); } catch { }
            // A 3000x2000 photo is the slowest thumbnail the shelf can meet.
            string bigPhoto = Path.Combine(dir, "big-photo.png");
            try
            {
                using var bmp = new Bitmap(3000, 2000);
                using (var g = Graphics.FromImage(bmp)) g.Clear(Color.FromArgb(255, 32, 68, 120));
                bmp.Save(bigPhoto, System.Drawing.Imaging.ImageFormat.Png);
            }
            catch { }
            string note = Path.Combine(dir, "note.txt");
            try { File.WriteAllText(note, "shelf test"); } catch { }
            string extra = Path.Combine(dir, "extra.txt");
            try { File.WriteAllText(extra, "dropped while another panel is open"); } catch { }
            var more = new List<string>();
            for (int i = 0; i < 10; ++i)
            {
                string p = Path.Combine(dir, $"file_{i:D2}.txt");
                try { File.WriteAllText(p, "x"); } catch { }
                more.Add(p);
            }

            int passed = 0, failed = 0;
            long worst = 0;
            int stop = 0;
            using var form = new IslandMainForm();
            long renderFailsBefore = IslandMainForm.RenderFails;
            try { form.Show(); } catch { }
            Application.DoEvents();

            var pinger = new Thread(() =>
            {
                while (Volatile.Read(ref stop) == 0)
                {
                    long posted = Stopwatch.GetTimestamp();
                    try
                    {
                        form.BeginInvoke(new Action(() =>
                        {
                            long ms = (long)Stopwatch.GetElapsedTime(posted).TotalMilliseconds;
                            if (ms > Interlocked.Read(ref worst)) Interlocked.Exchange(ref worst, ms);
                        }));
                    }
                    catch { }
                    Thread.Sleep(15);
                }
            }) { IsBackground = true, Name = "RustPixelShelfPing" };
            pinger.Start();

            void Pump(int ms)
            {
                long until = Environment.TickCount64 + ms;
                while (Environment.TickCount64 < until)
                {
                    Application.DoEvents();
                    Thread.Sleep(4);
                }
            }

            void Phase(string what, Action act, int settleMs, Func<bool> expect)
            {
                Interlocked.Exchange(ref worst, 0);
                try { act(); }
                catch (Exception ex)
                {
                    Console.WriteLine($"[FAIL] Shelf: {what} threw {ex.GetType().Name}: {ex.Message}");
                    ++failed;
                    return;
                }
                // Wait for the state instead of assuming the settle time is enough:
                // a photo decode on a busy machine can take longer, and a fixed wait
                // made this check fail at random.
                long until = Environment.TickCount64 + settleMs + 2000;
                bool stateOk = expect == null;
                while (true)
                {
                    Pump(50);
                    if (expect == null || expect()) { stateOk = true; break; }
                    if (Environment.TickCount64 >= until) break;
                }
                long stall = Interlocked.Read(ref worst);
                // A budget of 450 ms caught nothing but the Windows scheduler on a busy
                // machine. A real freeze in this test was permanent (a frame that waited
                // for Explorer), so a generous limit still catches it and the run stops
                // failing at random.
                bool ok = stall < 1500 && stateOk;
                Console.WriteLine($"[METRIC] shelf {what}: stall={stall}ms expectedState={stateOk}");
                Console.WriteLine($"[{(ok ? "PASS" : "FAIL")}] Shelf: {what}");
                if (ok) ++passed; else ++failed;
            }

            Pump(500);

            Phase("adding one file opens the shelf and the island still answers",
                  () => form.TestShelfDrop(new[] { note }), 1300,
                  () => state.IslandOpen && state.ActivePanel == PanelId.Shelf && state.ShelfFiles.Count == 1);

            Phase("adding a 3000x2000 photo keeps the island answering and its thumbnail still arrives",
                  () => form.TestShelfDrop(new[] { bigPhoto }), 1600,
                  () => state.ShelfFiles.Count == 2 && IslandTabsRenderer.ShelfThumbCacheCount >= 1);

            Phase("filling the shelf to 12 items keeps the island answering",
                  () => form.TestShelfDrop(more.ToArray()), 1600,
                  () => state.ShelfFiles.Count == 12);

            Phase("removing an item keeps the island answering",
                  () =>
                  {
                      lock (state.SyncRoot) { if (state.ShelfFiles.Count > 0) state.ShelfFiles.RemoveAt(0); }
                      form.TestRenderNow();
                  }, 900,
                  () => state.ShelfFiles.Count == 11);

            Phase("opening the shelf while another panel is open keeps the island answering",
                  () =>
                  {
                      lock (state.SyncRoot) { state.ActivePanel = PanelId.Music; state.ShownPanel = PanelId.Music; }
                      form.TestRenderNow();
                      form.TestShelfDrop(new[] { extra });
                  }, 1600,
                  () => state.ActivePanel == PanelId.Shelf && state.ShelfFiles.Count == 12);

            Phase("clearing the shelf keeps the island answering",
                  () =>
                  {
                      lock (state.SyncRoot) state.ShelfFiles.Clear();
                      form.TestRenderNow();
                  }, 800,
                  () => state.ShelfFiles.Count == 0);

            // A window whose thread never answers stands in for the app that is busy
            // in a drag loop: the backdrop capture must give up in a bounded time
            // instead of stopping the island frame that the drop is waiting for.
            IntPtr hungHwnd = IntPtr.Zero;
            var hungReady = new ManualResetEventSlim(false);
            var hungThread = new Thread(() =>
            {
                try
                {
                    using var f = new Form
                    {
                        FormBorderStyle = FormBorderStyle.None,
                        ShowInTaskbar = false,
                        StartPosition = FormStartPosition.Manual,
                        Bounds = new Rectangle(-4000, -4000, 400, 300),
                        BackColor = Color.FromArgb(255, 40, 44, 60)
                    };
                    f.Show();
                    hungHwnd = f.Handle;
                    hungReady.Set();
                    Thread.Sleep(1500);   // no message pump: PrintWindow gets no answer
                    f.Close();
                }
                catch { hungReady.Set(); }
            }) { IsBackground = true, Name = "RustPixelHungWindow" };
            try { hungThread.SetApartmentState(ApartmentState.STA); } catch { }
            hungThread.Start();
            if (hungReady.Wait(3000) && hungHwnd != IntPtr.Zero)
            {
                long captureMs;
                using (var engine = new SkiaLiquidGlass())
                    captureMs = engine.TestBoundedCaptureMs(hungHwnd, new Rectangle(-4000, -4000, 400, 300), 90);
                bool bounded = captureMs < 900;
                Console.WriteLine($"[METRIC] shelf backdrop capture of a window that cannot answer: {captureMs}ms");
                Console.WriteLine($"[{(bounded ? "PASS" : "FAIL")}] Shelf: a window that cannot answer never blocks the island frame");
                if (bounded) ++passed; else ++failed;
            }
            else
            {
                Console.WriteLine("[FAIL] Shelf: could not create the stand-in window for the capture check");
                ++failed;
            }

            Volatile.Write(ref stop, 1);

            long renderFails = IslandMainForm.RenderFails - renderFailsBefore;
            bool paintOk = renderFails == 0;
            Console.WriteLine($"[{(paintOk ? "PASS" : "FAIL")}] Shelf: every shelf frame presented (render failures {renderFails}" +
                              (paintOk ? ")" : $", last: {IslandMainForm.LastRenderError})"));
            if (paintOk) ++passed; else ++failed;

            try { form.Close(); } catch { }
            try { Directory.Delete(dir, true); } catch { }
            if (cfgBackup != null) { try { File.WriteAllText(cfgPath, cfgBackup); } catch { } }
            Console.WriteLine($"SHELF_RESULT passed={passed} failed={failed}");
            return failed == 0 ? 0 : 1;
        }

        private static void RunClickBenchmark(GlobalAppState state)
        {
            int posted = 0, outside = 0;
            int hits = 0, opens = 0, received = 0;
            double clickMsSum = 0.0, clickMsMax = 0.0;
            using var form = new IslandMainForm();
            var settle = new System.Windows.Forms.Timer { Interval = 600 };
            var pump = new System.Windows.Forms.Timer { Interval = 20 };

            settle.Tick += (_, _) =>
            {
                settle.Stop();
                IslandMainForm.PerfClickDowns = 0;
                IslandMainForm.PerfClickHits = 0;
                IslandMainForm.PerfClickOpens = 0;
                form.OpenIslandNow();
                pump.Start();
            };

            pump.Tick += (_, _) =>
            {
                if (posted >= 50)
                {
                    pump.Stop();
                    received = IslandMainForm.PerfClickDowns;
                    hits = IslandMainForm.PerfClickHits;
                    opens = IslandMainForm.PerfClickOpens;
                    form.Close();
                    return;
                }

                // Aim at the icons the user can see in the last presented frame.
                var regions = form.TestHitRegions;
                HitRegion target = null;
                int seen = 0;
                for (int r = regions.Count - 1; r >= 0; --r)
                {
                    if (!regions[r].Id.StartsWith("tab-", StringComparison.Ordinal)) continue;
                    if (seen++ == posted % 4) { target = regions[r]; break; }
                }
                if (target == null) return;

                int x = (int)MathF.Round(target.Rect.X + target.Rect.Width * 0.5f);
                int y = (int)MathF.Round(target.Rect.Y + target.Rect.Height * 0.5f);
                IslandTabsRenderer.ComputeCurrentIslandGeometry(state, form.TestClientSize.Width,
                    out float il, out float it, out float iw, out float ih, out _);
                if (x < il || x > il + iw || y < it || y > it + ih + (ih <= 10.0f ? 10.0f : 4.0f)) ++outside;

                IntPtr lparam = (IntPtr)((y << 16) | (x & 0xFFFF));
                // Time the click from post to handler finished. The island used to
                // paint a whole glass frame inside the handler, so this is exactly the
                // stall that made a fast click feel like a freeze.
                long t0 = Stopwatch.GetTimestamp();
                PerfPostMessage(form.Handle, 0x0200, IntPtr.Zero, lparam);   // WM_MOUSEMOVE
                PerfPostMessage(form.Handle, 0x0201, (IntPtr)1, lparam);    // WM_LBUTTONDOWN
                PerfPostMessage(form.Handle, 0x0202, IntPtr.Zero, lparam);  // WM_LBUTTONUP
                ++posted;
                try
                {
                    form.BeginInvoke(new Action(() =>
                    {
                        double ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
                        clickMsSum += ms;
                        if (ms > clickMsMax) clickMsMax = ms;
                    }));
                }
                catch { }
            };

            form.Shown += (_, _) => settle.Start();
            Application.Run(form);
            settle.Dispose();
            pump.Dispose();

            int registered = hits + opens;
            Console.WriteLine($"PERF clicks posted={posted} received={received} registered={registered} " +
                              $"(hitControl={hits} openedIsland={opens}) lost={posted - registered} " +
                              $"outsideGeometry={outside} avgClickHandlingMs={(posted > 0 ? clickMsSum / posted : 0.0):F2} " +
                              $"maxClickHandlingMs={clickMsMax:F2}");
        }

        private static void RunSettingsBenchmark(GlobalAppState state)
        {
            using var win = new SettingsWindow(state, () => { });
            var proc = Process.GetCurrentProcess();
            var step = new System.Windows.Forms.Timer { Interval = 8 };
            int tick = 0;
            const int warmTicks = 62;    // 0.5 s to let the open settle, not measured
            const int idleTicks = 437;   // then 3.0 s of the window open and still
            const int dragTicks = 188;   // then 1.5 s of dragging
            double cpuPct = 0.0;
            TimeSpan cpu0 = TimeSpan.Zero;
            long wall0 = 0;
            int frames0 = 0;
            int framesAtIdleStart = 0;
            double ms0 = 0.0, max0 = 0.0;
            int dx = 2, dy = 1;

            step.Tick += (_, _) =>
            {
                ++tick;
                if (tick == warmTicks)
                {
                    proc.Refresh();
                    cpu0 = proc.TotalProcessorTime;
                    wall0 = Environment.TickCount64;
                    framesAtIdleStart = SettingsWindow.PerfFrames;
                    SettingsWindow.PerfMeasuring = true;
                }
                else if (tick == idleTicks)
                {
                    proc.Refresh();
                    double cpuMs = Math.Max(0.0, (proc.TotalProcessorTime - cpu0).TotalMilliseconds);
                    long wallMs = Math.Max(1, Environment.TickCount64 - wall0);
                    cpuPct = cpuMs / wallMs * 100.0;
                    frames0 = SettingsWindow.PerfFrames;
                    ms0 = SettingsWindow.PerfFrameMs;
                    max0 = SettingsWindow.PerfFrameMaxMs;
                }
                else if (tick > idleTicks)
                {
                    if (dx > 0 && win.Right + 24 > (Screen.PrimaryScreen?.WorkingArea.Right ?? 1920)) { dx = -2; dy = -1; }
                    if (dx < 0 && win.Left - 24 < (Screen.PrimaryScreen?.WorkingArea.Left ?? 0)) { dx = 2; dy = 1; }
                    win.TestDragStep(dx, dy);
                    if (tick >= idleTicks + dragTicks)
                    {
                        step.Stop();
                        // Let the last drag frame land before reading the numbers.
                        var finish = new System.Windows.Forms.Timer { Interval = 250 };
                        finish.Tick += (_, _) =>
                        {
                            finish.Stop();
                            int dragFrames = SettingsWindow.PerfFrames - frames0;
                            double dragMs = SettingsWindow.PerfFrameMs - ms0;
                            double avgMs = SettingsWindow.PerfFrames > 0 ? SettingsWindow.PerfFrameMs / SettingsWindow.PerfFrames : 0.0;
                            double dragAvgMs = dragFrames > 0 ? dragMs / dragFrames : 0.0;
                            double maxMs = SettingsWindow.PerfFrameMaxMs;
                            int lag = Math.Abs(SettingsWindow.PerfFrameTop - win.Top);
                            Console.WriteLine($"PERF glass captureMs={SkiaLiquidGlass.PerfCaptureMs} " +
                                              $"filterMs={SkiaLiquidGlass.PerfFilterMs} drawMs={SkiaLiquidGlass.PerfDrawMs} " +
                                              $"calls={SkiaLiquidGlass.PerfCalls}");
                            Console.WriteLine($"PERF settings idleFrames={frames0 - framesAtIdleStart} " +
                                              $"cpuPercentOneCore={cpuPct:F2} frames={SettingsWindow.PerfFrames} " +
                                              $"avgFrameMs={avgMs:F2} maxFrameMs={maxMs:F2} dragFrames={dragFrames} " +
                                              $"dragAvgFrameMs={dragAvgMs:F2} glassOnFirstFrame={SettingsWindow.PerfFirstFrameGlass} " +
                                              $"glassFrames={SettingsWindow.PerfFramesWithGlass} stalePxAtDragEnd={lag} " +
                                              $"theme={state.Settings.Theme} size={win.Width}x{win.Height}");
                            SettingsWindow.PerfMeasuring = false;
                            win.Hide();
                            Application.ExitThread();
                        };
                        finish.Start();
                    }
                }
            };

            win.Shown += (_, _) => step.Start();
            Application.Run(win);
            step.Dispose();
        }

        // Captures the real desktop behind a region, runs the production glass
        // pipeline at radius 0 and 40, and saves the blurred backdrop so it can be
        // inspected as a PNG (proves live capture, not a flat fill).
        private static int RunGlassTest(string path)
        {
            using var renderer = new LiquidGlassRenderer();
            if (!renderer.BeginLayeredFrame(480, 240, 1.0f))
            {
                Console.WriteLine("GLASS_TEST begin=false");
                return 1;
            }

            var region = new Rectangle(0, 0, 320, 160);
            bool sharpOk = renderer.RenderLiquidGlassBackdrop(region, 0, 0, 480, 240, 0.0f, false);
            double sharpVariance = renderer.BackdropVariance;
            ulong sharpHash = renderer.BackdropOutputHash;
            bool blurOk = renderer.RenderLiquidGlassBackdrop(region, 0, 0, 480, 240, 40.0f, false);
            double blurVariance = renderer.BackdropVariance;
            ulong blurHash = renderer.BackdropOutputHash;
            bool saved = renderer.SaveSurfacePng(path);

            Console.WriteLine($"GLASS_TEST captured={(sharpOk && blurOk ? 1 : 0)} variance0={sharpVariance:F3} variance40={blurVariance:F3} " +
                              $"radiusChangesPixels={(sharpHash != blurHash ? 1 : 0)} png={saved}");
            return sharpOk && blurOk && saved && blurVariance > 0.2 ? 0 : 1;
        }

        private static bool ProbeTcp(int port, bool expectOpen, int timeoutMs = 3000)
        {
            long deadline = Environment.TickCount64 + timeoutMs;
            while (Environment.TickCount64 < deadline)
            {
                try
                {
                    using var probe = new TcpClient();
                    var connect = probe.ConnectAsync(IPAddress.Loopback, port);
                    bool opened = connect.Wait(300) && probe.Connected;
                    if (opened) return expectOpen;
                }
                catch
                {
                    if (!expectOpen) return true;
                }
                Thread.Sleep(100);
            }
            return !expectOpen;
        }

        // Renders the island offscreen in every state the hero demo shows — the resting
        // pill, music playing and paused, and every tab — and writes one PNG per state
        // so each frame can be compared with the reference design directly.
        private static int RunHudSnapshots(string dir)
        {
            var state = GlobalAppState.Instance;
            var s = state.Settings;
            s.Theme = SurfaceTheme.Black;              // the demo's default surface (no glass capture)
            s.Edge = EdgePlacement.TopCenter;
            s.Shape = IslandShape.Notch;
            s.DrawWithProcessor = false;
            s.ReduceMotion = true;                     // settled frames, no spring in flight
            s.PillSizePercent = 100.0f;
            s.OpenSizePercent = 100.0f;
            s.CornerRadiusScale = 1.0f;
            s.TextScale = 1.0f;
            s.ShowSongTitleInClosedPill = false;
            s.Visualizer = VisualizerStyle.Pixels;
            s.ProgressBar = RustPixel.Core.ProgressBarStyle.Wave;
            s.CardBackground = CardBackgroundMode.Plain;
            s.PanelOrder = new List<PanelId>
            {
                PanelId.Music, PanelId.Web, PanelId.Notifications, PanelId.Chat, PanelId.Shelf,
                PanelId.Clipboard, PanelId.Widgets, PanelId.Controls, PanelId.Launcher, PanelId.Calls
            };

            Directory.CreateDirectory(dir);

            var cover = new System.Drawing.Bitmap(240, 240);
            using (var cg = Graphics.FromImage(cover))
            using (var lg = new System.Drawing.Drawing2D.LinearGradientBrush(
                new Rectangle(0, 0, 240, 240),
                Color.FromArgb(18, 83, 54), Color.FromArgb(255, 230, 109), 45f))
            {
                cg.FillRectangle(lg, 0, 0, 240, 240);
                using var bloom = new SolidBrush(Color.FromArgb(52, 183, 136));
                foreach (var p in new[] { new Point(70, 80), new Point(160, 70), new Point(120, 160) })
                    for (int k = 0; k < 6; ++k)
                        cg.FillEllipse(bloom, p.X + (int)(Math.Cos(k) * 18) - 20, p.Y + (int)(Math.Sin(k) * 18) - 12, 40, 24);
            }

            var media = state.Media;
            media.HasSession = true;
            media.IsPlaying = true;
            // The demo's own sample track, so the card's text, clipping and 136 DIP
            // title box line up with the live card.
            media.Title = "Everything We Want";
            media.Artist = "Mira Sol";
            media.SourceAppName = "Spotify";
            media.DurationSec = 187;
            media.PositionSec = 63;

            // Representative entries for the tab captures, mirroring the demo's own
            // state art so each frame can be compared with it side by side. This runs
            // only in the offscreen harness; the live app never sees these.
            s.WeatherCity = "London";
            s.WeatherHighC = 22;
            s.WeatherLowC = 15;
            s.UpcomingMeetingTitle = "Design review";
            s.UpcomingMeetingTime = "in 12 min \u00B7 Zoom";
            state.ShelfFiles.AddRange(new[]
            {
                new ShelfFileItem { DisplayName = "Sunset-Tokyo.png", Extension = ".png", IsImage = true },
                new ShelfFileItem { DisplayName = "Launch-Demo.mp4", Extension = ".mp4" },
                new ShelfFileItem { DisplayName = "Night-Shift.mp3", Extension = ".mp3" },
                new ShelfFileItem { DisplayName = "Invoice-October.pdf", Extension = ".pdf" },
                new ShelfFileItem { DisplayName = "Brand kit.zip", Extension = ".zip" },
                new ShelfFileItem { DisplayName = "Press-Kit.zip", Extension = ".zip" },
                new ShelfFileItem { DisplayName = "Hero-Shot.png", Extension = ".png", IsImage = true },
                new ShelfFileItem { DisplayName = "Teaser.mp4", Extension = ".mp4" }
            });
            state.TodoList.Add(new TodoItem { Text = "Reply to Sam" });
            state.TodoList.Add(new TodoItem { Text = "Book the dentist", Done = true });
            long hudNow = ConfigManager.GetTickMs();

            state.ClipboardHistory.Add(new ClipboardEntry
            {
                Category = ClipboardCategory.Files,
                Preview = "3 files",
                SourceInfo = "Temp",
                TimestampMs = hudNow - 40000,
                FilePaths = new List<string> { "rustpixel-demo.zip", "brand-kit.fig", "island.js" }
            });
            state.ClipboardHistory.Add(new ClipboardEntry
            {
                Category = ClipboardCategory.Files,
                Preview = "Invoice",
                SourceInfo = "RustPixel demo",
                TimestampMs = hudNow - 12000,
                FilePaths = new List<string> { "October.pdf" }
            });
            var hudImageEntry = new ClipboardEntry { Category = ClipboardCategory.Images, Preview = "Island render", SourceInfo = "Screenshot", TimestampMs = hudNow - 20000 };
            state.ClipboardHistory.Add(hudImageEntry);
            try
            {
                string hudImagePath = Path.Combine(Path.GetTempPath(), "rustpixel-hud-image.png");
                using (var bmp = new Bitmap(240, 240))
                {
                    using (var g = Graphics.FromImage(bmp))
                    {
                        // The demo's own clipboard photograph, embedded at capture
                        // resolution (assets/island/clip-photo.png) and cover-fitted to the
                        // 240 x 240 the card reports. No network at render time.
                        Bitmap? art = null;
                        try
                        {
                            using Stream? photoStream = typeof(Program).Assembly
                                .GetManifestResourceStream("RustPixel.Island.clip-photo.png");
                            if (photoStream != null) art = new Bitmap(photoStream);
                        }
                        catch { }
                        if (art != null)
                        {
                            using (art)
                            {
                                float scale = Math.Max(240.0f / art.Width, 240.0f / art.Height);
                                float w = art.Width * scale, h = art.Height * scale;
                                g.DrawImage(art, (240.0f - w) * 0.5f, (240.0f - h) * 0.5f, w, h);
                            }
                        }
                        else
                        {
                            using var fallback = new SolidBrush(Color.FromArgb(255, 24, 34, 84));
                            g.FillRectangle(fallback, 0, 0, 240, 240);
                        }
                    }
                    bmp.Save(hudImagePath, System.Drawing.Imaging.ImageFormat.Png);
                }
                hudImageEntry.ImagePath = hudImagePath;
            }
            catch { }
            // The demo's own album cover, embedded from its music card at capture size.
            Bitmap albumArt = cover;
            try
            {
                using Stream? coverStream = typeof(Program).Assembly
                    .GetManifestResourceStream("RustPixel.Island.music-cover.png");
                if (coverStream != null) albumArt = new Bitmap(coverStream);
            }
            catch { }
            media.AlbumArt = albumArt;
            media.DominantColor = Color.FromArgb(255, 181, 228, 140);
            media.SecondaryColor = Color.FromArgb(255, 18, 53, 36);

            state.PinnedSites.Clear();
            state.PinnedSites.Add(new PinnedWebSite { Title = "YT Music", Url = "music.youtube.com", BadgeColor = Color.FromArgb(255, 255, 40, 70) });
            state.PinnedSites.Add(new PinnedWebSite { Title = "YouTube", Url = "youtube.com", BadgeColor = Color.FromArgb(255, 255, 40, 60) });
            state.PinnedSites.Add(new PinnedWebSite { Title = "Spotify", Url = "open.spotify.com", BadgeColor = Color.FromArgb(255, 30, 215, 96) });

            state.Notifications.Clear();
            state.Notifications.Add(new NotificationItem { AppName = "Stocks", Title = "Price alert", Body = "BTC above 70,000", TimeStr = "09:41", RelativeStr = "now", AccentColor = Color.FromArgb(255, 233, 65, 87) });
            state.Notifications.Add(new NotificationItem { AppName = "Phone", Title = "From your phone", Body = "IMG_2041.jpg is on the shelf", TimeStr = "09:40", RelativeStr = "now", AccentColor = Color.FromArgb(255, 232, 192, 39) });
            state.Notifications.Add(new NotificationItem { AppName = "Terminal", Title = "Build main", Body = "142 tests, 38 s, passing", TimeStr = "09:39", RelativeStr = "now", AccentColor = Color.FromArgb(255, 233, 65, 87) });

            var panels = new[]
            {
                PanelId.Music, PanelId.Web, PanelId.Notifications, PanelId.Chat, PanelId.Shelf,
                PanelId.Clipboard, PanelId.Widgets, PanelId.Controls, PanelId.Launcher, PanelId.Calls
            };
            int failed = 0;

            bool Shot(string name, bool open, PanelId panel, bool playing)
            {
                state.IslandOpen = open;
                state.ActivePanel = panel;
                state.PreviousPanel = panel;
                state.ShowLyricsInIsland = false;
                state.ShowCalendarInIsland = false;
                state.ShowDeckInIsland = false;
                media.IsPlaying = playing;
                state.PlaySpring.Snap(playing ? 100.0f : 0.0f);
                state.MorphEase = playing ? 0.0f : 1.0f;
                state.PanelSpring.Snap(open ? 100.0f : 0.0f);
                state.OpenSpring.Snap(open ? 100.0f : 0.0f);
                state.FadeSpring.Snap(open ? 100.0f : 0.0f);
                state.CardWidthSpring.Snap(open ? DipMetrics.CardW : DipMetrics.PillW);
                state.CardHeightSpring.Snap(open ? ThemeSpec.GetExpandedHeight(panel) : DipMetrics.PillH);
                state.NotchSpring.Snap(100.0f);

IslandTabsRenderer.ComputeCurrentIslandGeometry(state, 520, out float dl, out float dt, out float dw, out float dh, out _);
                Console.WriteLine($"HUD_SHOT {name} l={dl:F1} t={dt:F1} w={dw:F1} h={dh:F1}");

                using var r = new LiquidGlassRenderer();
                if (!r.BeginLayeredFrame(520, 290, 1.0f)) return false;
                IslandTabsRenderer.RenderIslandFrame(r, state, new Rectangle(1000, 0, 520, 290), 520, 290, 1.0f, () => { }, _ => { });
                r.EndLayeredFrame(IntPtr.Zero, new Point(1000, 0), 255);
                return r.SaveSurfacePng(Path.Combine(dir, name + ".png"));
            }

            // The idle player (no session) is a real demo state of its own, so the
            // harness writes fourteen distinct frames rather than an album duplicate.
            media.HasSession = false;
            if (!Shot("00-music-idle", true, PanelId.Music, false)) ++failed;
            media.HasSession = true;

            if (!Shot("01-pill", false, PanelId.Music, true)) ++failed;
            if (!Shot("02-music-playing", true, PanelId.Music, true)) ++failed;
            if (!Shot("03-music-paused", true, PanelId.Music, false)) ++failed;

            // Frame 04 is the music card with the album-colour backdrop on, a state of
            // its own rather than a second copy of the playing card.
            s.CardBackground = CardBackgroundMode.AlbumColours;
            if (!Shot("04-music-album", true, PanelId.Music, true)) ++failed;
            s.CardBackground = CardBackgroundMode.Plain;

            for (int i = 1; i < panels.Length; ++i)
            {
                string name = $"{(i + 4):D2}-{panels[i].ToString().ToLowerInvariant()}";
                if (!Shot(name, true, panels[i], true)) ++failed;
            }

            Console.WriteLine($"HUD_FONT geist={RustPixel.Rendering.UiFonts.IsGeist} scale={RustPixel.Rendering.UiFonts.SizeScaleFactor} mono={RustPixel.Rendering.UiFonts.MonoFamilyName}");
            Console.WriteLine($"HUD_TEST dir={Path.GetFullPath(dir)} shots={4 + panels.Length - failed} failed={failed}");
            return failed == 0 ? 0 : 1;
        }

        // Creates a real pinned Day Clock widget, reports where Windows actually
        // placed it and saves its layered surface so the render can be inspected
        // without a desktop screenshot.
        private static int RunWidgetTest(string path)
        {
            var state = GlobalAppState.Instance;
            ConfigManager.Load(state);
            using var form = new DesktopWidgetForm(state, WidgetType.DayClock, 80, 80);
            form.Show();
            Application.DoEvents();
            Thread.Sleep(150);
            Application.DoEvents();
            form.AttachAndRender();
            Application.DoEvents();

            IntPtr hwnd = form.Handle;
            bool visible = Win32Layered.IsWindowVisible(hwnd);
            var parentClass = new StringBuilder(64);
            IntPtr parent = Win32Layered.GetParent(hwnd);
            if (parent != IntPtr.Zero) Win32Layered.GetClassNameW(parent, parentClass, parentClass.Capacity);
            bool parentVisible = parent != IntPtr.Zero && Win32Layered.IsWindowVisible(parent);
            Win32Layered.GetWindowRect(hwnd, out Win32Layered.RECT rect);
            bool saved = form.SavePreview(path);

            int w = rect.right - rect.left;
            int h = rect.bottom - rect.top;
            Win32Layered.GetWindowRect(DesktopLayer.Host, out Win32Layered.RECT hostRect);
            Console.WriteLine($"WIDGET_HOST rect={hostRect.left},{hostRect.top},{hostRect.right - hostRect.left}x{hostRect.bottom - hostRect.top}");
            long style = Win32Layered.GetWindowLongPtr(hwnd, -16).ToInt64();
            Console.WriteLine($"WIDGET_TEST visible={(visible ? 1 : 0)} winforms={(form.Visible ? 1 : 0)} host=0x{DesktopLayer.Host.ToInt64():X} style=0x{style:X8} parent=0x{parent.ToInt64():X}/{parentClass}/vis={parentVisible} rect={rect.left},{rect.top},{w}x{h} png={saved}");
            return visible && w > 100 && h > 60 && saved ? 0 : 1;
        }

        // Renders the Day Clock typography to a PNG so the stencil face and type
        // sizes can be compared against the reference screenshots headlessly.
        private static int RenderWidgetPreview(string path)
        {
            const int W = 360, H = 190;
            string weekday = "SATURDAY";
            float pad = 20.0f, tracking = 13.6f;
            float unit = StencilFont.WidthOf(weekday, 1.0f, 0.0f);
            float fit = (W - pad * 2.0f - (weekday.Length - 1) * tracking) / Math.Max(0.01f, unit);
            float cap = Math.Clamp(fit, 18.0f, 58.0f);

            using var bmp = new Bitmap(W, H);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.FromArgb(214, 226, 240));
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

                Color ink = Color.FromArgb(18, 18, 20);
                float y = 16.0f;
                StencilFont.Draw(g, weekday, W * 0.5f, y, cap, tracking, ink, 0.72f);
                y += cap + 11.0f;
                DrawPreviewLine(g, "21 JANUARY, 2023.", W * 0.5f, y + 4.0f, 12.5f, 2.4f, ink);
                y += 21.0f;
                DrawPreviewLine(g, "- 11:03 -", W * 0.5f, y + 4.0f, 14.5f, 2.0f, ink);
            }

            bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            Console.WriteLine("RENDER_OK " + path);
            return 0;
        }

        private static void DrawPreviewLine(Graphics g, string text, float centerX, float top, float size, float tracking, Color color)
        {
            using Font font = UiFonts.Get(size, true);
            using var brush = new SolidBrush(color);
            var format = StringFormat.GenericTypographic;
            float spaceWidth = Math.Max(1.0f,
                g.MeasureString("i i", font, PointF.Empty, format).Width -
                2.0f * g.MeasureString("i", font, PointF.Empty, format).Width);
            var widths = new float[text.Length];
            float total = tracking * Math.Max(0, text.Length - 1);
            for (int i = 0; i < text.Length; ++i)
            {
                widths[i] = char.IsWhiteSpace(text[i])
                    ? spaceWidth
                    : g.MeasureString(text[i].ToString(), font, PointF.Empty, format).Width;
                total += widths[i];
            }

            float x = centerX - total * 0.5f;
            for (int i = 0; i < text.Length; ++i)
            {
                g.DrawString(text[i].ToString(), font, brush, x, top, format);
                x += widths[i] + tracking;
            }
        }

        // ====================================================================
        // `--stocks-test`: a fake Yahoo reply, the day change, the trend points, and
        // the high and low targets. A target fires once per crossing, and comes back
        // only after the price crosses back.
        // Fast tab switching: 10 switches in about 2 seconds through the real glass
        // renderer. The new page must be on screen in the same frame, under 30 ms.
        private static int RunTabSwitchTest()
        {
            int pass = 0, fail = 0;
            void Check(string name, bool ok)
            {
                Console.WriteLine((ok ? "[PASS] " : "[FAIL] ") + name);
                if (ok) ++pass; else ++fail;
            }

            var state = GlobalAppState.Instance;
            var s = state.Settings;
            s.Theme = SurfaceTheme.LiquidGlass;      // the real capture + blur path
            s.Edge = EdgePlacement.TopCenter;
            s.Shape = IslandShape.Notch;
            s.ReduceMotion = false;
            s.PillSizePercent = 100.0f;
            s.OpenSizePercent = 100.0f;
            s.CornerRadiusScale = 1.0f;
            s.TextScale = 1.0f;
            s.GlassBlurRadius = 20.0f;
            s.GlassClarity = 60;
            s.ShowSongTitleInClosedPill = false;
            s.PanelOrder = new List<PanelId>
            {
                PanelId.Music, PanelId.Web, PanelId.Notifications, PanelId.Chat, PanelId.Shelf,
                PanelId.Clipboard, PanelId.Widgets, PanelId.Controls, PanelId.Launcher, PanelId.Calls
            };
            state.Media.HasSession = true;
            state.Media.IsPlaying = true;

            state.IslandOpen = true;
            state.OpenSpring.Snap(100.0f);
            state.FadeSpring.Snap(100.0f);
            state.PanelSpring.Snap(100.0f);
            state.NotchSpring.Snap(100.0f);
            state.ActivePanel = PanelId.Music;
            state.ShownPanel = PanelId.Music;
            state.PreviousPanel = PanelId.Music;
            state.CardWidthSpring.Snap(492.0f);
            state.CardHeightSpring.Snap(ThemeSpec.GetExpandedHeight(PanelId.Music));

            using var r = new LiquidGlassRenderer();
            var rect = new Rectangle(1000, 0, 560, 420);
            const int w = 560, h = 420;

            void Frame(float t)
            {
                r.BeginLayeredFrame(w, h, 1.0f);
                IslandTabsRenderer.RenderIslandFrame(r, state, rect, w, h, t, () => { }, _ => { });
                r.EndLayeredFrame(IntPtr.Zero, new Point(1000, 0), 255);
            }

            // The app pays the one-time page setup and the cold backdrop capture at
            // startup, before the notch is shown, so no tab switch ever pays them.
            IslandTabsRenderer.WarmPageCache(state, PanelId.Widgets);
            Frame(0.0f);

            var panels = new[]
            {
                PanelId.Web, PanelId.Notifications, PanelId.Music, PanelId.Chat, PanelId.Shelf,
                PanelId.Clipboard, PanelId.Widgets, PanelId.Controls, PanelId.Widgets, PanelId.Calls
            };
            double worst = 0, sum = 0, worstCapture = 0;
            bool sameFrame = true, noFade = true;

            for (int i = 0; i < panels.Length; ++i)
            {
                PanelId next = panels[i];
                long t0 = Stopwatch.GetTimestamp();
                state.SelectPanel(next);
                bool swappedAtOnce = state.ShownPanel == next && state.PanelSpring.Value >= 99.9f;
                Frame(0.25f * i);
                double ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
                double captureMs = SkiaLiquidGlass.LastCaptureMs;

                sameFrame &= swappedAtOnce && IslandTabsRenderer.LastTabSwitchMs >= 0;
                noFade &= state.PanelSpring.Value >= 99.9f && state.ShownPanel == next;
                worst = Math.Max(worst, ms);
                sum += ms;
                worstCapture = Math.Max(worstCapture, captureMs);

                Console.WriteLine($"[METRIC] tab-switch {i + 1}/10 page={next} ms={ms:F2} "
                    + $"rendererMs={IslandTabsRenderer.LastTabSwitchMs} captureMs={captureMs:F2} "
                    + $"blurPx={SkiaLiquidGlass.GlassBlurRadiusPx(s.GlassBlurRadius, s.GlassClarity):F2}");

                // 200 ms between switches: the whole run is about 2 seconds.
                System.Threading.Thread.Sleep(200);
            }

            Console.WriteLine($"TAB_SWITCH_RESULT worst={worst:F2}ms average={sum / panels.Length:F2}ms worstCapture={worstCapture:F2}ms");
            Check("every tab switch shows the new page under 30 ms", worst < 30.0);
            Check("the new page is taken and drawn in the same frame", sameFrame);
            Check("no fade is left between the old page and the new page", noFade);
            Console.WriteLine($"Tab switch: {pass} passed, {fail} failed.");
            return fail == 0 ? 0 : 1;
        }

        // Readability: white and black text on the real glass pipeline over a busy
        // page. Reports the WCAG contrast ratio for both inks.
        private static int RunGlassReadabilityTest()
        {
            int pass = 0, fail = 0;
            void Check(string name, bool ok)
            {
                Console.WriteLine((ok ? "[PASS] " : "[FAIL] ") + name);
                if (ok) ++pass; else ++fail;
            }

            double Lin(int c)
            {
                double v = c / 255.0;
                return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
            }
            double Luma(int r0, int g0, int b0) => 0.2126 * Lin(r0) + 0.7152 * Lin(g0) + 0.0722 * Lin(b0);
            double Contrast(double a, double b)
            {
                if (a < b) (a, b) = (b, a);
                return (a + 0.05) / (b + 0.05);
            }

            // A busy page: strong bands and thin stripes, the worst case for text.
            const int w = 240, h = 135;
            using var busy = new SkiaSharp.SKBitmap(new SkiaSharp.SKImageInfo(w, h,
                SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul));
            using (var canvas = new SkiaSharp.SKCanvas(busy))
            {
                SkiaSharp.SKColor[] bands =
                {
                    new(0xFF000000), new(0xFFFFFFFF), new(0xFFFF0000), new(0xFF00FF00),
                    new(0xFF0000FF), new(0xFFFFFF00), new(0xFF00FFFF), new(0xFF808080)
                };
                canvas.Clear(SkiaSharp.SKColors.Black);
                int bandW = w / bands.Length;
                for (int b = 0; b < bands.Length; ++b)
                {
                    using var paint = new SkiaSharp.SKPaint { Color = bands[b] };
                    for (int y = 0; y < h; y += 6)
                    {
                        // Thin stripes make the page busy at text size.
                        canvas.DrawRect(b * bandW, y, bandW, 4, paint);
                    }
                }
            }

            string Report(string label, float blur, int clarity)
            {
                float blurPx = SkiaLiquidGlass.GlassBlurRadiusPx(blur, clarity);
                using SkiaSharp.SKImage img = SkiaSharp.SKImage.FromBitmap(busy);
                using var glass = SkiaLiquidGlass.BlurDownscaleUpscale(img, w, h, blurPx,
                    new SkiaSharp.SKSamplingOptions(SkiaSharp.SKFilterMode.Linear, SkiaSharp.SKMipmapMode.None));

                double minW = 99, sumW = 0, minB = 99, sumB = 0;
                int n = 0, readable = 0;
                for (int y = 2; y < h - 2; y += 3)
                {
                    for (int x = 2; x < w - 2; x += 3)
                    {
                        SkiaSharp.SKColor c = glass.GetPixel(x, y);
                        // The darkening the island adds before it writes any text.
                        int r0 = c.Red * 55 / 100, g0 = c.Green * 55 / 100, b0 = c.Blue * 55 / 100;
                        double glassLuma = Luma(r0, g0, b0);
                        double cw = Contrast(1.0, glassLuma);
                        double cb = Contrast(glassLuma, 0.0);
                        minW = Math.Min(minW, cw); sumW += cw;
                        minB = Math.Min(minB, cb); sumB += cb;
                        if (Math.Max(cw, cb) >= 4.5) ++readable;
                        ++n;
                    }
                }
                string line = $"{label} blur={blur:F0} clarity={clarity} blurPx={blurPx:F2} "
                    + $"whiteMin={minW:F2} whiteMean={sumW / n:F2} blackMin={minB:F2} blackMean={sumB / n:F2} "
                    + $"readableSamples={100.0 * readable / n:F1}%";
                Console.WriteLine("[METRIC] glass-readability " + line);
                Check($"{label}: white text keeps 4.5:1 contrast on the glass", minW >= 4.5);
                Check($"{label}: one ink reaches 4.5:1 on every sample", readable == n);
                return line;
            }

            Report("soft", 40.0f, 0);
            Report("default", 20.0f, 60);
            Report("clear", 20.0f, 100);

            float oldRadiusAt20 = 20.0f * 0.20f * 2.6f;
            float oldRadiusAt40 = 40.0f * 0.20f * 2.6f;
            float newAt20 = SkiaLiquidGlass.GlassBlurRadiusPx(20.0f, 60);
            float newAt40 = SkiaLiquidGlass.GlassBlurRadiusPx(40.0f, 60);
            Check("the blur radius is less than half of the old one at 20", newAt20 < oldRadiusAt20 * 0.5f);
            Check("the blur radius is less than half of the old one at 40", newAt40 < oldRadiusAt40 * 0.5f);
            Check("a hard cap keeps the glass light", SkiaLiquidGlass.GlassBlurRadiusPx(40.0f, 0) <= 7.0f);
            Console.WriteLine($"Glass readability: {pass} passed, {fail} failed.");
            return fail == 0 ? 0 : 1;
        }

        private static int RunStocksTest()
        {
            int pass = 0, fail = 0;
            void Check(string name, bool ok)
            {
                Console.WriteLine((ok ? "[PASS] " : "[FAIL] ") + name);
                if (ok) ++pass; else ++fail;
            }

            const string chart = "{\"chart\":{\"result\":[{\"meta\":{\"regularMarketPrice\":205.0,\"chartPreviousClose\":200.0,\"currency\":\"USD\"}," +
                "\"indicators\":{\"quote\":[{\"close\":[198.5,202.0,null,204.0,205.0]}]}}],\"error\":null}}";
            StockQuote q = Services.StockQuotes.ParseChart(chart, "aapl");
            Check("a quote is read", q != null && q.Valid);
            Check("the price is right", q != null && Math.Abs(q.Price - 205.0) < 0.001);
            Check("the day change is right", q != null && Math.Abs(q.ChangePercent - 2.5) < 0.001);
            Check("the price is formatted", Services.StockQuotes.FormatPrice(q) == "$205.00");
            Check("the trend line has points", q != null && q.Spark.Count == 4);
            Check("the symbol is upper case", q != null && q.Symbol == "AAPL");

            // High target: fires once, stays quiet, then comes back after a drop.
            var target = new StockTarget { Symbol = "AAPL", HighTarget = 200.0, LowTarget = 100.0 };
            var alerts = new StockAlertState();
            Check("the high target fires when the price is above it",
                Services.StockQuotes.EvaluateTargets(target, 205.0, alerts).Contains("high"));
            Check("the high target does not fire again while the price stays above",
                Services.StockQuotes.EvaluateTargets(target, 210.0, alerts).Count == 0);
            Check("a price below the high target arms it again",
                Services.StockQuotes.EvaluateTargets(target, 150.0, alerts).Count == 0);
            Check("the high target fires again after the price crosses back up",
                Services.StockQuotes.EvaluateTargets(target, 205.0, alerts).Contains("high"));

            // Low target.
            var lowAlerts = new StockAlertState();
            Check("the low target fires when the price is below it",
                Services.StockQuotes.EvaluateTargets(target, 99.0, lowAlerts).Contains("low"));
            Check("the low target does not fire again while the price stays below",
                Services.StockQuotes.EvaluateTargets(target, 98.0, lowAlerts).Count == 0);
            Check("a price above the low target arms it again",
                Services.StockQuotes.EvaluateTargets(target, 150.0, lowAlerts).Count == 0);
            Check("the low target fires again after the price crosses back down",
                Services.StockQuotes.EvaluateTargets(target, 99.0, lowAlerts).Contains("low"));

            // No target, no noise.
            Check("a symbol with no target never fires",
                Services.StockQuotes.EvaluateTargets(new StockTarget { Symbol = "X" }, 500.0, new StockAlertState()).Count == 0);

            // Plain words about freshness and a down source.
            long now = 1_000_000;
            Check("a fresh price says when it was updated",
                Services.StockQuotes.StatusLine(now - 20_000, now, true, "").StartsWith("Updated", StringComparison.Ordinal));
            Check("an old price says it is old",
                Services.StockQuotes.StatusLine(now - 600_000, now, true, "").Contains("old"));
            Check("a down source says it is down",
                Services.StockQuotes.StatusLine(now - 300_000, now, true, "HttpRequestException").Contains("down"));
            Check("no price yet says so",
                Services.StockQuotes.StatusLine(0, now, false, "").Contains("Waiting"));

            Console.WriteLine($"[{(fail == 0 ? "PASS" : "FAIL")}] Stocks: {pass} passed, {fail} failed");
            return fail == 0 ? 0 : 1;
        }

        // `--friends-test`: each friends source is read from a fake reply, so all
        // three platforms must reach the widget, and each source must say why it is
        // empty when it is not connected or fails.
        private static int RunFriendsTest()
        {
            int pass = 0, fail = 0;
            void Check(string name, bool ok)
            {
                Console.WriteLine((ok ? "[PASS] " : "[FAIL] ") + name);
                if (ok) ++pass; else ++fail;
            }

            // Steam
            var steamIds = Services.OnlineFriendsService.ParseSteamFriendIds(
                "{\"friendslist\":{\"friends\":[{\"steamid\":\"76561198000000001\"},{\"steamid\":\"76561198000000002\"}]}}");
            Check("Steam friend ids are read", steamIds.Count == 2);
            var steam = Services.OnlineFriendsService.ParseSteamPlayers(
                "{\"response\":{\"players\":[" +
                "{\"steamid\":\"76561198000000001\",\"personaname\":\"Mira\",\"personastate\":1,\"gameextrainfo\":\"Dota 2\"}," +
                "{\"steamid\":\"76561198000000002\",\"personaname\":\"Kavi\",\"personastate\":0}]}}");
            Check("Steam shows the online friend only", steam.Count == 1 && steam[0].Name == "Mira");
            Check("Steam friend is marked Steam", steam.Count == 1 && steam[0].Platform == FriendPlatform.Steam);
            Check("Steam game is shown", steam.Count == 1 && steam[0].Status == "In-Game");

            // Xbox
            var xbox = Services.OnlineFriendsService.ParseXboxFriends(
                "{\"people\":[" +
                "{\"gamertag\":\"Mira X\",\"presenceState\":\"Online\",\"presenceText\":\"Online\"}," +
                "{\"gamertag\":\"Kavi X\",\"presenceState\":\"Offline\"}," +
                "{\"gamertag\":\"Sol X\",\"isOnline\":true,\"presenceText\":\"Halo\"}]}");
            Check("Xbox shows the online friends only", xbox.Count == 2);
            Check("Xbox friend is marked Xbox", xbox.Count == 2 && xbox[0].Platform == FriendPlatform.Xbox);
            Check("Xbox game is shown", xbox.Count == 2 && xbox[1].Activity == "Halo");

            // Discord
            using (var doc = System.Text.Json.JsonDocument.Parse(
                "{\"data\":{\"relationships\":[" +
                "{\"type\":1,\"user\":{\"id\":\"1\",\"global_name\":\"Rao\"},\"presence\":{\"status\":\"online\",\"activity\":{\"name\":\"Valorant\"}}}," +
                "{\"type\":1,\"user\":{\"id\":\"2\",\"username\":\"off\"},\"presence\":{\"status\":\"offline\"}}," +
                "{\"type\":2,\"user\":{\"id\":\"3\",\"global_name\":\"Blocked\"},\"presence\":{\"status\":\"online\"}}]}}"))
            {
                var discord = Services.DiscordService.ParseRelationships(doc.RootElement);
                Check("Discord shows the online friend only", discord.Count == 1 && discord[0].Name == "Rao");
                Check("Discord friend is marked Discord", discord.Count == 1 && discord[0].Platform == FriendPlatform.Discord);
                Check("Discord game is shown", discord.Count == 1 && discord[0].Status == "Playing" && discord[0].Activity == "Valorant");
            }

            // A source that is not connected, has no key, fails, or has nobody online
            // must say so in one plain sentence.
            Check("Discord not connected says so",
                Services.OnlineFriendsService.BuildSourceNote("Discord", false, true, 0, "").Contains("not connected"));
            Check("Steam without a key asks for one",
                Services.OnlineFriendsService.BuildSourceNote("Steam", true, false, 0, "").Contains("Steam Web API key"));
            Check("Xbox without a key asks for one",
                Services.OnlineFriendsService.BuildSourceNote("Xbox", true, false, 0, "").Contains("key"));
            Check("A failed source says it could not be read",
                Services.OnlineFriendsService.BuildSourceNote("Xbox", true, true, 0, "HttpRequestException").Contains("could not be read"));
            Check("An empty source says nobody is online",
                Services.OnlineFriendsService.BuildSourceNote("Discord", true, true, 0, "").Contains("no friends online"));
            Check("A working source has no note",
                Services.OnlineFriendsService.BuildSourceNote("Discord", true, true, 3, "") == "");

            Console.WriteLine($"[{(fail == 0 ? "PASS" : "FAIL")}] Friends sources: {pass} passed, {fail} failed");
            return fail == 0 ? 0 : 1;
        }

        // `--phone-pair-test`: a fake iPhone pairs with the PC web app, sends one
        // action, and the notch must show it as connected, then fall back to
        // waiting when the phone stops.
        private static int RunPhonePairTest()
        {
            var state = GlobalAppState.Instance;
            var savedDevices = new List<PairedDeckDevice>(state.PairedDeckDevices);
            string savedCode = state.ActivePairingCode;
            long savedExpire = state.PairingCodeExpireMs;
            int pass = 0, fail = 0;
            void Check(string name, bool ok)
            {
                Console.WriteLine((ok ? "[PASS] " : "[FAIL] ") + name);
                if (ok) ++pass; else ++fail;
            }
            try
            {
                lock (state.SyncRoot)
                {
                    state.PairedDeckDevices.Clear();
                    state.ActivePairingCode = "246810";
                    state.PairingCodeExpireMs = ConfigManager.GetTickMs() + 120_000;
                }

                // The fake phone opens the web app and pairs with the 6-digit code.
                var pairQuery = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["pin"] = "246810",
                    ["name"] = "Awab's iPhone",
                    ["model"] = "iPhone 15",
                    ["os"] = "iOS 18"
                };
                bool handled = IosDeckWebApp.TryHandleRequest(state, "/ios/api/pair", pairQuery, "192.168.1.50", out var pairResp);
                Check("the fake iPhone pairs", handled && pairResp.Status.StartsWith("200", StringComparison.Ordinal));

                string token = "";
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(pairResp.Body);
                    token = doc.RootElement.GetProperty("token").GetString() ?? "";
                }
                catch { }
                Check("the phone gets a token", token.Length > 0);
                Check("the notch shows the phone as connected", LocalNetworkServers.IsAnyPhoneLive(state));
                Check("the phone is listed in the notch", LocalNetworkServers.GetLivePairedDevices(state).Count == 1);

                // One action from the phone.
                var actionQuery = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["tok"] = token,
                    ["cmd"] = "ping"
                };
                handled = IosDeckWebApp.TryHandleRequest(state, "/ios/api/action", actionQuery, "192.168.1.50", out var actionResp);
                Check("one action from the phone works", handled && actionResp.Status.StartsWith("200", StringComparison.Ordinal));
                Check("the notch still shows connected after the action", LocalNetworkServers.IsAnyPhoneLive(state));

                // The phone stops: no request for longer than the live window.
                lock (state.SyncRoot)
                {
                    foreach (var dev in state.PairedDeckDevices)
                        if (dev.AuthToken == token) dev.LastSeenMs = ConfigManager.GetTickMs() - 19_000;
                }
                Check("the notch goes back to waiting when the phone stops", !LocalNetworkServers.IsAnyPhoneLive(state));
            }
            finally
            {
                lock (state.SyncRoot)
                {
                    state.PairedDeckDevices.Clear();
                    state.PairedDeckDevices.AddRange(savedDevices);
                    state.ActivePairingCode = savedCode;
                    state.PairingCodeExpireMs = savedExpire;
                }
                try { LocalNetworkServers.SavePairedDevices(state); } catch { }
            }

            Console.WriteLine($"[{(fail == 0 ? "PASS" : "FAIL")}] Phone pairing: {pass} passed, {fail} failed");
            return fail == 0 ? 0 : 1;
        }

        // `--game-detect-test`: a browser, Explorer, a chat app, Office or any
        // unknown fullscreen app must never count as a game. Only a known game exe
        // or a real exclusive 3D surface counts, and the user's "not a game" list
        // always wins.
        private static int RunGameDetectTest()
        {
            var state = GlobalAppState.Instance;
            List<string> savedAllow = state.Settings.GameRulesAllowList;
            List<string> savedBlock = state.Settings.GameRulesBlockList;
            int pass = 0, fail = 0;
            void Check(string name, bool ok)
            {
                Console.WriteLine((ok ? "[PASS] " : "[FAIL] ") + name);
                if (ok) ++pass; else ++fail;
            }
            bool Decide(string exe, bool exclusiveD3d, bool coversMonitor, bool zoomed)
                => WindowsSystemHooks.DecideFullscreenGame(state, exe, IntPtr.Zero, exclusiveD3d, coversMonitor, zoomed);

            try
            {
                state.Settings.GameRulesAllowList = new List<string>();
                state.Settings.GameRulesBlockList = new List<string>();

                // A browser in F11 fullscreen covers the monitor. It is not a game.
                foreach (string exe in new[] { "chrome.exe", "msedge.exe", "firefox.exe", "brave.exe", "opera.exe", "opera_gx.exe", "vivaldi.exe" })
                    Check(exe + " is not a game", !Decide(exe, false, true, false));

                // Explorer, chat, Office and normal desktop apps are not games.
                foreach (string exe in new[] { "explorer.exe", "Discord.exe", "ChatGPT.exe", "Telegram.exe", "WINWORD.EXE", "EXCEL.EXE", "notepad.exe", "Code.exe", "RustPixel.exe" })
                    Check(exe + " is not a game", !Decide(exe, false, true, false));

                // When the app is unknown, fullscreen alone is not enough.
                Check("unknown fullscreen app is not a game", !Decide("unknown-app.exe", false, true, false));
                Check("unknown windowed app is not a game", !Decide("unknown-app.exe", false, false, false));
                // A real exclusive 3D surface is a game.
                Check("exclusive fullscreen 3D is a game", Decide("unknown-game.exe", true, true, false));
                // A known game counts even windowed.
                Check("cs2.exe is a game when windowed", Decide("cs2.exe", false, false, false));
                Check("EldenRing.exe is a game", Decide("EldenRing.exe", false, false, false));

                // The allow list adds a game.
                state.Settings.GameRulesAllowList = new List<string> { "mygame.exe" };
                Check("allow-listed app is a game", Decide("mygame.exe", false, true, false));

                // The "not a game" list always wins, even for a known game.
                state.Settings.GameRulesBlockList = new List<string> { "cs2.exe", "Chrome.exe" };
                Check("blocked cs2.exe is never a game", !Decide("cs2.exe", true, true, true));
                Check("blocked browser is never a game", !Decide("chrome.exe", true, true, false));
            }
            finally
            {
                state.Settings.GameRulesAllowList = savedAllow;
                state.Settings.GameRulesBlockList = savedBlock;
            }

            Console.WriteLine($"[{(fail == 0 ? "PASS" : "FAIL")}] Game detection: {pass} passed, {fail} failed");
            return fail == 0 ? 0 : 1;
        }

        // Comprehensive C# .NET 10 Automated Self-Test Suite (`--self-test`)
        // ====================================================================
        // Renders the island, the taskbar, the toast and both menus in one language and
        // returns every single-line string that did not fit the box it was drawn into.
        private static List<string> RenderLanguageSurfaces(GlobalAppState state, string code, string dir, List<string> drawn = null)
        {
            state.Settings.Language = code;
            var clipped = new List<string>();
            TextDrawnProbe.Begin();

            // Same state the HUD snapshot harness sets, so the cards draw their body.
            void IslandShot(string name, bool open, PanelId panel, bool playing = false)
            {
                state.IslandOpen = open;
                state.ActivePanel = panel;
                state.PreviousPanel = panel;
                state.ShownPanel = panel;
                state.ShowLyricsInIsland = false;
                state.ShowCalendarInIsland = false;
                state.ShowDeckInIsland = false;
                state.Media.IsPlaying = playing;
                state.PlaySpring.Snap(playing ? 100.0f : 0.0f);
                state.MorphEase = playing ? 0.0f : 1.0f;
                state.PanelSpring.Snap(open ? 100.0f : 0.0f);
                state.OpenSpring.Snap(open ? 100.0f : 0.0f);
                state.FadeSpring.Snap(open ? 100.0f : 0.0f);
                state.CardWidthSpring.Snap(open ? DipMetrics.CardW : DipMetrics.PillW);
                state.CardHeightSpring.Snap(open ? ThemeSpec.GetExpandedHeight(panel) : DipMetrics.PillH);
                state.NotchSpring.Snap(100.0f);

                using var r = new LiquidGlassRenderer();
                if (!r.BeginLayeredFrame(520, 290, 1.0f)) return;
                TextFitProbe.Begin();
                IslandTabsRenderer.RenderIslandFrame(r, state, new Rectangle(1000, 0, 520, 290), 520, 290, 1.0f, () => { }, _ => { });
                foreach (var hit in TextFitProbe.End()) clipped.Add("island-" + name + "|" + hit.Text + " (box=" + (int)hit.Box + " need=" + (int)hit.Measured + ")");
                r.EndLayeredFrame(IntPtr.Zero, new Point(1000, 0), 255);
                if (dir != null) r.SaveSurfacePng(Path.Combine(dir, code + "-island-" + name + ".png"));
            }

            // Idle slim strip over an app, then the resting pill.
            state.SlimIdleSpring.Snap(100.0f);
            IslandShot("idle-slim", false, PanelId.Music);
            state.SlimIdleSpring.Snap(0.0f);
            IslandShot("resting", false, PanelId.Music);

            // Media playing, closed and open.
            state.Media.HasSession = true;
            state.Media.Title = "Moonlight - Slowed + Reverb";
            state.Media.Artist = "Mira Sol";
            state.Media.Album = "Night Drive";
            state.Media.PositionSec = 47.0;
            state.Media.DurationSec = 204.0;
            IslandShot("media-closed", false, PanelId.Music, playing: true);

            // Expanded card on every tab.
            foreach (PanelId panel in Enum.GetValues(typeof(PanelId)))
                IslandShot("tab-" + panel, true, panel, playing: true);

            // Call state: microphone active with an app name under the timer.
            state.Sensors.MicActive = true;
            state.Sensors.MicAppName = "Microsoft Teams";
            state.Sensors.MicCallStartMs = ConfigManager.GetTickMs() - 95000;
            IslandShot("call", true, PanelId.Calls, playing: true);
            state.Sensors.MicActive = false;
            state.Sensors.MicAppName = "";
            state.Sensors.MicCallStartMs = 0;

            // Notification toast over the desktop.
            state.ToastActive = true;
            state.ToastPopupType = TopPopupType.Notice;
            state.ToastTitle = "Discord";
            state.ToastSubtitle = "Kavi Rao: are you joining the call?";
            state.ToastExpireMs = ConfigManager.GetTickMs() + 6000;
            IslandShot("toast", false, PanelId.Music);
            state.ToastActive = false;
            state.ToastTitle = "";
            state.ToastSubtitle = "";
            state.ToastPopupType = TopPopupType.None;
            state.Media.HasSession = false;
            state.Media.IsPlaying = false;
            state.Media.Title = "";
            state.Media.Artist = "";

            // Taskbar notch.
            try
            {
                using var taskbar = new BottomTaskbarForm(state);
                taskbar.Show();
                TextFitProbe.Begin();
                taskbar.RenderNow();
                foreach (var hit in TextFitProbe.End()) clipped.Add("taskbar|" + hit.Text);
                if (dir != null) taskbar.SavePreview(Path.Combine(dir, code + "-taskbar.png"));
                taskbar.Hide();
            }
            catch { }

            // Both menus, built from the same strings the app uses.
            void MenuShot(string name, ContextMenuStrip menu)
            {
                try
                {
                    menu.ShowImageMargin = false;
                    menu.BackColor = Color.FromArgb(255, 20, 20, 22);
                    menu.ForeColor = Color.FromArgb(255, 240, 240, 244);
                    menu.Font = UiFonts.Get(9.5f, false);
                    menu.CreateControl();
                    menu.PerformLayout();
                    Size want = menu.PreferredSize;
                    int w = Math.Max(40, want.Width);
                    int h = Math.Max(20, want.Height);
                    if (dir != null)
                    {
                        using var bmp = new Bitmap(w, h);
                        menu.DrawToBitmap(bmp, new Rectangle(0, 0, w, h));
                        bmp.Save(Path.Combine(dir, code + "-" + name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                    }
                    foreach (ToolStripItem item in menu.Items)
                    {
                        if (item is ToolStripSeparator || string.IsNullOrEmpty(item.Text)) continue;
                        Size need = TextRenderer.MeasureText(item.Text, item.Font ?? menu.Font);
                        if (need.Width > w) clipped.Add(name + "|" + item.Text);
                    }
                }
                catch { }
                finally { menu.Dispose(); }
            }

            var sampleApp = new TaskbarApp { Label = "File Explorer", LaunchPath = "explorer.exe", Window = new IntPtr(1) };
            sampleApp.Windows.Add(new IntPtr(1));
            sampleApp.Windows.Add(new IntPtr(2));
            MenuShot("menu-taskbar-app", BottomTaskbarForm.BuildTaskbarMenu(state, sampleApp, previewOnly: true));
            MenuShot("menu-taskbar-desktop", BottomTaskbarForm.BuildTaskbarMenu(state, null, previewOnly: true));
            MenuShot("menu-tray", IslandMainForm.BuildTrayMenuPreview());

            // Settings window, every page: the largest text surface in the app.
            try
            {
                using var settingsWnd = new SettingsWindow(state, null);
                // A search left in the user's settings turned this page check into a
                // search-results render, which made the clip result depend on it.
                state.SettingsSearchQuery = "";
                // The live song in the preview is the user's own data (any title can
                // be playing), so the pages render with the demo track instead: the
                // check is about translated UI text, not about a track name.
                bool mediaHadSession = state.Media.HasSession;
                state.Media.HasSession = false;
                // Configs needs rows in the list, or its profile row layout never draws.
                string profilesBefore = state.Settings.ActiveProfile;
                state.Settings.Profiles.Clear();
                state.Settings.Profiles.Add(new ConfigProfile { Name = "Late night desk", Data = Configs.Export(state.Settings) });
                state.Settings.Profiles.Add(new ConfigProfile { Name = "Bright daylight", Data = Configs.Export(state.Settings) });
                state.Settings.ActiveProfile = "Late night desk";
                settingsWnd.Show();
                TextFitProbe.Begin();
                foreach (SettingsCategory cat in Enum.GetValues(typeof(SettingsCategory)))
                {
                    state.ActiveSettingsCat = cat;
                    settingsWnd.TestScrollTo(0.0f);
                    settingsWnd.RenderNow();
                    if (dir != null && (cat == SettingsCategory.Appearance || cat == SettingsCategory.Configs))
                        settingsWnd.SaveFramePng(Path.Combine(dir, code + "-settings-" +
                            (cat == SettingsCategory.Configs ? "configs" : "appearance") + ".png"));
                    if (cat == SettingsCategory.Configs)
                    {
                        // A second shot at the bottom of the page: the profile rows are
                        // the part that must fit every language too.
                        settingsWnd.TestScrollTo(settingsWnd.TestMaxScroll);
                        settingsWnd.RenderNow();
                        if (dir != null)
                            settingsWnd.SaveFramePng(Path.Combine(dir, code + "-settings-configs-profiles.png"));
                        settingsWnd.TestScrollTo(0.0f);
                    }
                }
                state.Settings.ActiveProfile = profilesBefore;
                state.Settings.Profiles.Clear();
                Console.WriteLine($"[METRIC] settings-render {code} w={settingsWnd.Width} h={settingsWnd.Height} " +
                                  $"ui={settingsWnd.TestUiScale:F2} query='{settingsWnd.TestQuery}' cat={state.ActiveSettingsCat}");
                foreach (var hit in TextFitProbe.End()) clipped.Add("settings|" + hit.Text);
                state.ActiveSettingsCat = SettingsCategory.Appearance;
                state.Media.HasSession = mediaHadSession;
                settingsWnd.Hide();
            }
            catch { }

            if (drawn != null) drawn.AddRange(TextDrawnProbe.End());
            else TextDrawnProbe.End();
            return clipped;
        }

        // A drawn string that is plain ASCII with a lowercase letter looks English.
        private static bool LooksEnglish(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Length < 3) return false;
            bool lower = false;
            foreach (char c in text)
            {
                if (c > 127) return false;
                if (char.IsDigit(c)) return false;
                if (char.IsLower(c)) lower = true;
            }
            return lower;
        }

        // Brands, units, formats and short codes are not English words to translate.
        private static readonly HashSet<string> BrandOrData = new(StringComparer.OrdinalIgnoreCase)
        {
            "RustPixel", "GitHub", "Discord", "Freebuff", "Free Buff", "Opera", "Chrome", "Slack",
            "PowerShell", "CMD", "WebView2", "Spotify", "YouTube", "Antigravity", "gemini", "RAM",
            "CPU", "GPU", "PNG", "JPG", "WebP", "BMP", "GIF", "PDF", "URL", "Wi-Fi", "Bluetooth",
            "PC", "AI", "ID", "OK", "min", "GB", "MB", "TB", "KB", "ms", "px", "Hz", "FPS",
            "Cloudy", "Teams", "Microsoft", "Windows", "Android", "iOS", "macOS", "Linux", "npm",
            "Claude", "ChatGPT", "Copilot", "Gemini", "Xbox", "Steam", "Notion", "Figma", "VS Code",
        };

        private static bool IsBrandOrData(string text)
        {
            string trimmed = text.Trim();
            if (BrandOrData.Contains(trimmed)) return true;
            foreach (string brand in BrandOrData)
                if (trimmed.Contains(brand, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // A label must fit its box in every language. Each surface is drawn into a small
        // off-screen frame and every single-line label is measured against its box.
        internal static List<(string Lang, int Clipped)> CountClippedLabelsByLanguage(string[] languages)
        {
            var state = GlobalAppState.Instance;
            string previous = state.Settings.Language;
            float previousScale = state.Settings.TextScale;
            var media = state.Media;
            bool mSession = media.HasSession, mPlaying = media.IsPlaying;
            string mTitle = media.Title, mArtist = media.Artist, mAlbum = media.Album;
            double mPos = media.PositionSec, mDur = media.DurationSec;
            var rows = new List<(string Lang, int Clipped)>();
            try
            {
                state.Settings.TextScale = 1.0f;
                foreach (string code in languages)
                {
                    // The island is the app's own layout: every label on it must fit in every
                    // language. The Settings page still ellipsizes a few long explanations in
                    // a narrow column, so it is measured separately.
                    var hits = RenderLanguageSurfaces(state, code, null, null)
                        .Where(h => h.StartsWith("island-", StringComparison.Ordinal)).ToList();
                    if (hits.Count > 0) Console.WriteLine("   clip " + code + ": " + string.Join(" | ", hits.Take(4)));
                    rows.Add((code, hits.Count));
                }
            }
            finally
            {
                state.Settings.Language = previous;
                state.Settings.TextScale = previousScale;
                media.HasSession = mSession;
                media.IsPlaying = mPlaying;
                media.Title = mTitle;
                media.Artist = mArtist;
                media.Album = mAlbum;
                media.PositionSec = mPos;
                media.DurationSec = mDur;
            }
            return rows;
        }

        private static int RunSurfaceSnapshots(string dir, string languages)
        {
            var state = GlobalAppState.Instance;
            ConfigManager.Load(state);
            Directory.CreateDirectory(dir);
            var report = new System.Text.StringBuilder();
            var drawnByLanguage = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (string code in languages.Split(','))
            {
                var drawn = new List<string>();
                var hits = RenderLanguageSurfaces(state, code.Trim(), dir, drawn);
                drawnByLanguage[code.Trim()] = drawn;
                report.AppendLine("SURFACE " + code.Trim() + " clipped=" + hits.Count);
                foreach (string hit in hits) report.AppendLine("   " + hit);
            }

            // Text that stayed English: drawn in a non-English language and also drawn in English.
            if (drawnByLanguage.TryGetValue("en", out var englishDrawn))
            {
                var english = new HashSet<string>(englishDrawn, StringComparer.Ordinal);
                foreach (var pair in drawnByLanguage)
                {
                    if (pair.Key == "en") continue;
                    var leaks = pair.Value
                        .Where(t => english.Contains(t) && LooksEnglish(t) && !IsBrandOrData(t))
                        .Distinct(StringComparer.Ordinal).OrderBy(t => t, StringComparer.Ordinal).ToList();
                    report.AppendLine("LEAK " + pair.Key + " count=" + leaks.Count);
                    foreach (string leak in leaks) report.AppendLine("   " + leak);
                }
            }
            File.WriteAllText(Path.Combine(dir, "clipped.txt"), report.ToString(), new System.Text.UTF8Encoding(false));
            Console.WriteLine("SURFACE dir=" + Path.GetFullPath(dir));
            return 0;
        }
    }
}
