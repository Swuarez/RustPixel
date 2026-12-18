using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RustPixel.Services;

namespace RustPixel.Rendering
{
    // ========================================================================
    // Glass backdrop = the real screen area behind the island.
    //
    // The backdrop used to come from ONE window: the first window in the z-order
    // that overlapped the island rect. That is almost always the window the user
    // last clicked, so with two windows side by side under the notch one half
    // showed the selected window, the other half showed the wallpaper, and the
    // glass switched when the focus changed.
    //
    // Now every visible window that overlaps the island is drawn on top of the
    // wallpaper of that screen, in z-order (top to bottom), each clipped to its
    // own bounds. The foreground window, the selected window and the pointer are
    // never read, so the focus cannot change the glass.
    //
    // - One picture per window from PrintWindow on a worker thread, cached, at
    //   most 240 ms old. A window that does not answer keeps its last good
    //   picture, or the wallpaper, for its own area only.
    // - The z-order scan runs on a 100 ms timer, so no frame captures blindly.
    // ========================================================================
    public sealed partial class SkiaLiquidGlass
    {
        private readonly struct RegionWindow
        {
            public readonly IntPtr Hwnd;
            public readonly Rectangle Bounds;
            public RegionWindow(IntPtr hwnd, Rectangle bounds) { Hwnd = hwnd; Bounds = bounds; }
        }

        private sealed class WindowShot
        {
            public Bitmap Bmp;
            public Rectangle Bounds;
            public long TakenMs;
        }

        private const int RegionScanMs = 100;      // z-order walk and window rects
        private const int ShotMaxAgeMs = 700;      // a picture this old is refreshed
        private const int ShotWaitMs = 90;         // bounded wait on the first frame
        private const int ShotStuckMs = 3000;      // a capture that never came back
        private const int RegionMaxWindows = 8;
        private const int ScreenCopyMinMs = 350;   // never copy faster than this
        private const int ScreenCopyMaxMs = 700;   // a copy older than this is refreshed

        private readonly object _regionLock = new();
        private readonly List<RegionWindow> _regionWindows = new();
        private Rectangle _regionWindowsRect;
        private long _regionScanMs;
        private readonly Dictionary<IntPtr, WindowShot> _regionShots = new();
        private readonly HashSet<IntPtr> _regionShotBusy = new();
        private readonly Dictionary<IntPtr, long> _regionShotStarted = new();
        private readonly List<KeyValuePair<Bitmap, long>> _regionRetired = new();

        // Cost numbers, also read by `--glass-region-test`.
        public static long RegionWindowCaptures;
        public static double RegionCaptureMs;
        // OS ids of the worker threads that ran a capture, so --idle-test can
        // name the threads that burn the CPU.
        public static readonly System.Collections.Concurrent.ConcurrentDictionary<int, byte> CaptureThreadIds = new();
        public static long RegionWindowMisses;
        // One copy of the desktop replaces the per-window pictures. It only
        // works when our own window is hidden from capture, or the island
        // would see itself in its own glass.
        public static bool ScreenCopyEnabled;
        // True while the island is open and still: the glass cannot change, so the
        // backdrop is not copied at all and the last picture stays.
        public static bool BackdropFrozen;
        // Every window shot is taken again on the next composite (tab/app switch).
        private static int _forceFreshRequests;
        private bool _forceFreshThisCap;
        public static void RequestFreshShots() => Interlocked.Increment(ref _forceFreshRequests);
        // Pictures refused because they were a flat white failed capture.
        public static long RegionBlankShots;
        public static bool CaptureExclusionOk;
        public static long ScreenCopyCount;
        public static double ScreenCopyMs;
        private Bitmap _screenCopyBmp;
        private Rectangle _screenCopyRect;
        private long _screenCopyAt;
        private string _screenCopySig = "";
        public static int RegionWindowCount;
        public static string RegionWindowsSummary = "";
        public static double RegionCompositeMs;
        internal static readonly HashSet<IntPtr> TestRegionStandIns = new();

        /// <summary>
        /// Draws the real screen area behind targetRect into the capture buffer:
        /// the wallpaper of that screen, then every window that overlaps the area
        /// in z-order. Returns false when a capture must not run at all, so the
        /// caller keeps its last good frame.
        /// </summary>
        internal bool TryCompositeRegionToCapBits(Rectangle targetRect, int capW, int capH)
        {
            if (_capDc == IntPtr.Zero || targetRect.Width <= 0 || targetRect.Height <= 0) return false;

            // A drag of our own is in flight. The window under the pointer is the
            // drop target and it sits in its own drag loop, so do not ask it for
            // pixels: that wait is what froze the island before.
            // NEVER call PrintWindow or walk windows while a fullscreen game is active:
            // PrintWindow on a DirectX/Vulkan game stalls the GPU swapchain and drops FPS.
            if (RustPixel.Core.GlobalAppState.Instance?.IsFullscreenGameActive == true) return false;
            if (WindowsSystemHooks.IsShelfDragActive) return false;
            if (BackdropFrozen) return true;   // keep the last good picture

            // A tab, app or island change asked for a new picture: take every
            // window shot again and copy the screen again, once.
            _forceFreshThisCap = Interlocked.Exchange(ref _forceFreshRequests, 0) != 0;

            try
            {
                // Always composite only behind-windows (pid != ownPid) via PrintWindow — never BitBlt
                // the live desktop DC, which captures our own layered notch and causes self-blur feedback!
                var windows = CollectRegionWindows(targetRect);
                RegionWindowCount = windows.Count;

                if (windows.Count == 0)
                {
                    // Only the desktop is behind the island. A live wallpaper
                    // renderer (Wallpaper Engine, Lively) sits behind the icons,
                    // so it goes on top of the wallpaper picture.
                    IntPtr liveHwnd = FindLiveWallpaperHwnd(targetRect, out Rectangle liveRect);
                    if (liveHwnd == IntPtr.Zero) return true;
                    return CompositeLiveWallpaperToCapBits(targetRect, liveHwnd, liveRect, capW, capH);
                }

                return CompositeWindowsToCapBits(targetRect, windows, capW, capH);
            }
            catch
            {
                return true;
            }
        }

        // Top-level windows that overlap targetRect, top of the z-order first.
        private List<RegionWindow> CollectRegionWindows(Rectangle targetRect)
        {
            long now = Environment.TickCount64;
            lock (_regionLock)
            {
                if (_regionWindowsRect == targetRect && now - _regionScanMs < RegionScanMs)
                    return new List<RegionWindow>(_regionWindows);

                _regionWindowsRect = targetRect;
                _regionScanMs = now;
                _regionWindows.Clear();

                uint ownPid = (uint)Environment.ProcessId;
                IntPtr cur = GetTopWindow(IntPtr.Zero);
                int guard = 0;
                while (cur != IntPtr.Zero && ++guard < 800 && _regionWindows.Count < RegionMaxWindows)
                {
                    IntPtr next = Win32Layered.GetWindow(cur, 2); // GW_HWNDNEXT
                    if (IsRegionWindow(cur, targetRect, ownPid, out Rectangle wr))
                        _regionWindows.Add(new RegionWindow(cur, wr));
                    cur = next;
                }

                PruneRegionShotsLocked();
                RegionWindowsSummary = DescribeRegionWindowsLocked();
                return new List<RegionWindow>(_regionWindows);
            }
        }

        private static bool IsRegionWindow(IntPtr hwnd, Rectangle targetRect, uint ownPid, out Rectangle bounds)
        {
            bounds = Rectangle.Empty;
            if (!Win32Layered.IsWindowVisible(hwnd) || IsIconic(hwnd) || IsWindowCloaked(hwnd)) return false;

            Win32Layered.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return false;
            if (pid == ownPid)
            {
                // Our own windows are never part of the backdrop, or the island
                // would capture itself. The harness registers its stand-ins.
                lock (TestRegionStandIns)
                    if (!TestRegionStandIns.Contains(hwnd)) return false;
            }

            // Skip tooltips, drop shadows and other floating tool windows.
            if ((Win32Layered.GetWindowLongPtr(hwnd, -20).ToInt64() & 0x00000080L) != 0) return false;

            var cls = new StringBuilder(64);
            Win32Layered.GetClassNameW(hwnd, cls, cls.Capacity);
            string cName = cls.ToString();
            if (cName.Equals("Progman", StringComparison.OrdinalIgnoreCase) ||
                cName.Equals("WorkerW", StringComparison.OrdinalIgnoreCase) ||
                cName.Equals("Shell_TrayWnd", StringComparison.OrdinalIgnoreCase) ||
                cName.Equals("Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase) ||
                cName.Equals("Windows.UI.Core.CoreWindow", StringComparison.OrdinalIgnoreCase) ||
                cName.Equals("SysShadow", StringComparison.OrdinalIgnoreCase) ||
                cName.Equals("tooltips_class32", StringComparison.OrdinalIgnoreCase))
                return false;

            if (!Win32Layered.GetWindowRect(hwnd, out var wr)) return false;
            var r = Rectangle.FromLTRB(wr.left, wr.top, wr.right, wr.bottom);
            if (r.Width < 200 || r.Height < 120) return false;
            if (!r.IntersectsWith(targetRect)) return false;

            bounds = r;
            return true;
        }

        // Which part of the island each window really covers, top of the z-order
        // first. A window that a higher window hides is dropped before any picture
        // is asked for, so a fully covered window costs nothing.
        private static List<(int Index, Rectangle Visible)> BuildRegionPlan(Rectangle targetRect, List<RegionWindow> windows)
        {
            var plan = new List<(int, Rectangle)>(windows.Count);
            var free = new List<Rectangle>(4) { targetRect };
            for (int i = 0; i < windows.Count && free.Count > 0; ++i)
            {
                Rectangle wr = windows[i].Bounds;
                foreach (var cell in free)
                {
                    Rectangle piece = Rectangle.Intersect(cell, wr);
                    if (piece.Width > 0 && piece.Height > 0) plan.Add((i, piece));
                }
                SubtractRect(free, wr);
            }
            return plan;
        }

        private bool CompositeWindowsToCapBits(Rectangle targetRect, List<RegionWindow> windows, int capW, int capH)
        {
            long t0 = Stopwatch.GetTimestamp();
            DisposeRetiredShots();

            var plan = BuildRegionPlan(targetRect, windows);
            if (plan.Count == 0) return true;

            // Kick a picture for every window that is actually visible, then wait a
            // short bounded time only when a window has no picture at all: the first
            // frame after the island opens must show the windows, not a flash of
            // wallpaper. The PrintWindow work itself stays on the workers.
            long now = Environment.TickCount64;
            bool anyWindowWithoutShot = false;
            var needed = new HashSet<int>();
            foreach (var (idx, _) in plan) needed.Add(idx);

            var shots = new WindowShot[windows.Count];
            lock (_regionLock)
            {
                foreach (int idx in needed)
                {
                    shots[idx] = _regionShots.TryGetValue(windows[idx].Hwnd, out var shot) ? shot : null;
                    if (shots[idx] == null || shots[idx].Bmp == null) anyWindowWithoutShot = true;
                }
            }

            foreach (int idx in needed)
            {
                var shot = shots[idx];
                if (shot == null || shot.Bmp == null ||
                    shot.Bounds != windows[idx].Bounds ||
                    now - shot.TakenMs >= ShotMaxAgeMs || _forceFreshThisCap)
                {
                    KickRegionCapture(windows[idx].Hwnd, windows[idx].Bounds, targetRect);
                }
            }

            if (anyWindowWithoutShot)
            {
                long until = Environment.TickCount64 + ShotWaitMs;
                while (Environment.TickCount64 < until)
                {
                    bool stillMissing;
                    lock (_regionLock)
                    {
                        stillMissing = false;
                        foreach (int idx in needed)
                        {
                            if (!_regionShots.TryGetValue(windows[idx].Hwnd, out var s) || s == null || s.Bmp == null)
                            {
                                stillMissing = true;
                                break;
                            }
                        }
                    }
                    if (!stillMissing) break;
                    Thread.Sleep(4);
                }
                lock (_regionLock)
                {
                    foreach (int idx in needed)
                        shots[idx] = _regionShots.TryGetValue(windows[idx].Hwnd, out var s) ? s : null;
                }
            }

            using (var g = Graphics.FromHdc(_capDc))
            {
                g.InterpolationMode = InterpolationMode.Bilinear;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                foreach (var (idx, visible) in plan)
                {
                    var shot = shots[idx];
                    if (shot == null || shot.Bmp == null)
                    {
                        // No picture for this window yet: the wallpaper, or the
                        // window under it, stays for this area only. Never a
                        // reason to drop the whole backdrop.
                        Interlocked.Increment(ref RegionWindowMisses);
                        continue;
                    }

                    // A window that moved keeps its last good picture until the
                    // fresh one lands: draw the part both of them share.
                    Rectangle geo = Rectangle.Intersect(visible, shot.Bounds);
                    if (geo.Width <= 0 || geo.Height <= 0) continue;

                    Bitmap bmp = shot.Bmp;
                    float bx = (float)bmp.Width / Math.Max(1, shot.Bounds.Width);
                    float by = (float)bmp.Height / Math.Max(1, shot.Bounds.Height);
                    Rectangle dest = MapScreenRectToCap(geo, targetRect, capW, capH);
                    if (dest.Width <= 0 || dest.Height <= 0) continue;
                    int sx = Math.Clamp((int)MathF.Round((geo.Left - shot.Bounds.Left) * bx), 0, Math.Max(0, bmp.Width - 1));
                    int sy = Math.Clamp((int)MathF.Round((geo.Top - shot.Bounds.Top) * by), 0, Math.Max(0, bmp.Height - 1));
                    int sw = Math.Clamp((int)MathF.Ceiling(geo.Width * bx), 1, Math.Max(1, bmp.Width - sx));
                    int sh = Math.Clamp((int)MathF.Ceiling(geo.Height * by), 1, Math.Max(1, bmp.Height - sy));
                    try { g.DrawImage(bmp, dest, new Rectangle(sx, sy, sw, sh), GraphicsUnit.Pixel); }
                    catch { }
                }
            }

            RegionCompositeMs = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            return true;
        }

        // A live wallpaper renderer behind the desktop icons: one window, drawn
        // over the wallpaper picture. Same bounded, cached capture as before.
        private bool CompositeLiveWallpaperToCapBits(Rectangle targetRect, IntPtr hwnd, Rectangle liveRect, int capW, int capH)
        {
            long now = Environment.TickCount64;
            bool missingOrNewWindow;
            bool stale;
            lock (_printLock)
            {
                missingOrNewWindow = _printWinBmp == null || _lastPrintHwnd != hwnd;
                stale = Math.Abs(_printWinRect.Width - liveRect.Width) > 2 ||
                        Math.Abs(_printWinRect.Height - liveRect.Height) > 2 ||
                        (now - _lastPrintMs) >= ShotMaxAgeMs;
            }

            if (missingOrNewWindow)
                CaptureWindowBounded(hwnd, liveRect, ShotWaitMs);
            else if (stale)
                KickAsyncPrintWindow(hwnd, liveRect);

            lock (_printLock)
            {
                if (_printWinBmp == null || _lastPrintHwnd != hwnd) return true;

                Rectangle useRect = _printWinRect.IsEmpty ? liveRect : _printWinRect;
                Rectangle inter = Rectangle.Intersect(targetRect, useRect);
                if (inter.Width <= 0 || inter.Height <= 0) return true;

                float bx = (float)_printWinBmp.Width / Math.Max(1, useRect.Width);
                float by = (float)_printWinBmp.Height / Math.Max(1, useRect.Height);
                int srcX = Math.Clamp((int)MathF.Round((inter.Left - useRect.Left) * bx), 0, Math.Max(0, _printWinBmp.Width - 1));
                int srcY = Math.Clamp((int)MathF.Round((inter.Top - useRect.Top) * by), 0, Math.Max(0, _printWinBmp.Height - 1));
                int srcW = Math.Clamp((int)MathF.Ceiling(inter.Width * bx), 1, Math.Max(1, _printWinBmp.Width - srcX));
                int srcH = Math.Clamp((int)MathF.Ceiling(inter.Height * by), 1, Math.Max(1, _printWinBmp.Height - srcY));

                Rectangle dest = MapScreenRectToCap(inter, targetRect, capW, capH);
                using var cg = Graphics.FromHdc(_capDc);
                cg.InterpolationMode = InterpolationMode.Bilinear;
                cg.DrawImage(_printWinBmp, dest, new Rectangle(srcX, srcY, srcW, srcH), GraphicsUnit.Pixel);
                return true;
            }
        }

        // One background picture per window. Never waits: a window that cannot
        // answer keeps its old picture, and the guard is released after a few
        // seconds so one lost capture cannot switch that window off for good.
        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        private static extern int IntersectClipRect(IntPtr hdc, int left, int top, int right, int bottom);

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        private static extern int DwmFlush();

        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        private static extern bool BitBlt(IntPtr dstDc, int x, int y, int w, int h, IntPtr srcDc, int srcX, int srcY, int rop);

        // One copy of the screen area behind the island. It is cached and only
        // repeated when a window under the island moved or a new one came up,
        // and never faster than three times a second.
        private bool TryScreenCopyToCapBits(Rectangle targetRect, int capW, int capH)
        {
            long now = Environment.TickCount64;
            string sig = ScreenChangeSignature(targetRect);
            bool usable = _screenCopyBmp != null && _screenCopyRect == targetRect;
            bool fresh = usable && _screenCopySig == sig && now - _screenCopyAt < ScreenCopyMaxMs;
            if (_forceFreshThisCap) fresh = false;
            // A window that moved, closed or came up is copied at once. The 350 ms
            // floor only stops repeats of the same picture.
            if (!fresh && usable && _screenCopySig == sig && now - _screenCopyAt < ScreenCopyMinMs)
                fresh = true;
            if (!fresh)
            {
                    // A window that just closed can still be in the desktop DWM has composed.
                    // Wait for the next composition so the glass never shows it again.
                    if (usable && _screenCopySig != sig) { try { DwmFlush(); } catch { } }
                long t0 = Stopwatch.GetTimestamp();
                Bitmap copy = CopyScreenRect(targetRect);
                if (copy == null) return false;
                _screenCopyBmp?.Dispose();
                _screenCopyBmp = copy;
                _screenCopyRect = targetRect;
                _screenCopySig = sig;
                _screenCopyAt = now;
                ++ScreenCopyCount;
                ScreenCopyMs += Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            }
            try
            {
                using var g = Graphics.FromHdc(_capDc);
                g.InterpolationMode = InterpolationMode.Bilinear;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(_screenCopyBmp!, new Rectangle(0, 0, capW, capH));
            }
            catch { return false; }
            return true;
        }

        // What can change the picture under the island: the windows that
        // overlap it and where they are. A scroll inside one of them is caught
        // by the maximum age of the copy.
        private string ScreenChangeSignature(Rectangle targetRect)
        {
            var sb = new StringBuilder(96);
            foreach (var w in CollectRegionWindows(targetRect))
                sb.Append(w.Hwnd.ToInt64()).Append(',').Append(w.Bounds.Left).Append(',')
                  .Append(w.Bounds.Top).Append(',').Append(w.Bounds.Width).Append(',')
                  .Append(w.Bounds.Height).Append('|');
            return sb.ToString();
        }

        // The island rect, copied straight from the screen. Windows returns the
        // wallpaper and every window already composited, and leaves our own
        // window out because it is excluded from capture.
        private static Bitmap CopyScreenRect(Rectangle r)
        {
            if (r.Width <= 0 || r.Height <= 0) return null;
            IntPtr srcDc = Win32Layered.GetDC(IntPtr.Zero);
            if (srcDc == IntPtr.Zero) return null;
            Bitmap bmp = null;
            try
            {
                bmp = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppRgb);
                using var g = Graphics.FromImage(bmp);
                IntPtr dst = g.GetHdc();
                try
                {
                    if (!BitBlt(dst, 0, 0, r.Width, r.Height, srcDc, r.Left, r.Top, 0x00CC0020)) // SRCCOPY
                    {
                        bmp.Dispose();
                        return null;
                    }
                }
                finally { g.ReleaseHdc(dst); }
                return bmp;
            }
            catch
            {
                bmp?.Dispose();
                return null;
            }
            finally { Win32Layered.ReleaseDC(IntPtr.Zero, srcDc); }
        }

        private void KickRegionCapture(IntPtr hwnd, Rectangle bounds, Rectangle focus)
        {
            // Nothing may start a capture while the backdrop is frozen: the island
            // is still, so the picture it already has is the one it wants. A
            // PrintWindow of a browser costs about 250 ms of CPU.
            if (BackdropFrozen) return;
            lock (_regionLock)
            {
                if (_regionShotBusy.Contains(hwnd))
                {
                    if (_regionShotStarted.TryGetValue(hwnd, out long started) &&
                        Environment.TickCount64 - started <= ShotStuckMs) return;
                }
                _regionShotBusy.Add(hwnd);
                _regionShotStarted[hwnd] = Environment.TickCount64;
            }

            int capW = Math.Clamp(bounds.Width, 16, 3840);
            int capH = Math.Clamp(bounds.Height, 16, 2160);
            Task.Run(() =>
            {
                Bitmap compact = null;
                try { CaptureThreadIds[WindowsSystemHooks.CurrentOsThreadId()] = 1; } catch { }
                long captureStart = Environment.TickCount64;
                try
                {
                    using (var raw = new Bitmap(capW, capH, PixelFormat.Format32bppPArgb))
                    {
                        bool printed;
                        using (var wg = Graphics.FromImage(raw))
                        {
                            IntPtr wHdc = wg.GetHdc();
                            try
                                {
                                    // Only the strip that the glass shows has to be painted. A full-window
                                    // PrintWindow of a browser costs about 250 ms of CPU; the 600x400 piece
                                    // under the island costs a small part of that.
                                    int pad = 32;
                                    int fx = Math.Max(0, focus.Left - bounds.Left - pad);
                                    int fy = Math.Max(0, focus.Top - bounds.Top - pad);
                                    int fr = Math.Min(capW, Math.Max(fx + 1, focus.Right - bounds.Left + pad));
                                    int fb = Math.Min(capH, Math.Max(fy + 1, focus.Bottom - bounds.Top + pad));
                                    if (fr - fx < capW || fb - fy < capH) IntersectClipRect(wHdc, fx, fy, fr, fb);
                                    printed = PrintWindow(hwnd, wHdc, 0x00000002); // PW_RENDERFULLCONTENT
                                } // PW_RENDERFULLCONTENT
                            finally { wg.ReleaseHdc(wHdc); }
                        }
                        if (!printed) return;

                        // Downscale at once: the glass is blurred anyway, so a
                        // 4K window costs 2 MB here instead of 33 MB.
                        float scale = MathF.Min(1.0f, MathF.Min(960.0f / capW, 540.0f / capH));
                        int dw = Math.Max(16, (int)MathF.Round(capW * scale));
                        int dh = Math.Max(16, (int)MathF.Round(capH * scale));
                        compact = new Bitmap(dw, dh, PixelFormat.Format32bppPArgb);
                        using var dg = Graphics.FromImage(compact);
                        dg.InterpolationMode = InterpolationMode.Bilinear;
                        dg.DrawImage(raw, 0, 0, dw, dh);
                        // A D3D/Vulkan or protected window often answers PrintWindow
                        // with a flat white bitmap. That is a failed capture, not the
                        // window: keep the last good picture instead.
                        if (IsBlankWhiteShot(compact))
                        {
                            compact.Dispose();
                            compact = null;
                            Interlocked.Increment(ref RegionBlankShots);
                            return;
                        }
                    }

                    Bitmap retire = null;
                    lock (_regionLock)
                    {
                        if (_regionShots.TryGetValue(hwnd, out var old) && old != null) retire = old.Bmp;
                        _regionShots[hwnd] = new WindowShot
                        {
                            Bmp = compact,
                            Bounds = bounds,
                            TakenMs = Environment.TickCount64
                        };
                        compact = null;
                        if (retire != null) _regionRetired.Add(new KeyValuePair<Bitmap, long>(retire, Environment.TickCount64));
                    }

                    Interlocked.Increment(ref RegionWindowCaptures);
                    try { WindowsSystemHooks.RequestUiWake(); } catch { }
                }
                catch { }
                finally
                {
                    compact?.Dispose();
                    lock (_regionLock) _regionShotBusy.Remove(hwnd);
                    RegionCaptureMs += Environment.TickCount64 - captureStart;
                }
            });
        }

        private string DescribeRegionWindowsLocked()
        {
            if (_regionWindows.Count == 0) return "none";
            var sb = new StringBuilder();
            foreach (var w in _regionWindows)
            {
                var cls = new StringBuilder(64);
                Win32Layered.GetClassNameW(w.Hwnd, cls, cls.Capacity);
                Win32Layered.GetWindowThreadProcessId(w.Hwnd, out uint p);
                if (sb.Length > 0) sb.Append(" | ");
                long ex = Win32Layered.GetWindowLongPtr(w.Hwnd, -20).ToInt64();
                sb.Append($"0x{w.Hwnd.ToInt64():X} pid={p} cls={cls} topmost={(ex & 0x8) != 0} " +
                          $"rect={w.Bounds.Left},{w.Bounds.Top},{w.Bounds.Width}x{w.Bounds.Height}");
            }
            return sb.ToString();
        }

        private void PruneRegionShotsLocked()
        {
            if (_regionShots.Count == 0) return;
            List<IntPtr> gone = null;
            foreach (var hwnd in _regionShots.Keys)
            {
                bool present = false;
                foreach (var w in _regionWindows)
                {
                    if (w.Hwnd == hwnd) { present = true; break; }
                }
                if (!present) (gone ??= new List<IntPtr>()).Add(hwnd);
            }
            if (gone == null) return;
            foreach (var hwnd in gone)
            {
                if (_regionShots[hwnd] != null && _regionShots[hwnd].Bmp != null)
                    _regionRetired.Add(new KeyValuePair<Bitmap, long>(_regionShots[hwnd].Bmp, Environment.TickCount64));
                _regionShots.Remove(hwnd);
            }
        }

        // A bitmap is retired here instead of being disposed at once, because a
        // composite may still be drawing it on the UI thread.
        private void DisposeRetiredShots()
        {
            List<KeyValuePair<Bitmap, long>> dead = null;
            lock (_regionLock)
            {
                long now = Environment.TickCount64;
                for (int i = _regionRetired.Count - 1; i >= 0; --i)
                {
                    if (now - _regionRetired[i].Value < 2000) continue;
                    (dead ??= new List<KeyValuePair<Bitmap, long>>()).Add(_regionRetired[i]);
                    _regionRetired.RemoveAt(i);
                }
            }
            if (dead == null) return;
            foreach (var d in dead)
            {
                try { d.Key?.Dispose(); } catch { }
            }
        }

        private void DisposeRegionShots()
        {
            lock (_regionLock)
            {
                try { _screenCopyBmp?.Dispose(); } catch { }
                _screenCopyBmp = null;
                foreach (var shot in _regionShots.Values) { try { shot?.Bmp?.Dispose(); } catch { } }
                _regionShots.Clear();
                foreach (var d in _regionRetired) { try { d.Key?.Dispose(); } catch { } }
                _regionRetired.Clear();
            }
        }

        // A picture with no detail at all that is also almost pure white is a
        // failed PrintWindow of a 3D surface, not a window. A real white page
        // still has text and edges, so it is never refused here.
        private static bool IsBlankWhiteShot(Bitmap bmp)
        {
            if (bmp == null) return false;
            try
            {
                int stepX = Math.Max(1, bmp.Width / 24);
                int stepY = Math.Max(1, bmp.Height / 24);
                int minL = 255, maxL = 0, n = 0;
                for (int y = 0; y < bmp.Height; y += stepY)
                {
                    for (int x = 0; x < bmp.Width; x += stepX)
                    {
                        Color c = bmp.GetPixel(x, y);
                        int l = (c.R * 3 + c.G * 4 + c.B) / 8;
                        if (l < minL) minL = l;
                        if (l > maxL) maxL = l;
                        ++n;
                    }
                }
                return n > 0 && minL >= 236 && maxL - minL <= 4;
            }
            catch { return false; }
        }

        private static Rectangle MapScreenRectToCap(Rectangle screen, Rectangle targetRect, int capW, int capH)
        {
            float sx = (float)capW / Math.Max(1, targetRect.Width);
            float sy = (float)capH / Math.Max(1, targetRect.Height);
            int x = (int)MathF.Floor((screen.Left - targetRect.Left) * sx);
            int y = (int)MathF.Floor((screen.Top - targetRect.Top) * sy);
            int w = Math.Max(1, (int)MathF.Ceiling(screen.Width * sx));
            int h = Math.Max(1, (int)MathF.Ceiling(screen.Height * sy));
            return Rectangle.Intersect(new Rectangle(x, y, w, h), new Rectangle(0, 0, capW, capH));
        }

        private static void SubtractRect(List<Rectangle> free, Rectangle cut)
        {
            var next = new List<Rectangle>(free.Count + 4);
            foreach (var r in free)
            {
                Rectangle inter = Rectangle.Intersect(r, cut);
                if (inter.Width <= 0 || inter.Height <= 0) { next.Add(r); continue; }
                if (inter.Top > r.Top) next.Add(Rectangle.FromLTRB(r.Left, r.Top, r.Right, inter.Top));
                if (inter.Bottom < r.Bottom) next.Add(Rectangle.FromLTRB(r.Left, inter.Bottom, r.Right, r.Bottom));
                if (inter.Left > r.Left) next.Add(Rectangle.FromLTRB(r.Left, inter.Top, inter.Left, inter.Bottom));
                if (inter.Right < r.Right) next.Add(Rectangle.FromLTRB(inter.Right, inter.Top, r.Right, inter.Bottom));
            }
            free.Clear();
            free.AddRange(next);
        }

        // ------------------------------------------------------------------
        // Harness (`--glass-region-test`): composite targetRect and read the
        // pixels of its left and right half, so a test can prove which window
        // each half shows.
        // ------------------------------------------------------------------
        internal sealed class RegionSample
        {
            public Color Left;
            public Color Right;
            public double Ms;
            public int Windows;
            public int Captures;
            public int Misses;
        }

        internal RegionSample TestCompositeRegion(Rectangle targetRect)
        {
            var sample = new RegionSample();
            int capW = 400, capH = 200;
            IntPtr screenDc = Win32Layered.GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero) return sample;
            try
            {
                if (!EnsureCaptureBuffer(screenDc, capW, capH)) return sample;
                long caps0 = Interlocked.Read(ref RegionWindowCaptures);
                long miss0 = Interlocked.Read(ref RegionWindowMisses);
                long t0 = Stopwatch.GetTimestamp();
                TryCompositeRegionToCapBits(targetRect, capW, capH);
                sample.Ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
                sample.Windows = RegionWindowCount;
                sample.Captures = (int)(Interlocked.Read(ref RegionWindowCaptures) - caps0);
                sample.Misses = (int)(Interlocked.Read(ref RegionWindowMisses) - miss0);
                sample.Left = SampleCapPixel(capW, capH, capW / 4, capH / 2);
                sample.Right = SampleCapPixel(capW, capH, capW * 3 / 4, capH / 2);
            }
            finally { Win32Layered.ReleaseDC(IntPtr.Zero, screenDc); }
            return sample;
        }

        private Color SampleCapPixel(int capW, int capH, int x, int y)
        {
            if (_capBits == IntPtr.Zero) return Color.Empty;
            x = Math.Clamp(x, 0, capW - 1);
            y = Math.Clamp(y, 0, capH - 1);
            uint px = unchecked((uint)Marshal.ReadInt32(_capBits, (y * capW + x) * 4));
            return Color.FromArgb(255, (int)((px >> 16) & 0xFF), (int)((px >> 8) & 0xFF), (int)(px & 0xFF));
        }
    }
}
