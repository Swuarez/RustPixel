using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Management;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using OpenPixel.Core;
using OpenPixel.Rendering;
using Windows.ApplicationModel;
using Windows.Devices.Radios;
using Windows.Graphics.Imaging;
using Windows.Media.Control;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace OpenPixel.Services
{
    public static partial class WindowsSystemHooks
    {
        public static void Tick1HzRemindersAndTimers(GlobalAppState state)
        {
            if (state == null) return;
            long nowMs = ConfigManager.GetTickMs();
            long unixNow = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            PollHardwareConnectivityPopups(state, nowMs);

            lock (state.SyncRoot)
            {
                // Advance unknown-duration SMTC elapsed position smoothly between SMTC events
                // PositionSec is now smoothly advanced at 60-120fps on the animation tick;
                // only advance here as a 1Hz fallback when the animation timer is paused.
                if (state.Media.HasSession && state.Media.IsPlaying && !state.IslandOpen &&
                    !state.Settings.ShowLyricsOnRestingNotch && MediaClockIsStale())
                {
                    // Only a fallback: never add a second clock while the 60-120fps
                    // render loop is already advancing PositionSec, or lyrics run 2x
                    // ahead and snap backwards on every provider poll.
                    AdvanceMediaClockLocked(state, 1.0);
                }

                // Focus timer countdown
                if (state.FocusTimerRunning && state.FocusTimerRemainingSec > 0)
                {
                    state.FocusTimerRemainingSec--;
                    if (state.FocusTimerRemainingSec == 0)
                    {
                        state.FocusTimerRunning = false;
                        state.ToastPopupType = TopPopupType.Reminder;
                        state.ToastTitle = "Focus session complete";
                        state.ToastSubtitle = "Take a short break";
                        state.ToastAccent = Color.FromArgb(255, 48, 209, 88);
                        state.ToastIsReminder = false;
                        state.ToastActive = true;
                        state.ToastExpireMs = nowMs + 8000;
                    }
                }

                // Reminders due check & repeat rescheduling
                for (int i = 0; i < state.Reminders.Count; ++i)
                {
                    var rem = state.Reminders[i];
                    if (rem == null) continue;

                    // Handle UI completion ("Done" hit region sets Completed=true directly)
                    if (rem.Completed)
                    {
                        if (TryRescheduleRepeatingReminder(rem, nowMs, unixNow))
                            continue;
                        continue;
                    }

                    // Keep DueUnixMs synchronized if UI snooze mutated DueTimestampMs directly
                    if (rem.DueTimestampMs > 0)
                    {
                        long expectedUnix = unixNow + (rem.DueTimestampMs - nowMs);
                        if (rem.DueUnixMs <= 0 || Math.Abs(expectedUnix - rem.DueUnixMs) > 2500)
                        {
                            rem.DueUnixMs = expectedUnix;
                        }
                    }
                    else if (rem.DueUnixMs > 0)
                    {
                        rem.DueTimestampMs = nowMs + (rem.DueUnixMs - unixNow);
                    }

                    if (!rem.Triggered && rem.DueTimestampMs > 0 && nowMs >= rem.DueTimestampMs)
                    {
                        rem.Triggered = true;
                        state.ActiveReminderId = rem.Id;
                        state.ToastPopupType = TopPopupType.Reminder;
                        state.ToastTitle = string.IsNullOrWhiteSpace(rem.Title) ? "Reminder" : rem.Title;
                        state.ToastSubtitle = rem.RepeatRule;
                        state.ToastAccent = Color.FromArgb(255, 255, 159, 10);
                        state.ToastIsReminder = true;
                        state.ToastActive = true;
                        state.ToastExpireMs = nowMs + 60000;
                        NotifyUiWake();
                    }
                }
            }
        }

        private static bool TryRescheduleRepeatingReminder(ReminderItem rem, long nowMs, long unixNow)
        {
            if (rem == null || string.IsNullOrWhiteSpace(rem.RepeatRule)) return false;
            string rule = rem.RepeatRule.Trim();
            if (rule.Equals("None", StringComparison.OrdinalIgnoreCase) ||
                rule.Equals("Once", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            DateTimeOffset baseUtc = rem.DueUnixMs > 0
                ? DateTimeOffset.FromUnixTimeMilliseconds(rem.DueUnixMs)
                : DateTimeOffset.UtcNow;
            if (baseUtc < DateTimeOffset.UtcNow) baseUtc = DateTimeOffset.UtcNow;

            DateTimeOffset nextUtc;
            if (rule.Equals("Every day", StringComparison.OrdinalIgnoreCase) ||
                rule.Equals("Daily", StringComparison.OrdinalIgnoreCase))
            {
                nextUtc = baseUtc.AddDays(1);
            }
            else if (rule.Equals("Weekdays", StringComparison.OrdinalIgnoreCase))
            {
                nextUtc = baseUtc.AddDays(1);
                while (nextUtc.DayOfWeek == DayOfWeek.Saturday || nextUtc.DayOfWeek == DayOfWeek.Sunday)
                {
                    nextUtc = nextUtc.AddDays(1);
                }
            }
            else if (rule.Equals("Every week", StringComparison.OrdinalIgnoreCase) ||
                     rule.Equals("Weekly", StringComparison.OrdinalIgnoreCase))
            {
                nextUtc = baseUtc.AddDays(7);
            }
            else
            {
                return false;
            }

            long nextUnix = nextUtc.ToUnixTimeMilliseconds();
            rem.DueUnixMs = nextUnix;
            rem.DueTimestampMs = nowMs + (nextUnix - unixNow);
            rem.Triggered = false;
            rem.Completed = false;
            return true;
        }

        public static void SnoozeReminder(GlobalAppState state, long reminderId, int minutes = 10)
        {
            long nowMs = ConfigManager.GetTickMs();
            long unixNow = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            long deltaMs = Math.Max(1, minutes) * 60_000L;
            lock (state.SyncRoot)
            {
                foreach (var rem in state.Reminders)
                {
                    if (rem.Id == reminderId)
                    {
                        rem.DueTimestampMs = nowMs + deltaMs;
                        rem.DueUnixMs = unixNow + deltaMs;
                        rem.Triggered = false;
                        rem.Completed = false;
                    }
                }
                if (state.ActiveReminderId == reminderId)
                {
                    state.ToastActive = false;
                    state.ToastIsReminder = false;
                }
            }
            ConfigManager.SaveRemindersAtomic(state);
        }

        public static void CompleteReminder(GlobalAppState state, long reminderId)
        {
            long nowMs = ConfigManager.GetTickMs();
            long unixNow = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            lock (state.SyncRoot)
            {
                foreach (var rem in state.Reminders)
                {
                    if (rem.Id == reminderId)
                    {
                        rem.Completed = true;
                        TryRescheduleRepeatingReminder(rem, nowMs, unixNow);
                    }
                }
                if (state.ActiveReminderId == reminderId)
                {
                    state.ToastActive = false;
                    state.ToastIsReminder = false;
                }
            }
            ConfigManager.SaveRemindersAtomic(state);
        }

        // ====================================================================
        // Launcher Slots (Ctrl+Alt+1..6 + UI Clicks)
        // ====================================================================
        public static void ExecuteLauncherSlot(GlobalAppState state, int slotIndex)
        {
            if (state == null || slotIndex < 0 || slotIndex >= 6) return;
            string target;
            lock (state.SyncRoot) target = state.LauncherSlots[slotIndex]?.TargetPath ?? "";

            if (!string.IsNullOrWhiteSpace(target))
            {
                try
                {
                    Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
                    return;
                }
                catch { }
            }

            // Unconfigured slot: let user pick an app/file cleanly
            ConfigureLauncherSlot(state, slotIndex);
        }

        public static void ConfigureLauncherSlot(GlobalAppState state, int slotIndex)
        {
            if (state == null || slotIndex < 0 || slotIndex >= 6) return;
            try
            {
                using var dlg = new OpenFileDialog
                {
                    Title = $"Configure Launcher Slot {slotIndex + 1} (Ctrl+Alt+{slotIndex + 1})",
                    Filter = "Apps & Files (*.exe;*.lnk;*.bat;*.cmd;*.*)|*.exe;*.lnk;*.bat;*.cmd;*.*"
                };
                if (dlg.ShowDialog() == DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.FileName))
                {
                    Color[] palette =
                    {
                        Color.FromArgb(255, 64, 156, 255),
                        Color.FromArgb(255, 48, 209, 88),
                        Color.FromArgb(255, 255, 159, 10),
                        Color.FromArgb(255, 191, 90, 242),
                        Color.FromArgb(255, 255, 55, 95),
                        Color.FromArgb(255, 100, 210, 255)
                    };
                    lock (state.SyncRoot)
                    {
                        state.LauncherSlots[slotIndex] ??= new LauncherSlot();
                        state.LauncherSlots[slotIndex].TargetPath = dlg.FileName;
                        state.LauncherSlots[slotIndex].Label = Path.GetFileNameWithoutExtension(dlg.FileName);
                        state.LauncherSlots[slotIndex].BadgeColor = palette[slotIndex % palette.Length];
                    }
                    ConfigManager.SaveAtomic(state);
                }
            }
            catch { }
        }

        // ====================================================================
        // Persistent Tabbed Clipboard (Text, Links, Images + OCR, Files)
        // ====================================================================
        public static void SuppressNextClipboardUpdate(int ms = 1200)
        {
            _suppressClipboardUntilMs = ConfigManager.GetTickMs() + ms;
        }

        public static void OnClipboardUpdated(GlobalAppState state)
        {
            if (state == null || !state.Settings.ClipboardHistoryEnabled) return;
            long nowMs = ConfigManager.GetTickMs();
            if (nowMs < _suppressClipboardUntilMs) return;

            try
            {
                if (Clipboard.ContainsFileDropList())
                {
                    var files = Clipboard.GetFileDropList();
                    if (files != null && files.Count > 0)
                    {
                        var list = new List<string>(files.Count);
                        foreach (string f in files) if (!string.IsNullOrEmpty(f)) list.Add(f);
                        if (list.Count == 0) return;
                        string sig = "FILES:" + string.Join("|", list);
                        if (sig == _lastClipboardSignature) return;
                        _lastClipboardSignature = sig;

                        string first = Path.GetFileName(list[0]);
                        string preview = list.Count == 1 ? first : $"{first} (+{list.Count - 1} more)";
                        InsertClipboardEntry(state, new ClipboardEntry
                        {
                            Id = nowMs,
                            Category = ClipboardCategory.Files,
                            Text = string.Join("\n", list),
                            Preview = preview.Length > 72 ? preview.Substring(0, 72) : preview,
                            SourceInfo = $"{list.Count} file{(list.Count == 1 ? "" : "s")}",
                            FilePaths = list,
                            IsCurrent = true,
                            TimestampMs = nowMs
                        });
                        return;
                    }
                }

                if (Clipboard.ContainsImage())
                {
                    using Image img = Clipboard.GetImage();
                    if (img != null)
                    {
                        string dir = ConfigManager.GetClipboardImagesDirectory();
                        string imgPath = Path.Combine(dir, $"clip_{nowMs}.png");
                        using var bmp = new Bitmap(img);
                        bmp.Save(imgPath, ImageFormat.Png);

                        string sig = $"IMG:{bmp.Width}x{bmp.Height}:{new FileInfo(imgPath).Length}";
                        if (sig == _lastClipboardSignature)
                        {
                            try { File.Delete(imgPath); } catch { }
                            return;
                        }
                        _lastClipboardSignature = sig;

                        var entry = new ClipboardEntry
                        {
                            Id = nowMs,
                            Category = ClipboardCategory.Images,
                            Text = imgPath,
                            ImagePath = imgPath,
                            Preview = $"Image {bmp.Width}\u00D7{bmp.Height}",
                            SourceInfo = "PNG",
                            IsCurrent = true,
                            TimestampMs = nowMs
                        };
                        InsertClipboardEntry(state, entry);
                        RunClipboardOcrAsync(state, entry, imgPath);
                        return;
                    }
                }

                if (Clipboard.ContainsText())
                {
                    string txt = Clipboard.GetText();
                    if (string.IsNullOrWhiteSpace(txt)) return;
                    string sig = "TXT:" + txt;
                    if (sig == _lastClipboardSignature) return;
                    _lastClipboardSignature = sig;

                    bool isLink = txt.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                                  txt.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
                    InsertClipboardEntry(state, new ClipboardEntry
                    {
                        Id = nowMs,
                        Category = isLink ? ClipboardCategory.Links : ClipboardCategory.Text,
                        Text = txt,
                        Preview = txt.Length > 72 ? txt.Substring(0, 72) : txt,
                        SourceInfo = isLink ? "Link" : "Clipboard",
                        IsCurrent = true,
                        TimestampMs = nowMs
                    });
                }
            }
            catch { }
        }

        private static void InsertClipboardEntry(GlobalAppState state, ClipboardEntry entry)
        {
            lock (state.SyncRoot)
            {
                foreach (var e in state.ClipboardHistory) e.IsCurrent = false;

                // Deduplicate identical unpinned entry by moving it to top
                int existingIdx = state.ClipboardHistory.FindIndex(e =>
                    e.Category == entry.Category &&
                    string.Equals(e.Text ?? "", entry.Text ?? "", StringComparison.Ordinal));
                if (existingIdx >= 0)
                {
                    var ex = state.ClipboardHistory[existingIdx];
                    ex.IsCurrent = true;
                    ex.TimestampMs = entry.TimestampMs;
                    state.ClipboardHistory.RemoveAt(existingIdx);
                    state.ClipboardHistory.Insert(0, ex);
                    return;
                }

                state.ClipboardHistory.Insert(0, entry);

                // Keep up to 50 non-pinned items (always preserve pinned & snippets)
                int nonPinned = 0;
                for (int i = 0; i < state.ClipboardHistory.Count; ++i)
                {
                    var item = state.ClipboardHistory[i];
                    if (item.IsPinned || item.Category == ClipboardCategory.Snippets) continue;
                    nonPinned++;
                    if (nonPinned > 50)
                    {
                        state.ClipboardHistory.RemoveAt(i);
                        i--;
                    }
                }
            }
        }

        private static void RunClipboardOcrAsync(GlobalAppState state, ClipboardEntry entry, string imgPath)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    if (!File.Exists(imgPath)) return;
                    var engine = OcrEngine.TryCreateFromUserProfileLanguages();
                    if (engine == null) return;

                    using var fs = File.OpenRead(imgPath);
                    using var ras = fs.AsRandomAccessStream();
                    var decoder = await BitmapDecoder.CreateAsync(ras);
                    using var swBmp = await decoder.GetSoftwareBitmapAsync();
                    var result = await engine.RecognizeAsync(swBmp);
                    if (!string.IsNullOrWhiteSpace(result?.Text))
                    {
                        lock (state.SyncRoot)
                        {
                            entry.OcrText = result.Text.Trim();
                        }
                    }
                }
                catch { }
            });
        }

        // ====================================================================
        // File Shelf Drag-In / Multi-Drag-Out / Copy
        // ====================================================================
        public static int AddFilesToShelf(GlobalAppState state, IEnumerable<string> paths)
        {
            if (state == null || paths == null) return 0;
            int added = 0;
            lock (state.SyncRoot)
            {
                foreach (string raw in paths)
                {
                    if (state.ShelfFiles.Count >= 12) break;
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    string full = raw.Trim();
                    bool isFile = File.Exists(full);
                    bool isDir = !isFile && Directory.Exists(full);
                    if (!isFile && !isDir) continue;
                    if (state.ShelfFiles.Exists(x => x.FullPath.Equals(full, StringComparison.OrdinalIgnoreCase))) continue;

                    long size = 0;
                    if (isFile)
                    {
                        try { size = new FileInfo(full).Length; } catch { }
                    }
                    string ext = Path.GetExtension(full).ToLowerInvariant();
                    bool isImg = ext is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp";

                    state.ShelfFiles.Add(new ShelfFileItem
                    {
                        FullPath = full,
                        DisplayName = Path.GetFileName(full),
                        Extension = ext,
                        FileSize = size,
                        IsImage = isImg,
                        Selected = false
                    });
                    added++;
                }
            }
            return added;
        }

        // ---- Drag OUT of the shelf ------------------------------------------
        // DoDragDrop runs a nested message loop, so the island keeps taking paint
        // and timer messages while the file is carried to a folder. Two rules keep
        // that loop safe:
        //   1. the drag starts from a posted message, never inside the mouse
        //      handler, so a pointer event is not held for the whole drag;
        //   2. while the drag is in flight no frame asks the window under the
        //      pointer (usually Explorer, the drop target) for a picture.
        // Without rule 2 the frame and the drop wait on each other. The island
        // froze, went black, and Windows drew its "not responding" box around it.
        public static volatile bool IsShelfDragActive;
        public static long ShelfDragStarts;
        public static long ShelfDragLastMs;

        public static string[] CollectShelfDragPaths(GlobalAppState state)
        {
            if (state == null) return Array.Empty<string>();
            lock (state.SyncRoot)
            {
                var selected = state.ShelfFiles.FindAll(f => f.Selected && (File.Exists(f.FullPath) || Directory.Exists(f.FullPath)));
                if (selected.Count == 0)
                    selected = state.ShelfFiles.FindAll(f => File.Exists(f.FullPath) || Directory.Exists(f.FullPath));
                if (selected.Count == 0) return Array.Empty<string>();
                var paths = new string[selected.Count];
                for (int i = 0; i < selected.Count; ++i) paths[i] = selected[i].FullPath;
                return paths;
            }
        }

        public static void StartShelfDragOut(Control source, GlobalAppState state)
        {
            if (source == null || state == null) return;
            string[] paths = CollectShelfDragPaths(state);
            if (paths.Length == 0) return;
            long t0 = Environment.TickCount64;
            IsShelfDragActive = true;
            Interlocked.Increment(ref ShelfDragStarts);
            try
            {
                var data = new DataObject(DataFormats.FileDrop, paths);
                source.DoDragDrop(data, DragDropEffects.Copy);
            }
            catch { }
            finally
            {
                Volatile.Write(ref ShelfDragLastMs, Environment.TickCount64 - t0);
                IsShelfDragActive = false;
                // One fresh frame now that the drop target is free again.
                try { RequestUiWake(); } catch { }
            }
        }

        // Harness hooks (`--shelf-drag-test`): the drag session without a mouse.
        internal static void TestShelfDragBegin()
        {
            IsShelfDragActive = true;
            Interlocked.Increment(ref ShelfDragStarts);
        }

        internal static void TestShelfDragEnd()
        {
            IsShelfDragActive = false;
            try { RequestUiWake(); } catch { }
        }

        // Copying shelf files used to run Clipboard.SetFileDropList on the UI
        // thread with no time limit. When another app held the clipboard, the
        // island froze with that call. The write now runs on one STA worker and
        // the caller waits for the handoff for at most 60 ms.
        private static readonly System.Collections.Concurrent.BlockingCollection<(string[] Paths, System.Threading.ManualResetEventSlim Done)> ShelfClipJobs = new();
        private static Thread _shelfClipThread;
        public static long ShelfClipboardWrites;
        public static long ShelfClipboardFails;
        public static long ShelfClipboardSlow;

        private static void EnsureShelfClipboardWorker()
        {
            if (_shelfClipThread != null) return;
            lock (ShelfClipJobs)
            {
                if (_shelfClipThread != null) return;
                var worker = new Thread(() =>
                {
                    foreach (var job in ShelfClipJobs.GetConsumingEnumerable())
                    {
                        try
                        {
                            if (job.Paths != null && job.Paths.Length > 0)
                            {
                                var sc = new StringCollection();
                                foreach (string p in job.Paths) sc.Add(p);
                                SuppressNextClipboardUpdate();
                                Clipboard.SetFileDropList(sc);
                                Interlocked.Increment(ref ShelfClipboardWrites);
                            }
                        }
                        catch { Interlocked.Increment(ref ShelfClipboardFails); }
                        finally { try { job.Done?.Set(); } catch { } }
                    }
                }) { IsBackground = true, Name = "OpenPixelShelfClipboard" };
                try { worker.SetApartmentState(ApartmentState.STA); } catch { }
                worker.Start();
                _shelfClipThread = worker;
            }
        }

        public static bool CopyShelfSelectionToClipboard(GlobalAppState state)
        {
            if (state == null) return false;
            string[] paths = CollectShelfDragPaths(state);
            if (paths.Length == 0) return false;
            var done = new ManualResetEventSlim(false);
            try
            {
                EnsureShelfClipboardWorker();
                ShelfClipJobs.Add((paths, done));
                // Bounded: a clipboard held by another app costs one frame, never
                // the whole app. The write finishes in the worker either way.
                if (!done.Wait(60)) Interlocked.Increment(ref ShelfClipboardSlow);
                return true;
            }
            catch { return false; }
        }

        // Harness hook (`--shelf-drag-test`): the handoff itself must be bounded.
        // It queues a no-op job, so the test never overwrites the user's clipboard.
        internal static long TestShelfCopyHandoffMs()
        {
            var done = new ManualResetEventSlim(false);
            long t0 = Environment.TickCount64;
            try
            {
                EnsureShelfClipboardWorker();
                ShelfClipJobs.Add((Array.Empty<string>(), done));
                done.Wait(60);
            }
            catch { }
            return Environment.TickCount64 - t0;
        }

        // ====================================================================
        // Colour Picker, Full Screenshot, Region Snip & Media Foundation MP4 Recorder
        // ====================================================================
        public static string PickScreenColorUnderCursor(GlobalAppState state)
        {
            Point pt = Cursor.Position;
            IntPtr screenDc = Win32Layered.GetDC(IntPtr.Zero);
            uint col = 0x00F07A1A;
            if (screenDc != IntPtr.Zero)
            {
                col = Win32Layered.GetPixel(screenDc, pt.X, pt.Y);
                Win32Layered.ReleaseDC(IntPtr.Zero, screenDc);
            }
            int r = (int)(col & 0xFF);
            int g = (int)((col >> 8) & 0xFF);
            int b = (int)((col >> 16) & 0xFF);
            string hex = $"#{r:X2}{g:X2}{b:X2}";

            try
            {
                SuppressNextClipboardUpdate(500);
                Clipboard.SetText(hex);
            }
            catch { }

            lock (state.SyncRoot)
            {
                state.LastPickedColorHex = hex;
                state.ToastPopupType = TopPopupType.ColorPicker;
                state.ToastTitle = $"Copied {hex}";
                state.ToastSubtitle = "Colour Picker";
                state.ToastAccent = Color.FromArgb(255, r, g, b);
                state.ToastIsReminder = false;
                state.ToastActive = true;
                state.ToastExpireMs = ConfigManager.GetTickMs() + 3200;
            }
            return hex;
        }

        public static void CaptureFullScreenshot(GlobalAppState state)
        {
            try
            {
                Screen scr = GetTargetScreen(state);
                Rectangle bounds = scr?.Bounds ?? Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
                SaveRegionScreenshot(state, bounds, "Screenshot");
            }
            catch { }
        }

        public static void LaunchRegionSnip(GlobalAppState state)
        {
            try
            {
                // Freeze glass and switch all OpenPixel windows to WDA_NONE BEFORE launching
                // the real Windows Snipping Tool (ms-screenclip:) so the notch & widgets stay visible!
                lock (state.SyncRoot) { state.Settings.ScreenshotModeBypass = true; }
                ApplyCaptureAffinityToOwnedWindows(state);
                Thread.Sleep(65);
                Process.Start(new ProcessStartInfo("ms-screenclip:") { UseShellExecute = true });
            }
            catch { }
        }

        private static void SaveRegionScreenshot(GlobalAppState state, Rectangle bounds, string prefix)
        {
            // Temporarily freeze glass and clear WDA_EXCLUDEFROMCAPTURE for 1 DWM frame so
            // Ctrl+Alt+S and Region Snip capture the notch, taskbar, and all widgets cleanly!
            bool prevBypass;
            lock (state.SyncRoot)
            {
                prevBypass = state.Settings.ScreenshotModeBypass;
                state.Settings.ScreenshotModeBypass = true;
            }
            ApplyCaptureAffinityToOwnedWindows(state);
            Thread.Sleep(45);

            using var bmp = new Bitmap(bounds.Width, bounds.Height);
            try
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
                }
            }
            finally
            {
                lock (state.SyncRoot) { state.Settings.ScreenshotModeBypass = prevBypass; }
                ApplyCaptureAffinityToOwnedWindows(state);
            }
            try
            {
                SuppressNextClipboardUpdate(500);
                Clipboard.SetImage(bmp);
            }
            catch { }

            string dir = ConfigManager.GetCapturesDirectory();
            try { Directory.CreateDirectory(dir); } catch { }
            string path = Path.Combine(dir, $"{prefix}_{DateTime.Now:yyyyMMdd_HHmmss}_{ConfigManager.GetTickMs() % 1000}.png");
            bmp.Save(path, ImageFormat.Png);
            long fileSize = 0;
            try { fileSize = new FileInfo(path).Length; } catch { }

            lock (state.SyncRoot)
            {
                if (!state.Settings.KeepCapturesOffShelf && state.ShelfFiles.Count < 12)
                {
                    state.ShelfFiles.Add(new ShelfFileItem
                    {
                        FullPath = path,
                        DisplayName = Path.GetFileName(path),
                        Extension = ".png",
                        FileSize = fileSize,
                        IsImage = true
                    });
                }
                state.ToastPopupType = TopPopupType.Notice;
                state.ToastTitle = $"{prefix} captured";
                state.ToastSubtitle = "Copied to clipboard";
                state.ToastAccent = Color.FromArgb(255, 48, 209, 88);
                state.ToastIsReminder = false;
                state.ToastActive = true;
                state.ToastExpireMs = ConfigManager.GetTickMs() + 3800;
            }
        }

        public static void StartScreenRecording(GlobalAppState state)
        {
            if (state == null) return;
            lock (RecLock)
            {
                if (_recThread != null && _recThread.IsAlive) return;
                Screen scr = GetTargetScreen(state);
                Rectangle bounds = scr?.Bounds ?? Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
                int srcW = Math.Max(64, bounds.Width);
                int srcH = Math.Max(64, bounds.Height);
                // Windows inbox H.264 MFT defaults to Level 4.1 (max 1920x1080 / 2048x1088).
                // Preserve exact aspect ratio and cap to 1920x1080 (even dimensions) so 1440p/4K/ultrawide
                // monitors NEVER fail SetInputMediaType and produce 0-byte MP4 files!
                float encScale = MathF.Min(1.0f, MathF.Min(1920.0f / srcW, 1080.0f / srcH));
                int width = Math.Max(64, ((int)MathF.Round(srcW * encScale)) & ~1);
                int height = Math.Max(64, ((int)MathF.Round(srcH * encScale)) & ~1);
                string recDir = ConfigManager.GetCapturesDirectory();
                try { Directory.CreateDirectory(recDir); } catch { }
                string outPath = Path.Combine(recDir, $"Recording_{DateTime.Now:yyyyMMdd_HHmmss}.mp4");
                _activeRecPath = outPath;
                _recStopRequested = false;

                lock (state.SyncRoot)
                {
                    state.IsRecordingScreen = true;
                    state.RecordingStartMs = ConfigManager.GetTickMs();
                    state.RecSpring.SetTarget(100.0f, state.Settings.ReduceMotion);
                    _lastSyncedRecording = true;
                }

                _recThread = new Thread(() => RecordScreenLoop(state, bounds.Left, bounds.Top, srcW, srcH, width, height, outPath))
                {
                    IsBackground = true,
                    Name = "OpenPixelScreenRecorder"
                };
                _recThread.SetApartmentState(ApartmentState.MTA);
                _recThread.Start();
            }
        }

        public static void StopScreenRecording(GlobalAppState state)
        {
            Thread toJoin;
            lock (RecLock)
            {
                _recStopRequested = true;
                toJoin = _recThread;
            }
            if (toJoin != null && toJoin.IsAlive && Thread.CurrentThread != toJoin)
            {
                toJoin.Join(4000);
            }
            lock (state.SyncRoot)
            {
                state.IsRecordingScreen = false;
                state.RecSpring.SetTarget(0.0f, state.Settings.ReduceMotion);
                _lastSyncedRecording = false;
            }
        }

        private static unsafe void RecordScreenLoop(GlobalAppState state, int srcX, int srcY, int srcW, int srcH, int width, int height, string outPath)
        {
            bool mfStarted = false;
            MediaFoundationInterop.IMFSinkWriter writer = null;
            IntPtr hdcScreen = IntPtr.Zero;
            IntPtr hdcMem = IntPtr.Zero;
            IntPtr hDib = IntPtr.Zero;
            IntPtr oldObj = IntPtr.Zero;
            IntPtr dibBits = IntPtr.Zero;
            long framesWritten = 0;

            static bool TryInitWriter(string path, int w, int h, uint fps, bool enableHw, bool setStride, out MediaFoundationInterop.IMFSinkWriter outWriter, out uint outStreamIdx)
            {
                outWriter = null;
                outStreamIdx = 0;
                MediaFoundationInterop.IMFAttributes attrs = null;
                try
                {
                    if (MediaFoundationInterop.MFCreateAttributes(out attrs, 2) >= 0 && attrs != null)
                    {
                        Guid hwAttr = MediaFoundationInterop.MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS;
                        Guid noThrottle = MediaFoundationInterop.MF_SINK_WRITER_DISABLE_THROTTLING;
                        attrs.SetUINT32(ref hwAttr, enableHw ? 1u : 0u);
                        attrs.SetUINT32(ref noThrottle, 1u);
                    }

                    int hr = MediaFoundationInterop.MFCreateSinkWriterFromURL(path, IntPtr.Zero, attrs, out outWriter);
                    if (hr < 0 || outWriter == null) return false;

                    Guid gMajor = MediaFoundationInterop.MF_MT_MAJOR_TYPE;
                    Guid gSub = MediaFoundationInterop.MF_MT_SUBTYPE;
                    Guid gBitrate = MediaFoundationInterop.MF_MT_AVG_BITRATE;
                    Guid gInterlace = MediaFoundationInterop.MF_MT_INTERLACE_MODE;
                    Guid gFrameSize = MediaFoundationInterop.MF_MT_FRAME_SIZE;
                    Guid gFrameRate = MediaFoundationInterop.MF_MT_FRAME_RATE;
                    Guid gPar = MediaFoundationInterop.MF_MT_PIXEL_ASPECT_RATIO;
                    Guid gStride = MediaFoundationInterop.MF_MT_DEFAULT_STRIDE;

                    Guid majorVideo = MediaFoundationInterop.MFMediaType_Video;
                    Guid h264Sub = MediaFoundationInterop.MFVideoFormat_H264;
                    Guid rgb32Sub = MediaFoundationInterop.MFVideoFormat_RGB32;

                    ulong frameSizeVal = ((ulong)(uint)w << 32) | (uint)h;
                    ulong frameRateVal = ((ulong)fps << 32) | 1u;
                    ulong parVal = (1UL << 32) | 1u;

                    MediaFoundationInterop.MFCreateMediaType(out var outType);
                    outType.SetGUID(ref gMajor, ref majorVideo);
                    outType.SetGUID(ref gSub, ref h264Sub);
                    outType.SetUINT32(ref gBitrate, 8_000_000);
                    outType.SetUINT32(ref gInterlace, 2); // Progressive
                    outType.SetUINT64(ref gFrameSize, frameSizeVal);
                    outType.SetUINT64(ref gFrameRate, frameRateVal);
                    outType.SetUINT64(ref gPar, parVal);

                    hr = outWriter.AddStream(outType, out outStreamIdx);
                    Marshal.ReleaseComObject(outType);
                    if (hr < 0) { Marshal.ReleaseComObject(outWriter); outWriter = null; return false; }

                    MediaFoundationInterop.MFCreateMediaType(out var inType);
                    inType.SetGUID(ref gMajor, ref majorVideo);
                    inType.SetGUID(ref gSub, ref rgb32Sub);
                    inType.SetUINT32(ref gInterlace, 2);
                    inType.SetUINT64(ref gFrameSize, frameSizeVal);
                    inType.SetUINT64(ref gFrameRate, frameRateVal);
                    inType.SetUINT64(ref gPar, parVal);
                    if (setStride) inType.SetUINT32(ref gStride, (uint)(w * 4));

                    hr = outWriter.SetInputMediaType(outStreamIdx, inType, IntPtr.Zero);
                    Marshal.ReleaseComObject(inType);
                    if (hr < 0) { Marshal.ReleaseComObject(outWriter); outWriter = null; return false; }

                    hr = outWriter.BeginWriting();
                    if (hr < 0) { Marshal.ReleaseComObject(outWriter); outWriter = null; return false; }
                    return true;
                }
                catch
                {
                    if (outWriter != null) { try { Marshal.ReleaseComObject(outWriter); } catch { } outWriter = null; }
                    return false;
                }
                finally
                {
                    if (attrs != null) { try { Marshal.ReleaseComObject(attrs); } catch { } }
                }
            }

            try
            {
                int hr = MediaFoundationInterop.MFStartup(MediaFoundationInterop.MF_VERSION, 0);
                if (hr < 0) return;
                mfStarted = true;

                const uint fps = 30;
                // Try Software MFT + RGB32 first (most universally compatible with Color Converter DSP on all GPUs),
                // then Hardware MFT, then default-stride variant if needed — eliminates 0-byte MP4 failures!
                uint streamIndex = 0;
                bool useTopDown = true;
                if (!TryInitWriter(outPath, width, height, fps, enableHw: false, setStride: true, out writer, out streamIndex))
                {
                    if (!TryInitWriter(outPath, width, height, fps, enableHw: true, setStride: true, out writer, out streamIndex))
                    {
                        useTopDown = false;
                        if (!TryInitWriter(outPath, width, height, fps, enableHw: false, setStride: false, out writer, out streamIndex))
                            return;
                    }
                }

                // 32bpp DIB section (negative height => top-down, positive => bottom-up)
                hdcScreen = Win32Layered.GetDC(IntPtr.Zero);
                hdcMem = Win32Layered.CreateCompatibleDC(hdcScreen);
                var bmi = new Win32Layered.BITMAPINFO
                {
                    bmiHeader = new Win32Layered.BITMAPINFOHEADER
                    {
                        biSize = Marshal.SizeOf<Win32Layered.BITMAPINFOHEADER>(),
                        biWidth = width,
                        biHeight = useTopDown ? -height : height,
                        biPlanes = 1,
                        biBitCount = 32,
                        biCompression = 0
                    }
                };
                hDib = Win32Layered.CreateDIBSection(hdcMem, ref bmi, 0, out dibBits, IntPtr.Zero, 0);
                if (hDib == IntPtr.Zero || dibBits == IntPtr.Zero) return;
                oldObj = Win32Layered.SelectObject(hdcMem, hDib);

                uint bufLen = (uint)(width * height * 4);
                long frameDurationHns = 10_000_000L / fps;
                long rtStart = 0;
                var sw = Stopwatch.StartNew();
                long frameIndex = 0;

                while (!_recStopRequested)
                {
                    Win32Layered.StretchBlt(hdcMem, 0, 0, width, height, hdcScreen, srcX, srcY, srcW, srcH, 0x00CC0020 /* SRCCOPY */);

                    if (MediaFoundationInterop.MFCreateMemoryBuffer(bufLen, out var mfBuf) >= 0 && mfBuf != null)
                    {
                        try
                        {
                            if (mfBuf.Lock(out IntPtr dstPtr, out _, out _) >= 0)
                            {
                                try
                                {
                                    System.Buffer.MemoryCopy((void*)dibBits, (void*)dstPtr, bufLen, bufLen);
                                }
                                finally { mfBuf.Unlock(); }
                                mfBuf.SetCurrentLength(bufLen);

                                if (MediaFoundationInterop.MFCreateSample(out var sample) >= 0 && sample != null)
                                {
                                    try
                                    {
                                        sample.AddBuffer(mfBuf);
                                        sample.SetSampleTime(rtStart);
                                        sample.SetSampleDuration(frameDurationHns);
                                        if (writer.WriteSample(streamIndex, sample) >= 0)
                                            framesWritten++;
                                    }
                                    finally { Marshal.ReleaseComObject(sample); }
                                }
                            }
                        }
                        finally { Marshal.ReleaseComObject(mfBuf); }
                    }

                    rtStart += frameDurationHns;
                    frameIndex++;
                    long targetMs = (frameIndex * 1000L) / fps;
                    int sleepMs = (int)(targetMs - sw.ElapsedMilliseconds);
                    if (sleepMs > 1) Thread.Sleep(sleepMs);
                }

                if (framesWritten > 0)
                    writer.DoFinalize();
            }
            catch { }
            finally
            {
                if (oldObj != IntPtr.Zero && hdcMem != IntPtr.Zero) Win32Layered.SelectObject(hdcMem, oldObj);
                if (hDib != IntPtr.Zero) Win32Layered.DeleteObject(hDib);
                if (hdcMem != IntPtr.Zero) Win32Layered.DeleteDC(hdcMem);
                if (hdcScreen != IntPtr.Zero) Win32Layered.ReleaseDC(IntPtr.Zero, hdcScreen);
                if (writer != null) { try { Marshal.ReleaseComObject(writer); } catch { } }
                if (mfStarted) { try { MediaFoundationInterop.MFShutdown(); } catch { } }

                lock (state.SyncRoot)
                {
                    state.IsRecordingScreen = false;
                    state.RecSpring.SetTarget(0.0f, state.Settings.ReduceMotion);
                    _lastSyncedRecording = false;
                }

                if (File.Exists(outPath))
                {
                    long fsize = 0;
                    try { fsize = new FileInfo(outPath).Length; } catch { }
                    if (fsize == 0 || framesWritten == 0)
                    {
                        try { File.Delete(outPath); } catch { }
                    }
                    else if (fsize > 0)
                    {
                        lock (state.SyncRoot)
                        {
                            if (!state.Settings.KeepCapturesOffShelf && state.ShelfFiles.Count < 12)
                            {
                                state.ShelfFiles.Add(new ShelfFileItem
                                {
                                    FullPath = outPath,
                                    DisplayName = Path.GetFileName(outPath),
                                    Extension = ".mp4",
                                    FileSize = fsize,
                                    IsImage = false
                                });
                            }
                            state.ToastPopupType = TopPopupType.Notice;
                            state.ToastTitle = "Recording saved";
                            state.ToastSubtitle = Path.GetFileName(outPath);
                            state.ToastAccent = Color.FromArgb(255, 48, 209, 88);
                            state.ToastIsReminder = false;
                            state.ToastActive = true;
                            state.ToastExpireMs = ConfigManager.GetTickMs() + 3800;
                        }
                    }
                }
            }
        }

        public static void SaveDiagnosticReportToDesktop(GlobalAppState state)
        {
            try
            {
                string logPath = ConfigManager.GetDiagnosticLogPath();
                string report = $"OpenPixel {AutoUpdater.CurrentVersion} Diagnostic Report\nGenerated: {DateTime.Now:O}\n" +
                                $"OS: {Environment.OSVersion}\nTheme: {state.Settings.Theme}\n" +
                                $"Blur: {state.Settings.GlassBlurRadius}px\nDrawWithProcessor: {state.Settings.DrawWithProcessor}\n" +
                                $"GPU Available: {state.Telemetry.GpuPercentAvailable} ({state.Telemetry.GpuPercent:F1}%)\n" +
                                $"FPS Available: {state.Telemetry.FpsAvailable} ({state.Telemetry.Fps:F1})\n" +
                                $"Brightness Supported: {state.BrightnessSupported} ({state.MonitorBrightness:F0}%)\n";
                File.WriteAllText(logPath, report);
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                if (!string.IsNullOrEmpty(desktop))
                {
                    File.WriteAllText(Path.Combine(desktop, "OpenPixel-Report.txt"), report);
                }
            }
            catch { }
        }

        // Translucent interactive region snipping overlay
        private sealed class RegionSnipOverlayForm : Form
        {
            private Point _dragStart;
            private Point _dragCurrent;
            private bool _dragging;
            public Rectangle SelectedScreenRect { get; private set; }

            public RegionSnipOverlayForm(Rectangle monitorBounds)
            {
                FormBorderStyle = FormBorderStyle.None;
                StartPosition = FormStartPosition.Manual;
                Bounds = monitorBounds;
                TopMost = true;
                ShowInTaskbar = false;
                DoubleBuffered = true;
                BackColor = Color.Black;
                Opacity = 0.28;
                Cursor = Cursors.Cross;
                KeyPreview = true;
            }

            protected override void OnKeyDown(KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape)
                {
                    DialogResult = DialogResult.Cancel;
                    Close();
                }
                base.OnKeyDown(e);
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Right)
                {
                    DialogResult = DialogResult.Cancel;
                    Close();
                    return;
                }
                if (e.Button == MouseButtons.Left)
                {
                    _dragging = true;
                    _dragStart = e.Location;
                    _dragCurrent = e.Location;
                    Invalidate();
                }
                base.OnMouseDown(e);
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                if (_dragging)
                {
                    _dragCurrent = e.Location;
                    Invalidate();
                }
                base.OnMouseMove(e);
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                if (_dragging && e.Button == MouseButtons.Left)
                {
                    _dragging = false;
                    var rc = GetLocalRect();
                    SelectedScreenRect = new Rectangle(Bounds.Left + rc.Left, Bounds.Top + rc.Top, rc.Width, rc.Height);
                    DialogResult = rc.Width >= 4 && rc.Height >= 4 ? DialogResult.OK : DialogResult.Cancel;
                    Close();
                }
                base.OnMouseUp(e);
            }

            private Rectangle GetLocalRect()
            {
                int x = Math.Min(_dragStart.X, _dragCurrent.X);
                int y = Math.Min(_dragStart.Y, _dragCurrent.Y);
                int w = Math.Abs(_dragCurrent.X - _dragStart.X);
                int h = Math.Abs(_dragCurrent.Y - _dragStart.Y);
                return new Rectangle(x, y, w, h);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                if (_dragging)
                {
                    var rc = GetLocalRect();
                    using var fill = new SolidBrush(Color.FromArgb(65, 255, 255, 255));
                    using var pen = new Pen(Color.White, 2.0f);
                    e.Graphics.FillRectangle(fill, rc);
                    e.Graphics.DrawRectangle(pen, rc);
                }
            }
        }
    }
}
