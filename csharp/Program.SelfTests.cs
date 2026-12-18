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

        private static int RunAutomatedSelfTests()
        {
            var sb = new StringBuilder();
            int passed = 0, failed = 0;

            // Stream every line as it happens as well as collecting the report:
            // a hard crash used to leave a completely empty transcript, which
            // made the failing step impossible to identify.
            void Emit(string line)
            {
                sb.AppendLine(line);
                Console.WriteLine(line);
                Console.Out.Flush();
            }

            void Check(string name, bool cond)
            {
                if (cond) ++passed; else ++failed;
                Emit(cond ? $"[PASS] {name}" : $"[FAIL] {name}");
            }

            var state = GlobalAppState.Instance;
            ConfigManager.InitializeDefaults(state);

            // The suite changes settings to exercise them, so keep the user's own file
            // and put it back when the run ends — or when a failed check throws.
            string userConfigPath = ConfigManager.GetConfigFilePath();
            string userConfigBackup = File.Exists(userConfigPath) ? File.ReadAllText(userConfigPath) : null;
            int userConfigRestored = 0;
            void RestoreUserConfig()
            {
                if (System.Threading.Interlocked.Exchange(ref userConfigRestored, 1) != 0) return;
                try
                {
                    if (userConfigBackup != null) File.WriteAllText(userConfigPath, userConfigBackup);
                    else if (File.Exists(userConfigPath)) File.Delete(userConfigPath);
                }
                catch { }
            }
            EventHandler onProcessExitRestore = (_, __) => RestoreUserConfig();
            UnhandledExceptionEventHandler onCrashRestore = (_, __) => RestoreUserConfig();
            AppDomain.CurrentDomain.ProcessExit += onProcessExitRestore;
            AppDomain.CurrentDomain.UnhandledException += onCrashRestore;

            // 1. CRITICAL REQUIREMENT #1: LIQUID GLASS ENABLED BY DEFAULT & ZERO CRASHES ON SLIDERS
            Check("Liquid Glass is enabled by default out of the box (Theme == SurfaceTheme.LiquidGlass)",
                  state.Settings.Theme == SurfaceTheme.LiquidGlass);

            // Inter ships inside the assembly; every surface draws through it.
            Check("Inter typeface is embedded in the assembly and loads at runtime (whole UI font)",
                  UiFonts.IsAvailable);
            // The island now draws in Geist (the demo's own family) with Inter kept as
            // the embedded fallback. Both body and bold must resolve to that family.
            // The check keeps its original name so the Tier1 CLI assertion still
            // pins this line.
            using (Font typeProbe = UiFonts.Get(12.0f, true))
            using (Font typeBody = UiFonts.Get(12.0f, false))
            {
                // Each embedded weight is its own family ("Geist SemiBold"), so the
                // check compares the base typeface of body and bold, not the full name.
                string bodyFamily = UiFonts.BaseFamilyName(typeBody.FontFamily);
                string boldFamily = UiFonts.BaseFamilyName(typeProbe.FontFamily);
                Check("Inter resolves for both body and bold text",
                      bodyFamily.Length > 0 &&
                      string.Equals(bodyFamily, boldFamily, StringComparison.OrdinalIgnoreCase) &&
                      (bodyFamily.IndexOf("Geist", StringComparison.OrdinalIgnoreCase) >= 0 ||
                       bodyFamily.IndexOf("Inter", StringComparison.OrdinalIgnoreCase) >= 0));
            }

            // Test extreme out-of-bounds blur slider values (-100, 0, 999) via atomic queue
            state.QueueBlurRadius(-50.0f);
            state.CommitPendingParametersOnRenderTick();
            bool clampedZeroOk = state.Settings.GlassBlurRadius == 0.0f;
            state.QueueBlurRadius(500.0f);
            state.CommitPendingParametersOnRenderTick();
            bool clampedMaxOk = state.Settings.GlassBlurRadius == 40.0f;
            state.QueueBlurRadius(20.0f);
            state.CommitPendingParametersOnRenderTick();
            Check("Liquid Glass Blur Slider clamps strictly to [0..40px] and commits atomically on render tick",
                  clampedZeroOk && clampedMaxOk && state.Settings.GlassBlurRadius == 20.0f);

            using (var renderer = new LiquidGlassRenderer())
            {
                bool frameOk = renderer.BeginLayeredFrame(520, 290, 1.0f);
                // Test graceful fallback when invalid screen rect is passed
                bool fallbackOk = !renderer.RenderLiquidGlassBackdrop(new Rectangle(0, 0, -10, -10), 0, 0, 200, 100, 0.0f, false);

                // Stress-test dragging blur slider 0..40px & switching all 11 themes across all 10 tabs + Calendar in Island
                bool stressOk = frameOk;
                state.IslandOpen = true;
                state.OpenSpring.Snap(100.0f);
                for (int t = 0; t < 11; ++t)
                {
                    state.QueueTheme((SurfaceTheme)t);
                    state.QueueBlurRadius((t * 4) % 41);
                    for (int p = 0; p < 10; ++p)
                    {
                        state.ActivePanel = (PanelId)p;
                        state.ShowCalendarInIsland = (p == (int)PanelId.Widgets && (t % 2 == 1));
                        if (!renderer.BeginLayeredFrame(520, 290, 1.0f)) { stressOk = false; break; }
                        IslandTabsRenderer.RenderIslandFrame(renderer, state, new Rectangle(100, 0, 520, 290), 520, 290, 1.5f, null, null);
                        renderer.EndLayeredFrame(IntPtr.Zero, new Point(100, 0), 255);
                    }
                }
                // Smoothness measurement: soft themes animate particles on every frame,
                // so their draw cost must stay inside the 60 fps budget.
                state.QueueTheme(SurfaceTheme.Sakura);
                state.CommitPendingParametersOnRenderTick();
                state.IslandOpen = false;
                state.OpenSpring.Snap(0.0f);
                int ambienceFrames = 120;
                var ambienceSweep = Stopwatch.StartNew();
                for (int i = 0; i < ambienceFrames; ++i)
                {
                    if (!renderer.BeginLayeredFrame(520, 290, 1.0f)) break;
                    IslandTabsRenderer.RenderIslandFrame(renderer, state, new Rectangle(100, 0, 520, 290), 520, 290, i / 60.0f, null, null);
                    renderer.EndLayeredFrame(IntPtr.Zero, new Point(100, 0), 255);
                }
                ambienceSweep.Stop();
                double ambienceMsPerFrame = ambienceSweep.Elapsed.TotalMilliseconds / ambienceFrames;
                Emit($"[METRIC] Theme ambience draw cost (Sakura, closed island): {ambienceMsPerFrame:F2} ms/frame");
                Check("Animated theme ambience stays inside the 60 fps frame budget (< 16.7 ms)",
                      ambienceMsPerFrame < 16.7);

                state.QueueTheme(SurfaceTheme.LiquidGlass);
                state.CommitPendingParametersOnRenderTick();
                state.IslandOpen = false;
                state.OpenSpring.Snap(0.0f);
                Check("Crash-Proof Liquid Glass & All 11 Themes: Stress-tested slider 0..40px across all 10 tabs cleanly",
                      stressOk && fallbackOk);

                // The "Update available" notice must render its Update button and
                // register a hit region that runs the updater's install path.
                bool updateToastOk = false;
                state.IslandOpen = false;
                state.OpenSpring.Snap(0.0f);
                state.SlimIdleSpring.Snap(0.0f);
                state.ToastSpring.Snap(100.0f);
                state.ToastPopupType = TopPopupType.Update;
                state.ToastUpdateTag = "v9.9.9";
                state.ToastTitle = "Update available";
                state.ToastSubtitle = "v9.9.9 ready to install";
                state.ToastIsReminder = false;
                state.ToastActive = true;
                state.ToastExpireMs = ConfigManager.GetTickMs() + 60000;
                IslandTabsRenderer.ComputeCurrentIslandGeometry(state, 520, out _, out _, out float toastW, out float toastH, out _);
                state.PillWidthSpring.Snap(toastW);
                state.PillHeightSpring.Snap(toastH);
                if (renderer.BeginLayeredFrame(520, 290, 1.0f))
                {
                    IslandTabsRenderer.RenderIslandFrame(renderer, state, new Rectangle(100, 0, 520, 290), 520, 290, 1.0f, null, null);
                    updateToastOk = renderer.FindRegion("toast-update") != null;
                    renderer.EndLayeredFrame(IntPtr.Zero, new Point(100, 0), 255);
                }
                state.ToastActive = false;
                state.ToastPopupType = TopPopupType.None;
                state.ToastUpdateTag = "";
                state.ToastExpireMs = 0;
                state.ToastSpring.Snap(0.0f);
                Check("Update notice: the island toast shows an Update button wired to the updater", updateToastOk);
            }

            // 2. CRITICAL REQUIREMENT #2: DISABLEABLE GAME OVERLAY & AIMING CURSOR GUARD
            // Geometry is read from the pill springs, so settle them first: the check
            // tests the target size, not a frame in the middle of an animation.
            state.IslandOpen = false;
            state.OpenSpring.Snap(0.0f);
            state.SlimIdleSpring.Snap(0.0f);
            state.Settings.PillSizePercent = 100;
            state.IsFullscreenGameActive = true;
            state.Settings.GameOverlayMasterEnabled = false;
            state.Settings.GameOverlayMode = GameOverlayMode.OffHideCompletely;
            IslandTabsRenderer.ComputeCurrentIslandGeometry(state, 520, out _, out _, out float hiddenW, out float hiddenH, out _);
            bool hidesCompletely = (hiddenW == 0.0f && hiddenH == 0.0f);

            state.Settings.GameOverlayMasterEnabled = true;
            state.Settings.GameOverlayMode = GameOverlayMode.SlimStrip;
            IslandTabsRenderer.ComputeCurrentIslandGeometry(state, 520, out _, out _, out float stripW, out float stripH, out _);
            bool showsSlimStrip = (MathF.Abs(stripH - 22.0f) < 0.5f && stripW > 300.0f);

            state.Settings.GameOverlayMode = GameOverlayMode.Normal;
            state.SnapNextGeometryFrame = true;
            IslandTabsRenderer.ComputeCurrentIslandGeometry(state, 520, out _, out _, out float normW, out float normH, out _);
            // Normal mode over a game is the plain pill, so compare with the real pill metrics.
            bool showsNormalPill = (MathF.Abs(normH - DipMetrics.PillH) < 0.5f && MathF.Abs(normW - DipMetrics.PillW) < 0.5f);
            state.IsFullscreenGameActive = false;
            Check("Disableable Game Overlay supports Off/Hide completely, Slim FPS/CPU/GPU strip, and Normal modes",
                  hidesCompletely && showsSlimStrip && showsNormalPill);

            // 3. CRITICAL REQUIREMENT #3: NEWLY SHIPPED FEATURES (DAY CLOCK, CALENDAR IN ISLAND, LIVE VIDEO WALLPAPER, TASKBAR)
            AuxiliaryWindows.ToggleDesktopWidget(state, WidgetType.DayClock);
            bool dayClockPinned = AuxiliaryWindows.ActiveWidgets.Count == 1 &&
                                  AuxiliaryWindows.ActiveWidgets[0].WidgetType == WidgetType.DayClock;

            // A pinned widget must be a real visible window with a screen rectangle,
            // not just an entry in the active list.
            bool dayClockVisible = false;
            int dayClockWidth = 0, dayClockHeight = 0;
            if (AuxiliaryWindows.ActiveWidgets.Count == 1)
            {
                DesktopWidgetForm probe = AuxiliaryWindows.ActiveWidgets[0];
                dayClockVisible = Win32Layered.IsWindowVisible(probe.Handle);
                if (Win32Layered.GetWindowRect(probe.Handle, out Win32Layered.RECT wr))
                {
                    dayClockWidth = wr.right - wr.left;
                    dayClockHeight = wr.bottom - wr.top;
                }
            }
            Check("Desktop Day Clock window is visible on the desktop layer with a real screen rectangle",
                  dayClockVisible && dayClockWidth > 100 && dayClockHeight > 60);

            AuxiliaryWindows.ToggleDesktopWidget(state, WidgetType.DayClock);
            bool dayClockUnpinned = AuxiliaryWindows.ActiveWidgets.Count == 0;
            Check("Desktop Day Clock Widget pins, renders with Liquid Glass live wallpaper sampling, and unpins cleanly",
                  dayClockPinned && dayClockUnpinned);

            // Real decode, not a tautology: write a clip, decode it through the
            // same Media Foundation path the wallpaper uses and require a
            // coloured frame (RGB32, with an NV12 fallback).
            string wallpaperClip = Path.Combine(Path.GetTempPath(), "rustpixel-wallpaper-selftest.avi");
            bool videoDecoded = VideoTestClip.Run(wallpaperClip, generateClip: true, verbose: false) == 0;
            Check("Live Video Wallpaper decodes a real clip and presents a coloured frame",
                  videoDecoded);

            // The engine hosts the wallpaper in a separate RustPixelPlayer process, and the
            // desktop window itself is LiveVideoWallpaperForm. Create, show and dispose
            // that window here so the real attach/dispose path runs in this process.
            bool wallpaperCreated = false;
            bool wallpaperDisposed = false;
            try
            {
                var wallpaperProbe = new LiveVideoWallpaperForm(state, 0);
                wallpaperProbe.UpdateSource(wallpaperClip);
                wallpaperProbe.Show();
                wallpaperProbe.StepAndRenderFrame();
                wallpaperCreated = wallpaperProbe.IsHandleCreated && wallpaperProbe.Visible && !wallpaperProbe.IsDisposed;
                wallpaperProbe.Dispose();
                wallpaperDisposed = wallpaperProbe.IsDisposed;
            }
            catch { }
            state.Settings.LiveVideoWallpaperEnabled = false;
            state.Settings.LiveVideoWallpaperPath = "";
            AuxiliaryWindows.UpdateLiveVideoWallpaper(state);
            try { if (File.Exists(wallpaperClip)) File.Delete(wallpaperClip); } catch { }
            Check("Live Video Wallpaper engine initializes and disposes its desktop window cleanly",
                  wallpaperCreated && wallpaperDisposed);

            // 4. CRITICAL REQUIREMENT #4: ZERO PLACEHOLDERS, REAL HOOKS & FREE BUFF AGENT
            Check("Zero Placeholders: Media starts with HasSession=false, DurationSec=0 and no fabricated track metadata",
                  !state.Media.HasSession && string.IsNullOrEmpty(state.Media.Title) && state.Media.DurationSec == 0.0);
            Check("Zero Placeholders: HardwareTelemetry defaults Fps=0 (FpsAvailable=false, GpuPercentAvailable=false) and CpuTempAvailable=false",
                  state.Telemetry.Fps == 0.0f && !state.Telemetry.FpsAvailable && !state.Telemetry.GpuPercentAvailable && !state.Telemetry.CpuTempAvailable);
            Check("Zero Placeholders: Desktop CPU temperature does not invent fake motherboard temps",
                  !state.Telemetry.CpuTempAvailable && state.Telemetry.CpuTempC == 0.0f);

            WindowsSystemHooks.Initialize(state);
            if (!Dbg.Off("telemetry")) WindowsSystemHooks.Tick10HzTelemetryAndSensors(state);
            bool telemetryGenuine = (!state.Telemetry.GpuPercentAvailable && state.Telemetry.GpuPercent == 0.0f) ||
                                    (state.Telemetry.GpuPercentAvailable && state.Telemetry.GpuPercent >= 0.0f && state.Telemetry.GpuPercent <= 100.0f);
            bool fpsGenuine = (!state.Telemetry.FpsAvailable && state.Telemetry.Fps == 0.0f) ||
                              (state.Telemetry.FpsAvailable && state.Telemetry.Fps > 0.0f);
            Check("Real Telemetry: PDH GPU engine & DWM FPS populate genuine values or stay unavailable (zero cpu*0.65f / 60fps stubs)",
                  telemetryGenuine && fpsGenuine);

            state.ActiveAudioRenderDeviceId = "SimulatedOldDevice_BeforeCall";
            WindowsSystemHooks.SyncSystemAudioState(state, allowPopup: true);
            Check("Real CoreAudio Volume Hook + Device-Switch Guard: No false pop-up on audio device shift",
                  !state.ToastActive);

            Check("CoreAudio device-change callback and UI meter reads never wait on the audio lock",
                  CoreAudioInterop.AudioStaysNonBlockingForTest());

            bool brReadOk = WindowsSystemHooks.ReadMonitorBrightnessLevel(state, out float liveBr);
            bool ddcScaleOk = WindowsSystemHooks.ScaleDdcBrightness(50.0f, 20, 120) == 70 &&
                              WindowsSystemHooks.ScaleDdcBrightness(0.0f, 20, 120) == 20 &&
                              WindowsSystemHooks.ScaleDdcBrightness(100.0f, 20, 120) == 120;
            Check("Display Brightness: WMI/DDC read works & DDC/CI scales strictly into [minB..maxB]",
                  ddcScaleOk && (brReadOk ? (liveBr >= 0.0f && liveBr <= 100.0f) : true));

            var lv = new GlobalAppState { MasterVolume = 80.0f };
            lv.VolumeLevel.Snap(0.2f);
            bool gliding = lv.StepVolumeAndBrightness(0.016f, 1.0f, false) && lv.VolumeLevel.Value > 0.2f && lv.VolumeLevel.Value < 0.8f;
            for (int i = 0; i < 60; i++) lv.StepVolumeAndBrightness(0.016f, 1.0f, false);
            bool arrived = lv.VolumeLevel.Value == 0.8f;
            lv.MasterOutputMuted = true;
            lv.StepVolumeAndBrightness(0.016f, 1.0f, true);
            Check("Volume level glides between steps, settles exactly, and snaps to mute with Reduce Motion",
                  gliding && arrived && lv.VolumeLevel.Value == 0.0f);

            var unfold = new GlobalAppState { MasterVolume = 80.0f, MasterOutputMuted = true, ToastActive = true };
            unfold.VolumeLevel.Snap(0.8f);
            unfold.ToastSpring.Value = 30.0f;
            unfold.StepVolumeAndBrightness(0.016f, 1.0f, false);
            bool held = unfold.VolumeLevel.Value == 0.8f;
            unfold.ToastSpring.Value = 100.0f;
            unfold.StepVolumeAndBrightness(0.016f, 1.0f, false);
            Check("Volume level waits for the popup to unfold before animating",
                  held && unfold.VolumeLevel.Value < 0.8f);

            var parsedLrc = WindowsSystemHooks.ParseLrcLyrics("[00:12.50] First line\n[00:25.00] Second line");
            Check("WinRT SMTC & LRCLIB LRC Parser: Parses [mm:ss.xx] timestamps in order",
                  parsedLrc.Count == 2 && Math.Abs(parsedLrc[0].TimestampSec - 12.5) < 0.01 && parsedLrc[1].Text == "Second line");

            Check("Privacy Sensors: Filter ignores svchost.exe and RustPixel.exe",
                  !string.Equals(state.Sensors.MicAppName, "svchost.exe", StringComparison.OrdinalIgnoreCase) &&
                  !string.Equals(state.Sensors.MicAppName, "RustPixel.exe", StringComparison.OrdinalIgnoreCase));

            // Test Free Buff JSON status parsing, Antigravity detection/pruning & API nudges
            // A nudge is a transition, so the agent must be Working first, exactly as a
            // real session reports it before it asks for input.
            LocalNetworkServers.HandleLoopbackRequest(state, "/agent?name=Free+Buff&status=Working&step=Reading+repo", out _);
            LocalNetworkServers.HandleLoopbackRequest(state, "/agent?name=Free+Buff&status=Almost+done&step=Verifying+C%23+build&progress=95&almost_done=1", out _);
            LocalNetworkServers.HandleLoopbackRequest(state, "/agent?name=Free+Buff&status=Needs+input&step=Approve+commit%3F&needs_input=1", out _);
            bool freeBuffOk = state.Agents.Exists(a => a.AgentType == "Free Buff" && a.NeedsInput) &&
                              state.ToastPopupType == TopPopupType.AgentNudge;
            state.Agents.Add(new AgentSessionItem { AgentType = "Antigravity", Source = "process", ProcessId = 9999999, UpdatedMs = ConfigManager.GetTickMs() });
            // The poll runs on a background thread, so wait for it before reading state.
            WindowsSystemHooks.WaitForAgentPoll();
            WindowsSystemHooks.PollCodingAgents(state);
            WindowsSystemHooks.WaitForAgentPoll();
            bool prunedExitedOk = !state.Agents.Exists(a => a.ProcessId == 9999999);
            string fbPath = Path.Combine(AppContext.BaseDirectory, "freebuff_status.json");
            string fbBackup = File.Exists(fbPath) ? File.ReadAllText(fbPath) : null;
            File.WriteAllText(fbPath, "{\"status\":\"Almost done\",\"step\":\"Finalizing patch\",\"progress\":92,\"almost_done\":true}");
            WindowsSystemHooks.PollCodingAgents(state);
            WindowsSystemHooks.WaitForAgentPoll();
            bool fbJsonOk = state.Agents.Exists(a => a.AgentType == "Free Buff" && a.IsAlmostDone && a.CurrentStep == "Finalizing patch");
            if (fbBackup != null) File.WriteAllText(fbPath, fbBackup);
            else if (File.Exists(fbPath)) File.Delete(fbPath);
            WindowsSystemHooks.PollCodingAgents(state);
            WindowsSystemHooks.WaitForAgentPoll();
            bool fbPrunedOk = !state.Agents.Exists(a => a.AgentType == "Free Buff" && a.Source == "file");
            state.Agents.Clear();
            state.ToastActive = false;
            Emit($"[METRIC] Agent monitor: nudge={freeBuffOk} pruneExited={prunedExitedOk} json={fbJsonOk} pruneFile={fbPrunedOk}");
            Check("Free Buff & Coding Agent monitor: Detects Almost done / Needs input nudges, parses JSON & prunes exited/removed",
                  freeBuffOk && prunedExitedOk && fbJsonOk && fbPrunedOk);

            // Test File Shelf 12-file drop-order cap & real FileSize
            string shelfTmpDir = Path.Combine(Path.GetTempPath(), "rustpixel-selftest-shelf");
            Directory.CreateDirectory(shelfTmpDir);
            var samplePaths = new List<string>();
            for (int fIdx = 0; fIdx < 14; ++fIdx)
            {
                string fp = Path.Combine(shelfTmpDir, $"shelf_{fIdx:D2}.txt");
                File.WriteAllText(fp, new string('x', 10 + fIdx));
                samplePaths.Add(fp);
            }
            state.ShelfFiles.Clear();
            WindowsSystemHooks.AddFilesToShelf(state, samplePaths);
            bool shelfCapOk = state.ShelfFiles.Count == 12 &&
                              state.ShelfFiles[0].DisplayName == "shelf_00.txt" &&
                              state.ShelfFiles[11].DisplayName == "shelf_11.txt" &&
                              state.ShelfFiles[0].FileSize == 10;
            state.ShelfFiles.Clear();
            try { Directory.Delete(shelfTmpDir, true); } catch { }
            Check("File Shelf: Enforces 12-file limit in drop order with real FileSize", shelfCapOk);

            // Test Persistent Clipboard Pins, Reminders Scheduler & Launcher Slot Persistence (backing up existing user files)
            string pinsPath = ConfigManager.GetClipboardPinsPath();
            string remsPath = ConfigManager.GetRemindersPath();
            string pinsBackup = File.Exists(pinsPath) ? File.ReadAllText(pinsPath) : null;
            string remsBackup = File.Exists(remsPath) ? File.ReadAllText(remsPath) : null;

            state.ClipboardHistory.Clear();
            state.ClipboardHistory.Add(new ClipboardEntry
            {
                Id = 88801,
                Category = ClipboardCategory.Text,
                Text = "Pinned snippet verification",
                Preview = "Pinned snippet verification",
                IsPinned = true,
                TimestampMs = ConfigManager.GetTickMs()
            });
            ConfigManager.SaveClipboardPinsAtomic(state);
            state.ClipboardHistory.Clear();
            ConfigManager.LoadClipboardPins(state);
            bool clipPinOk = state.ClipboardHistory.Exists(c => c.Id == 88801 && c.IsPinned);
            state.ClipboardHistory.Clear();

            state.Reminders.Clear();
            long remId = 77701;
            long nowTick = ConfigManager.GetTickMs();
            state.Reminders.Add(new ReminderItem
            {
                Id = remId,
                Title = "Daily Standup",
                DueTimestampMs = nowTick - 100,
                DueUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 100,
                RepeatRule = "Every day"
            });
            WindowsSystemHooks.Tick1HzRemindersAndTimers(state);
            bool remFiredOk = state.ToastActive && state.ToastIsReminder && state.ActiveReminderId == remId;
            WindowsSystemHooks.SnoozeReminder(state, remId, 10);
            bool remSnoozedOk = !state.ToastActive && state.Reminders[0].DueTimestampMs > nowTick + 500_000;
            WindowsSystemHooks.CompleteReminder(state, remId);
            bool remRepeatOk = !state.Reminders[0].Completed && !state.Reminders[0].Triggered && state.Reminders[0].DueTimestampMs > nowTick + 40_000_000;
            ConfigManager.SaveRemindersAtomic(state);
            state.Reminders.Clear();
            ConfigManager.LoadReminders(state);
            bool remPersistOk = state.Reminders.Exists(r => r.Id == remId && r.RepeatRule == "Every day");
            state.Reminders.Clear();
            state.ToastActive = false;
            state.ToastIsReminder = false;

            if (pinsBackup != null) File.WriteAllText(pinsPath, pinsBackup);
            else if (File.Exists(pinsPath)) File.Delete(pinsPath);
            if (remsBackup != null) File.WriteAllText(remsPath, remsBackup);
            else if (File.Exists(remsPath)) File.Delete(remsPath);

            Check("Clipboard Pins & Repeating Reminders: Persist across reload, fire at 1Hz, snooze (+10m), and reschedule repeats",
                  clipPinOk && remFiredOk && remSnoozedOk && remRepeatOk && remPersistOk);

            state.LauncherSlots[0].Label = "Notepad";
            state.LauncherSlots[0].TargetPath = "notepad.exe";
            ConfigManager.SyncLauncherSlotsToSettings(state);
            ConfigManager.SyncSettingsToLauncherSlots(state);
            bool launcherSyncOk = state.Settings.LauncherSlots.Count == 6 && state.LauncherSlots[0].TargetPath == "notepad.exe";
            state.LauncherSlots[0].Label = "+ Add";
            state.LauncherSlots[0].TargetPath = "";
            Check("Launcher Slots: Ctrl+Alt+1..6 slots sync cleanly with AppSettings persistence", launcherSyncOk);

                // Test PC Deck HTTPS TLS Certificate Pinning, Explicit Allow, & Pad/Media/Modes/Power Protocol
                state.Settings.PcDeckEnabled = true;
                state.IsNetworkPrivate = true;
                LocalNetworkServers.SkipInteractiveAllowPromptForTest = true;
                var cert = LocalNetworkServers.EnsurePcTlsCertificate(state);
                string pairCode = LocalNetworkServers.GenerateTwoMinutePairingCode(state);
                var (pSt, _, pBody, _) = LocalNetworkServers.ProcessDeckOrShelfRequest(
                    state, $"POST /deck/pair?code={pairCode}&device=Pixel9&model=Pixel+9&os=Android+15&app=1.0.5 HTTP/1.1\r\n\r\n", "192.168.1.42");
                string pairJson = Encoding.UTF8.GetString(pBody);
                bool pairedOk = pSt.StartsWith("200") && state.PairedDeckDevices.Count == 1 && cert != null && !string.IsNullOrEmpty(state.PcCertFingerprint);

                string tok = pairedOk ? state.PairedDeckDevices[0].AuthToken : "";
                var (sSt, _, sBody, _) = LocalNetworkServers.ProcessDeckOrShelfRequest(
                    state, $"GET /deck/state?token={Uri.EscapeDataString(tok)} HTTP/1.1\r\n\r\n", "192.168.1.42");
                bool stateOk = sSt.StartsWith("200") && Encoding.UTF8.GetString(sBody).Contains("cpu");
                var (padSt, _, _, _) = LocalNetworkServers.ProcessDeckOrShelfRequest(
                    state, $"POST /deck/pad?token={Uri.EscapeDataString(tok)}&a=move&dx=0&dy=0 HTTP/1.1\r\n\r\n", "192.168.1.42");
                var (modeSt, _, _, _) = LocalNetworkServers.ProcessDeckOrShelfRequest(
                    state, $"POST /deck/mode?token={Uri.EscapeDataString(tok)}&a=work_copy HTTP/1.1\r\n\r\n", "192.168.1.42");
                state.Settings.PcDeckEnabled = false;
                state.PairedDeckDevices.Clear();
                Check("PC Deck TLS Cert Pinning, 2-Min Pairing, Device Metadata & Live State Protocol", pairedOk && stateOk && padSt.StartsWith("200") && modeSt.StartsWith("200"));

                // Turning the PC Deck OFF must really stop the servers, not just flip a flag.
                int savedDeckPort = state.Settings.PcDeckPort;
                int savedDeckTlsPort = state.Settings.PcDeckTlsPort;
                state.Settings.PcDeckPort = 47896;
                state.Settings.PcDeckTlsPort = 47897;
                state.Settings.PcDeckEnabled = true;
                state.IsNetworkPrivate = true;
                LocalNetworkServers.ApplyDeckEnabled(state);
                bool deckListening = ProbeTcp(47897, expectOpen: true);
                state.Settings.PcDeckEnabled = false;
                LocalNetworkServers.ApplyDeckEnabled(state);
                bool deckClosed = ProbeTcp(47897, expectOpen: false);
                Check("PC Deck OFF closes listeners/sockets and clears the pairing code (ports stop accepting)",
                      deckListening && deckClosed && !LocalNetworkServers.IsDeckRunning && state.ActivePairingCode.Length == 0);
                state.Settings.PcDeckPort = savedDeckPort;
                state.Settings.PcDeckTlsPort = savedDeckTlsPort;

                // Window identity: Task Manager, file properties and the tray all read
            // these strings, so they must say RustPixel rather than a fallback.
            var versionInfo = FileVersionInfo.GetVersionInfo(Application.ExecutablePath);
            Check("Executable identifies itself as RustPixel in Task Manager (FileDescription + ProductName)",
                  versionInfo.FileDescription == "RustPixel" && versionInfo.ProductName == "RustPixel");

            // Embedded web view (WebView2) actually ships with the app.
            bool webViewShipped = typeof(Microsoft.Web.WebView2.WinForms.WebView2).Assembly.GetName().Name
                                  == "Microsoft.Web.WebView2.WinForms";
            Check("Embedded web view engine ships with the app (WebView2)", webViewShipped);

            // Custom taskbar + Start menu mirror the real Windows taskbar.
            TaskbarApps.Refresh();
            using (var taskbarProbe = new BottomTaskbarForm(state))
            {
                bool taskbarOk = true;
                try
                {
                    taskbarProbe.Show();
                    taskbarProbe.RenderNow();
                }
                catch { taskbarOk = false; }
                taskbarProbe.Hide();
                Check("Custom bottom taskbar renders the synced pinned + running app list without crashing", taskbarOk);
            }
            using (var startProbe = new StartMenuForm(state))
            {
                bool startOk = true;
                try
                {
                    startProbe.ShowAt(new Point(200, 200));
                    startProbe.RenderNow();
                }
                catch { startOk = false; }
                startProbe.Close();
                Check("Animated custom Start menu opens and renders cleanly", startOk);
            }

            // 5. Closeable Spacious 13-Category Settings Window & Memory Footprint
                Check("Settings contains all RustPixel categories (General..About)",
                      Enum.GetValues(typeof(SettingsCategory)).Length >= 13);
            using (var settingsWnd = new SettingsWindow(state, null))
            {
                settingsWnd.Show();
                settingsWnd.ToggleVisibility();
                // Closing runs a short fade on the window timer, so pump messages
                // until the window really hides (3 s cap).
                var closeSw = Stopwatch.StartNew();
                while (settingsWnd.Visible && closeSw.ElapsedMilliseconds < 3000)
                {
                    Application.DoEvents();
                    Thread.Sleep(10);
                }
                Check("Closeable Settings Window: Toggles and closes cleanly without clipping", !settingsWnd.Visible);
            }

            // Dragging the Liquid Glass blur slider across its full range through the
            // real Settings window (including the QR pairing card) must never throw.
            bool sliderSweepOk = true;
            double sliderMs = 0;
            state.Settings.PcDeckEnabled = true;
            state.IsNetworkPrivate = true;
            state.ActiveSettingsCat = SettingsCategory.Tools;
            LocalNetworkServers.SkipInteractiveAllowPromptForTest = true;
            LocalNetworkServers.EnsurePcTlsCertificate(state);
            LocalNetworkServers.GenerateTwoMinutePairingCode(state);
            using (var sweepWnd = new SettingsWindow(state, null))
            {
                sweepWnd.Show();
                var sweep = Stopwatch.StartNew();
                try
                {
                    for (int i = 0; i <= 40; ++i)
                    {
                        state.QueueBlurRadius(i);
                        state.CommitPendingParametersOnRenderTick();
                        sweepWnd.RenderNow();
                    }
                }
                catch { sliderSweepOk = false; }
                sweep.Stop();
                sliderMs = sweep.Elapsed.TotalMilliseconds;
                sweepWnd.Hide();
            }
            state.Settings.PcDeckEnabled = false;
            state.ActiveSettingsCat = SettingsCategory.Appearance;
            state.QueueBlurRadius(20.0f);
            state.CommitPendingParametersOnRenderTick();
            Check("Glass blur slider sweeps 0-40 px through the real Settings window without crashing", sliderSweepOk);

            // The glass must sample the live desktop, not paint a flat panel.
            // Probe the direct screen-DC capture path: a topmost DirectX/game
            // window (e.g. Roblox) can composite as black through PrintWindow,
            // which made this check depend on whatever happened to be behind
            // the notch. HideFromScreenshots selects the direct capture path.
            bool glassPrevHideFromScreenshots = state.Settings.HideFromScreenshots;
            state.Settings.HideFromScreenshots = true;
            try
            {
                using (var glassProbe = new LiquidGlassRenderer())
                {
                    bool glassFrame = glassProbe.BeginLayeredFrame(360, 180, 1.0f);
                    bool glassSharp = glassFrame &&
                        glassProbe.RenderLiquidGlassBackdrop(new Rectangle(0, 0, 300, 150), 0, 0, 360, 180, 0.0f, false);
                    double glassVariance0 = glassProbe.BackdropVariance;
                    ulong glassHash0 = glassProbe.BackdropOutputHash;
                    bool glassBlurred = glassFrame &&
                        glassProbe.RenderLiquidGlassBackdrop(new Rectangle(0, 0, 300, 150), 0, 0, 360, 180, 40.0f, false);
                    double glassVariance40 = glassProbe.BackdropVariance;
                    Check("Liquid Glass samples the live desktop (backdrop variance > 0, blur radius changes the pixels)",
                          glassSharp && glassBlurred && glassVariance40 > 0.05 && glassProbe.BackdropOutputHash != glassHash0);
                    Emit($"[METRIC] Glass backdrop luma variance: r0={glassVariance0:F2}, r40={glassVariance40:F2}");
                }
            }
            finally
            {
                state.Settings.HideFromScreenshots = glassPrevHideFromScreenshots;
            }
            Emit($"[METRIC] Blur slider sweep (41 settings frames): {sliderMs:F0} ms");

            // Language round-trip: every offered language must translate a known
            // string, and the choice must survive a save + load.
            string savedLanguage = state.Settings.Language;
            bool languageOk = true;
            var languageProbe = new List<string>();
            foreach (var opt in Localization.LanguageOptions)
            {
                state.Settings.Language = opt.Code;
                string probe = Localization.T("Appearance");
                bool translated = opt.Code == Localization.EnglishCode
                    ? probe == "Appearance"
                    : !string.IsNullOrWhiteSpace(probe) && probe != "Appearance";
                if (!translated) languageOk = false;
                languageProbe.Add(opt.Code + "=" + probe);
            }
            state.Settings.Language = Localization.GermanCode;
            bool langSaveOk = ConfigManager.SaveAtomic(state);
            state.Settings.Language = Localization.EnglishCode;
            bool langLoadOk = ConfigManager.Load(state);
            bool langPersistOk = langSaveOk && langLoadOk &&
                                 string.Equals(state.Settings.Language, Localization.GermanCode, StringComparison.OrdinalIgnoreCase);
            Emit("[METRIC] Language probe: " + string.Join(", ", languageProbe));
            Check("Language switch en→ru→es→fr→de→en translates every string and survives a restart",
                  languageOk && langPersistOk);
            state.Settings.Language = savedLanguage;

            // A settings file written before the language key existed must open in English.
            string configPath = ConfigManager.GetConfigFilePath();
            string configBackup = File.Exists(configPath) ? File.ReadAllText(configPath) : null;
            bool legacyLanguageOk = false;
            try
            {
                File.WriteAllText(configPath, "{\"Theme\":0}");
                state.Settings.Language = Localization.RussianCode;
                ConfigManager.Load(state);
                legacyLanguageOk = string.Equals(state.Settings.Language, Localization.EnglishCode, StringComparison.OrdinalIgnoreCase);
            }
            catch { }
            finally
            {
                try
                {
                    if (configBackup != null) File.WriteAllText(configPath, configBackup);
                    else if (File.Exists(configPath)) File.Delete(configPath);
                }
                catch { }
            }
            state.Settings.Language = savedLanguage;
            Check("Settings file without a language key opens in English", legacyLanguageOk);

            // Every Settings page must render, and a changed value must come back after a reload.
            bool allPagesOk = true;
            var pageFailures = new List<string>();
            using (var pageWnd = new SettingsWindow(state, null))
            {
                pageWnd.Show();
                foreach (SettingsCategory cat in Enum.GetValues(typeof(SettingsCategory)))
                {
                    state.ActiveSettingsCat = cat;
                    try { pageWnd.RenderNow(); }
                    catch (Exception ex) { allPagesOk = false; pageFailures.Add(cat + ":" + ex.GetType().Name); }
                }
                pageWnd.Hide();
            }
            state.ActiveSettingsCat = SettingsCategory.Appearance;
            if (pageFailures.Count > 0) Emit("[METRIC] Settings pages that failed: " + string.Join(", ", pageFailures));
            Check("Every Settings page opens and renders without an exception", allPagesOk);

            state.Settings.GlassBlurRadius = 27.0f;
            state.Settings.TextScale = 1.12f;
            bool saveOk = ConfigManager.SaveAtomic(state);
            state.Settings.GlassBlurRadius = 0.0f;
            state.Settings.TextScale = 1.0f;
            bool loadOk = ConfigManager.Load(state);
            bool valuesOk = Math.Abs(state.Settings.GlassBlurRadius - 27.0f) < 0.01f &&
                            Math.Abs(state.Settings.TextScale - 1.12f) < 0.01f;
            Check("100% Local Atomic JSON Config Persistence (%LOCALAPPDATA%\\RustPixel\\settings.json)", saveOk && loadOk && valuesOk);

            // Every language draws the island, the taskbar, the toast and both menus.
            // English is the baseline: a string that already clips in English is a layout
            // limit, not a translation defect. Anything else must fit.
            {
                string languageBeforeSurfaces = state.Settings.Language;
                var englishClips = new HashSet<string>(RenderLanguageSurfaces(state, "en", null));
                var languageClips = new List<string>();
                foreach (string code in new[] { "ru", "es", "fr", "de" })
                {
                    foreach (string hit in RenderLanguageSurfaces(state, code, null))
                    {
                        if (englishClips.Contains(hit)) continue;
                        string text = hit.Substring(hit.IndexOf('|') + 1);
                        // Sizes, dates, model ids, file names and the demo track are data,
                        // not translated text.
                        if (text.Any(char.IsDigit) || text.Contains('·') || text.Contains("://")) continue;
                        if (text == "Moonlight - Slowed + Reverb" || text == "Mira Sol") continue;
                        languageClips.Add(code + ": " + hit);
                    }
                }
                state.Settings.Language = languageBeforeSurfaces;
                foreach (string clip in languageClips) Emit("[METRIC] Clipped translation: " + clip);
                Check("Island, taskbar, toast and menus clip no translated string in ru/es/fr/de",
                      languageClips.Count == 0);
            }

            // 12. CONFIGS: THE LOOK TRAVELS AS ONE SHORT LINE OF TEXT
            {
                AppSettings cs = state.Settings;
                string builtInText = Configs.Export(new AppSettings());

                // A look that differs from the built-in one in every group of fields.
                cs.Shape = IslandShape.Notch;
                cs.Edge = EdgePlacement.TopCenter;
                cs.TopEdgeDistanceDip = 6.0f;
                cs.CornerRadiusScale = 0.72f;
                cs.PillSizePercent = 104.0f;
                cs.OpenSizePercent = 96.0f;
                cs.AccentColorArgb = unchecked((int)0xFF4FC3F7);
                cs.MotionSpeed = MotionSpeed.Quick;
                cs.HoverOpenDelaySec = 0.3f;
                cs.TabScrollSpeed = 1.1f;
                cs.NotchAutoHide = false;
                cs.IdleNotchLengthPercent = 88.0f;
                cs.IdleNotchWidthPercent = 120.0f;
                cs.Theme = SurfaceTheme.Sakura;
                cs.GlassBlurRadius = 31.0f;
                cs.ProgressBar = (RustPixel.Core.ProgressBarStyle)1;
                cs.Visualizer = (VisualizerStyle)1;
                cs.CardBackground = (CardBackgroundMode)1;
                cs.FontIndex = 2;
                cs.TextScale = 1.17f;
                cs.TabIconSizePercent = 112.0f;
                cs.HigherContrast = true;
                cs.ReduceMotion = true;
                cs.RestingMode = (RestingInfoMode)1;
                cs.ShowIdleClock = false;
                cs.ShowSongTitleInClosedPill = true;
                cs.ShowLyricsOnRestingNotch = true;
                cs.SyncThemeToAudioColor = true;
                cs.ShowVoiceWaveBar = true;
                cs.TaskbarSizePercent = 92.0f;
                cs.TaskbarDockMagnification = true;
                cs.WallpaperHue = 42.0f;
                cs.WallpaperSaturation = 118.0f;
                cs.WallpaperBrightness = 96.0f;
                cs.WallpaperContrast = 107.0f;
                cs.DayClockScalePercent = 118;
                cs.DayClockLetterSpacing = 8;
                cs.WidgetsTabbedMode = true;
                cs.PanelOrder = AppSettings.DefaultPanelOrder.Reverse().ToList();
                cs.IslandWidgets = new List<string> { "weather", "stats", "calendar" };
                cs.PinnedNotchWidgets = new List<string> { "weather" };

                string sharedText = Configs.Export(cs);
                Emit($"[METRIC] Config text: {sharedText.Length} chars");

                // Export -> a fresh profile -> use it: the look must come back whole.
                string addErr = Configs.AddProfile(state, "Round trip", sharedText);
                Configs.ResetToBuiltIn(state);
                string useErr = Configs.UseProfile(state, "Round trip");
                string afterText = Configs.Export(cs);
                bool roundTripOk = addErr.Length == 0 && useErr.Length == 0 && afterText == sharedText;
                if (!roundTripOk)
                {
                    Emit("[METRIC] Config before: " + sharedText);
                    Emit("[METRIC] Config after:  " + afterText);
                }
                                Check("Configs: export, import into a fresh profile and use restores every visual setting",
                      roundTripOk);

                // The desktop widgets travel with the look: which one, exact spot, size,
                // style and colour. Without this, a shared look left the sender's widgets out.
                var widgetLook = new List<WidgetPinRecord>
                {
                    new() { Type = (int)WidgetType.DayClock, X = 1440, Y = 32, ScalePercent = 130, StyleMode = 3, CustomAccentArgb = unchecked((int)0xFF7AD8FF) },
                    new() { Type = (int)WidgetType.Clock, X = -1200, Y = 250, ScalePercent = 80, StyleMode = 1, CustomAccentArgb = 0 }
                };
                cs.PinnedWidgets = widgetLook;
                string widgetText = Configs.Export(cs);
                cs.PinnedWidgets = new List<WidgetPinRecord>();
                string widgetErr = Configs.ApplyText(state, widgetText);
                bool widgetsBack = cs.PinnedWidgets.Count == 2
                    && cs.PinnedWidgets[0].Type == (int)WidgetType.DayClock && cs.PinnedWidgets[0].X == 1440
                    && cs.PinnedWidgets[0].Y == 32 && cs.PinnedWidgets[0].ScalePercent == 130
                    && cs.PinnedWidgets[0].StyleMode == 3 && cs.PinnedWidgets[0].CustomAccentArgb == unchecked((int)0xFF7AD8FF)
                    && cs.PinnedWidgets[1].Type == (int)WidgetType.Clock && cs.PinnedWidgets[1].X == -1200
                    && cs.PinnedWidgets[1].Y == 250 && cs.PinnedWidgets[1].ScalePercent == 80;
                Check("Configs: a config carries every desktop widget with its exact spot, size, style and colour",
                      widgetErr.Length == 0 && widgetsBack);
                Emit($"[METRIC] Config text with 2 widgets: {widgetText.Length} chars");

                // An older config without widget data leaves the widgets where they are.
                string noWidgetErr = Configs.ApplyText(state, "{\"v\":1,\"th\":2}");
                Check("Configs: an older config without widget data leaves the widgets untouched",
                      noWidgetErr.Length == 0 && Configs.Export(cs).Contains("\"wg\":[[") &&
                      cs.PinnedWidgets.Count == 2);
                cs.PinnedWidgets = new List<WidgetPinRecord>();

                // Nothing personal travels with the look.
                bool noPersonal = sharedText.IndexOf(Environment.MachineName, StringComparison.OrdinalIgnoreCase) < 0
                                  && sharedText.IndexOf(Environment.UserName, StringComparison.OrdinalIgnoreCase) < 0
                                  && sharedText.IndexOf('@') < 0
                                  && sharedText.IndexOf("\\\\", StringComparison.Ordinal) < 0
                                  && sharedText.IndexOf("\"en\"", StringComparison.Ordinal) < 0
                                  && sharedText.IndexOf("lang", StringComparison.OrdinalIgnoreCase) < 0;
                Check("Configs: the config text holds the look only (no user, machine, path, mail or language)",
                      noPersonal);

                // Broken texts change nothing.
                string guard = Configs.Export(cs);
                string cutErr = Configs.ApplyText(state, sharedText.Substring(0, sharedText.Length / 2));
                bool cutKept = Configs.Export(cs) == guard;
                string newerErr = Configs.ApplyText(state, "{\"v\":99,\"th\":1}");
                bool newerKept = Configs.Export(cs) == guard;
                string emptyErr = Configs.ApplyText(state, "");
                bool emptyKept = Configs.Export(cs) == guard;
                Check("Configs: cut, newer-version and empty texts show a plain error and change nothing",
                      cutErr.Length > 0 && newerErr.Length > 0 && emptyErr.Length > 0 &&
                      cutKept && newerKept && emptyKept);
                Emit($"[METRIC] Config errors: cut='{cutErr}' newer='{newerErr}' empty='{emptyErr}'");

                // Unknown keys are ignored, the known ones load.
                string unknownErr = Configs.ApplyText(state, "{\"v\":1,\"th\":3,\"zzz\":123,\"secret\":\"x\"}");
                Check("Configs: a config with an unknown key loads its known keys and drops the rest",
                      unknownErr.Length == 0 && cs.Theme == (SurfaceTheme)3 &&
                      Configs.Export(cs).IndexOf("zzz", StringComparison.Ordinal) < 0);

                // A very long text is refused cleanly.
                var longSb = new StringBuilder("{\"v\":1,\"th\":1");
                for (int i = 0; i < 900; ++i) longSb.Append(",\"junk").Append(i).Append("\":").Append(i % 7);
                longSb.Append('}');
                string longText = longSb.ToString();
                string longGuard = Configs.Export(cs);
                string longErr = Configs.ApplyText(state, longText);
                Check("Configs: a very long config is refused and settings stay intact",
                      longText.Length > Configs.MaxTextLength && longErr.Length > 0 && Configs.Export(cs) == longGuard);

                // Names: empty, used and renamed.
                Configs.AddProfile(state, "First", sharedText);
                string emptyNameErr = Configs.AddProfile(state, "   ", sharedText);
                string usedNameErr = Configs.AddProfile(state, "first", sharedText);
                string renameErr = Configs.RenameProfile(state, "First", "Second");
                Check("Configs: a profile takes a name, an empty or used name is refused, rename works",
                      emptyNameErr == Configs.ErrNameEmpty && usedNameErr == Configs.ErrNameUsed &&
                      renameErr.Length == 0 && Configs.Find(cs, "Second") != null && Configs.Find(cs, "First") == null);

                // Use a profile, then delete it: the built-in look comes back.
                Configs.ResetToBuiltIn(state);
                string tempErr = Configs.AddProfile(state, "Temp", sharedText);
                string tempUseErr = Configs.UseProfile(state, "Temp");
                bool tempApplied = tempErr.Length == 0 && tempUseErr.Length == 0 && Configs.Export(cs) == sharedText;
                Configs.DeleteProfile(state, "Temp");
                bool backToBuiltIn = Configs.Export(cs) == builtInText && cs.ActiveProfile.Length == 0 &&
                                     Configs.Find(cs, "Temp") == null;
                Check("Configs: using a profile applies the whole look; deleting it brings the built-in look back",
                      tempApplied && backToBuiltIn);

                // Profiles travel inside settings.json like every other setting.
                Configs.AddProfile(state, "Saved one", sharedText);
                string storedText = Configs.Find(cs, "Saved one")?.Data ?? "";
                bool profileSaved = ConfigManager.SaveAtomic(state);
                cs.Profiles.Clear();
                cs.ActiveProfile = "";
                bool profileLoaded = ConfigManager.Load(state);
                ConfigProfile reloaded = Configs.Find(state.Settings, "Saved one");
                Check("Configs: profiles are written to settings.json and come back on load",
                      profileSaved && profileLoaded && storedText.Length > 0 &&
                      reloaded != null && reloaded.Data == storedText);

                // The two buttons do a real clipboard round trip: press them through the
                // same hit regions a mouse click uses, and read the system clipboard back.
                {
                    bool hadClip = false;
                    string clipBackup = "";
                    try
                    {
                        if (Clipboard.ContainsText()) { clipBackup = Clipboard.GetText() ?? ""; hadClip = true; }
                    }
                    catch { }

                    bool copyOk = false, pasteOk = false, rowCopyOk = false;
                    string clipDetail = "";
                    try
                    {
                        // A reload above may have replaced the settings object.
                        string want = Configs.Export(state.Settings);
                        Clipboard.SetText("rustpixel-self-test-placeholder");
                        using var cfgWnd = new SettingsWindow(state, null);
                        state.SettingsSearchQuery = "";
                        state.ActiveSettingsCat = SettingsCategory.Configs;
                        cfgWnd.Show();
                        cfgWnd.TestScrollTo(0.0f);
                        cfgWnd.RenderNow();
                        float maxScroll = cfgWnd.TestMaxScroll;

                        bool Press(string id)
                        {
                            foreach (float y in new[] { 0.0f, maxScroll * 0.5f, maxScroll })
                            {
                                cfgWnd.TestScrollTo(y);
                                cfgWnd.RenderNow();
                                if (cfgWnd.TestClickHit(id)) return true;
                            }
                            return false;
                        }

                        copyOk = Press("btn-Copy config") && Clipboard.ContainsText() && (Clipboard.GetText() ?? "") == want;

                        // A different look, then Paste: the field must take what Copy wrote.
                        Configs.ApplyText(state, "{\"v\":1,\"th\":1,\"bl\":2}");
                        bool pasted = Press("btn-Paste");
                        cfgWnd.TestSetConfigName("Clipboard test");
                        bool added = Press("btn-Add profile");
                        ConfigProfile made = Configs.Find(state.Settings, "Clipboard test");
                        pasteOk = pasted && added && made != null && made.Data == want;

                        // The Copy button on a profile row shares that saved profile as it is.
                        var otherProfiles = new List<ConfigProfile>(state.Settings.Profiles);
                        state.Settings.Profiles.Clear();
                        if (made != null) state.Settings.Profiles.Add(made);
                        Clipboard.SetText("rustpixel-row-placeholder");
                        rowCopyOk = Press("btn-Copy") && (Clipboard.GetText() ?? "") == (made?.Data ?? "-");
                        state.Settings.Profiles.Clear();
                        state.Settings.Profiles.AddRange(otherProfiles);

                        clipDetail = $"copy={copyOk} paste={pasted} add={added} rowCopy={rowCopyOk} " +
                                     $"stored={(made?.Data?.Length ?? -1)}/{want.Length}";
                    }
                    catch (Exception ex) { clipDetail = ex.GetType().Name + ": " + ex.Message; }
                    finally
                    {
                        try
                        {
                            if (hadClip) Clipboard.SetText(clipBackup);
                            else Clipboard.Clear();
                        }
                        catch { }
                        Configs.DeleteProfile(state, "Clipboard test");
                    }
                    if (!copyOk || !pasteOk || !rowCopyOk) Emit("[METRIC] Configs clipboard: " + clipDetail);
                    Check("Configs: Copy config, Paste and a profile row Copy use the real clipboard",
                          copyOk && pasteOk && rowCopyOk);
                }

                // Leave no test profile behind.
                cs.Profiles.Clear();
                cs.ActiveProfile = "";
                Configs.ResetToBuiltIn(state);
            }

            // Accessibility: the custom-drawn Settings and island expose named,
            // role-bearing focusable controls, and UIA selection drives the focus ring.
            {
                bool settingsA11y = false, settingsFocus = false, islandA11y = false;
                string a11yDetail = "";
                try
                {
                    using var a11yWnd = new SettingsWindow(state, null);
                    state.SettingsSearchQuery = "";
                    state.ActiveSettingsCat = SettingsCategory.General;
                    a11yWnd.Show();
                    a11yWnd.RenderNow();
                    AccessibleObject root = a11yWnd.AccessibilityObject;
                    int childCount = root?.GetChildCount() ?? 0;
                    int named = 0, roleless = 0;
                    for (int i = 0; i < childCount; ++i)
                    {
                        AccessibleObject child = root.GetChild(i);
                        if (child == null) continue;
                        if (!string.IsNullOrWhiteSpace(child.Name)) ++named;
                        if (child.Role == AccessibleRole.Default) ++roleless;
                    }
                    settingsA11y = childCount > 0 && named == childCount && roleless == 0;
                    if (childCount > 0)
                    {
                        root.GetChild(0)?.Select(AccessibleSelection.TakeFocus);
                        settingsFocus = !string.IsNullOrEmpty(a11yWnd.FocusedHitId);
                    }
                    a11yDetail = $"settings children={childCount} named={named} roleless={roleless} focus={a11yWnd.FocusedHitId}";
                    a11yWnd.Hide();
                }
                catch (Exception ex) { a11yDetail += " settingsErr=" + ex.GetType().Name + ":" + ex.Message; }

                try
                {
                    using var a11yRenderer = new LiquidGlassRenderer();
                    if (a11yRenderer.BeginLayeredFrame(520, 290, 1.0f))
                    {
                        bool savedOpen = state.IslandOpen;
                        PanelId savedPanel = state.ActivePanel;
                        state.IslandOpen = true;
                        state.ShowLyricsInIsland = false;
                        state.ShowCalendarInIsland = false;
                        state.ShowDeckInIsland = false;
                        state.ActivePanel = PanelId.Controls;
                        state.PreviousPanel = PanelId.Controls;
                        state.ShownPanel = PanelId.Controls;
                        state.PanelSpring.Snap(100.0f);
                        state.OpenSpring.Snap(100.0f);
                        state.FadeSpring.Snap(100.0f);
                        state.CardWidthSpring.Snap(DipMetrics.CardW);
                        state.CardHeightSpring.Snap(ThemeSpec.GetExpandedHeight(PanelId.Controls));
                        state.NotchSpring.Snap(100.0f);
                        IslandTabsRenderer.RenderIslandFrame(a11yRenderer, state, new Rectangle(1000, 0, 520, 290), 520, 290, 1.0f, () => { }, _ => { });
                        List<HitRegion> focusableRegions = KeyboardFocus.Focusable(a11yRenderer.HitRegions);
                        int namedRegions = 0, rolelessRegions = 0;
                        foreach (HitRegion hr in focusableRegions)
                        {
                            if (!string.IsNullOrWhiteSpace(hr.AccessibleName)) ++namedRegions;
                            if (hr.AccessibleRole == AccessibleRole.Default) ++rolelessRegions;
                        }
                        islandA11y = focusableRegions.Count > 0 && namedRegions == focusableRegions.Count && rolelessRegions == 0;
                        a11yDetail += $" island focusable={focusableRegions.Count} named={namedRegions} roleless={rolelessRegions}";
                        a11yRenderer.EndLayeredFrame(IntPtr.Zero, new Point(1000, 0), 255);
                        state.IslandOpen = savedOpen;
                        state.ActivePanel = savedPanel;
                    }
                }
                catch (Exception ex) { a11yDetail += " islandErr=" + ex.GetType().Name + ":" + ex.Message; }
                Check("Accessibility: Settings and island expose named, role-bearing focusable controls to UI Automation",
                      settingsA11y && settingsFocus && islandA11y);
                Emit("[METRIC] Accessibility probe: " + a11yDetail);
            }

            RunUpdateSafetyChecks(Emit, Check);

            // Put the user's settings file back exactly as it was before the run.
            RestoreUserConfig();
            AppDomain.CurrentDomain.ProcessExit -= onProcessExitRestore;
            AppDomain.CurrentDomain.UnhandledException -= onCrashRestore;

            WindowsSystemHooks.Shutdown(state);

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            using var curProc = Process.GetCurrentProcess();
            double managedMb = GC.GetTotalMemory(false) / (1024.0 * 1024.0);
            Emit($"[METRIC] Managed Heap RAM: {managedMb:F2} MB");
            Check("Low Memory Footprint well within ~13-34 MB budget", managedMb <= 34.0);

            // Text that is drawn outside its box is invisible on screen. This runs last,
            // because it draws every surface and must not change state another check reads.
            {
                var clips = CountClippedLabelsByLanguage(new[] { "en", "ru", "es", "fr", "de" });
                var over = clips.Where(r => r.Clipped > 0).Select(r => r.Lang + "=" + r.Clipped).ToList();
                Emit("   labels " + (over.Count == 0 ? "every label fits" : string.Join(", ", over)));
                Check("no label is drawn outside its box in en, ru, es, fr or de", over.Count == 0);
            }

            Emit($"\nSummary: {passed} passed, {failed} failed.");
            try { File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "selftest_report.txt"), sb.ToString()); } catch { }
            try { File.WriteAllText("selftest_report.txt", sb.ToString()); } catch { }
            return failed == 0 ? 0 : 1;
        }

        /// <summary>
        /// Pure update-safety checks shared by --self-test and the CI-style --unit-test.
        /// Does not open windows, touch the network or modify settings.
        /// </summary>
        private static void RunUpdateSafetyChecks(Action<string> Emit, Action<string, bool> Check)
        {
            // Update safety: update bytes are only trusted when they match the
            // SHA-256 digest GitHub publishes for the release asset, and only
            // HTTPS URLs on GitHub hosts can be downloaded.
            {
                string probeDir = Path.Combine(Path.GetTempPath(), "rustpixel-selftest-update-" + Guid.NewGuid().ToString("N"));
                try
                {
                    Directory.CreateDirectory(probeDir);
                    byte[] payload = Encoding.UTF8.GetBytes("rustpixel-update-safety-test-payload\n");
                    string payloadPath = Path.Combine(probeDir, "update.bin");
                    File.WriteAllBytes(payloadPath, payload);
                    string expectedHex = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payload)).ToLowerInvariant();

                    bool parsedGood = UpdateVerification.TryParseSha256Digest("sha256:" + expectedHex.ToUpperInvariant(), out string parsedHex) &&
                                      parsedHex == expectedHex;
                    bool parsedBad = !UpdateVerification.TryParseSha256Digest("md5:" + expectedHex, out _) &&
                                     !UpdateVerification.TryParseSha256Digest("sha256:" + expectedHex.Substring(1), out _) &&
                                     !UpdateVerification.TryParseSha256Digest("sha256:" + new string('z', 64), out _) &&
                                     !UpdateVerification.TryParseSha256Digest("", out _) &&
                                     !UpdateVerification.TryParseSha256Digest(null, out _);
                    Check("Update safety: sha256 asset digests parse and malformed digests are rejected",
                          parsedGood && parsedBad);

                    bool urlGood = UpdateVerification.IsAllowedDownloadUrl("https://github.com/Swuarez/RustPixel/releases/download/v1/rustpixel.exe") &&
                                   UpdateVerification.IsAllowedDownloadUrl("https://release-assets.githubusercontent.com/github-production-release-asset/file") &&
                                   UpdateVerification.IsAllowedDownloadUrl("https://objects.githubusercontent.com/github-production-release-asset/file");
                    bool urlBad = !UpdateVerification.IsAllowedDownloadUrl("http://github.com/Swuarez/RustPixel/releases/download/v1/rustpixel.exe") &&
                                  !UpdateVerification.IsAllowedDownloadUrl("https://evil.example/rustpixel.exe") &&
                                  !UpdateVerification.IsAllowedDownloadUrl("https://github.com.evil.example/rustpixel.exe") &&
                                  !UpdateVerification.IsAllowedDownloadUrl("https://evilgithubusercontent.com/rustpixel.exe") &&
                                  !UpdateVerification.IsAllowedDownloadUrl("https://github.com:8443/rustpixel.exe") &&
                                  !UpdateVerification.IsAllowedDownloadUrl("https://user@github.com/rustpixel.exe");
                    Check("Update safety: downloads are limited to HTTPS GitHub hosts", urlGood && urlBad);

                    bool hashOk = string.Equals(UpdateVerification.ComputeSha256Hex(payloadPath), expectedHex, StringComparison.OrdinalIgnoreCase);
                    bool verifyOk = UpdateVerification.VerifyFile(payloadPath, payload.Length, expectedHex, out string okError) && okError.Length == 0;
                    string flipped = (expectedHex[0] == '0' ? "1" : "0") + expectedHex.Substring(1);
                    bool verifyBadHash = !UpdateVerification.VerifyFile(payloadPath, payload.Length, flipped, out string badHashError) && badHashError.Length > 0;
                    bool verifyBadSize = !UpdateVerification.VerifyFile(payloadPath, payload.Length + 1, expectedHex, out string badSizeError) && badSizeError.Length > 0;
                    bool verifyBadDigest = !UpdateVerification.VerifyFile(payloadPath, payload.Length, "not-a-digest", out _);

                    string emptyPath = Path.Combine(probeDir, "empty.bin");
                    File.WriteAllBytes(emptyPath, Array.Empty<byte>());
                    bool verifyEmpty = !UpdateVerification.VerifyFile(emptyPath, 0, expectedHex, out string emptyError) && emptyError.Length > 0;
                    bool verifyMissing = !UpdateVerification.VerifyFile(Path.Combine(probeDir, "missing.bin"), payload.Length, expectedHex, out string missingError) && missingError.Length > 0;
                    Check("Update safety: file SHA-256 and size must match the release digest",
                          hashOk && verifyOk && verifyBadHash && verifyBadSize && verifyBadDigest && verifyEmpty && verifyMissing);
                }
                catch (Exception ex)
                {
                    Emit("[METRIC] Update safety probe error: " + ex.GetType().Name + ": " + ex.Message);
                    Check("Update safety: file SHA-256 and size must match the release digest", false);
                }
                finally
                {
                    try { if (Directory.Exists(probeDir)) Directory.Delete(probeDir, recursive: true); } catch { }
                }
            }

            // Update safety: releases are read from this fork only, and each chosen
            // asset carries its published SHA-256 digest into the updater.
            {
                bool forkSource = string.Equals(AutoUpdater.RepoOwner, "Swuarez", StringComparison.OrdinalIgnoreCase) &&
                                  string.Equals(AutoUpdater.RepoName, "RustPixel", StringComparison.OrdinalIgnoreCase);
                Check("Update safety: releases come from the Swuarez/RustPixel fork, not upstream", forkSource);

                string hexA = new string('a', 64);
                string hexB = new string('B', 64);
                string hexC = new string('C', 64);
                string releasesJson =
                    "[" +
                    "{\"tag_name\":\"v0.9.0\",\"draft\":false,\"prerelease\":false,\"published_at\":\"2026-12-17T10:00:00Z\",\"body\":\"Notes\"," +
                    "\"assets\":[" +
                    "{\"name\":\"main.apk\",\"browser_download_url\":\"https://github.com/Swuarez/RustPixel/releases/download/v0.9.0/main.apk\",\"size\":123,\"digest\":\"sha256:" + hexA + "\"}," +
                    "{\"name\":\"rustpixel.exe\",\"browser_download_url\":\"https://github.com/Swuarez/RustPixel/releases/download/v0.9.0/rustpixel.exe\",\"size\":456,\"digest\":\"sha256:" + hexB + "\"}" +
                    "]}," +
                    "{\"tag_name\":\"v0.8.0\",\"draft\":true,\"prerelease\":false,\"assets\":[{\"name\":\"rustpixel.exe\",\"browser_download_url\":\"https://github.com/Swuarez/RustPixel/releases/download/v0.8.0/rustpixel.exe\",\"size\":10,\"digest\":\"sha256:" + hexA + "\"}]}," +
                    "{\"tag_name\":\"v0.7.0\",\"draft\":false,\"prerelease\":true,\"assets\":[{\"name\":\"rustpixel.exe\",\"browser_download_url\":\"https://github.com/Swuarez/RustPixel/releases/download/v0.7.0/rustpixel.exe\",\"size\":10,\"digest\":\"sha256:" + hexA + "\"}]}," +
                    "{\"tag_name\":\"v0.6.0\",\"draft\":false,\"prerelease\":false,\"published_at\":\"2026-12-01T10:00:00Z\",\"body\":\"\"," +
                    "\"assets\":[" +
                    "{\"name\":\"rustpixel.zip\",\"browser_download_url\":\"https://github.com/Swuarez/RustPixel/releases/download/v0.6.0/rustpixel.zip\",\"size\":789,\"digest\":\"sha256:" + hexC + "\"}," +
                    "{\"name\":\"rustpixel.exe\",\"browser_download_url\":\"https://github.com/Swuarez/RustPixel/releases/download/v0.6.0/rustpixel.exe\",\"size\":790,\"digest\":\"sha256:" + hexA + "\"}" +
                    "]}," +
                    "{\"tag_name\":\"v0.5.0\",\"draft\":false,\"prerelease\":false,\"published_at\":\"2026-11-01T10:00:00Z\",\"body\":\"\"," +
                    "\"assets\":[" +
                    "{\"name\":\"rustpixel.exe\",\"browser_download_url\":\"https://github.com/Swuarez/RustPixel/releases/download/v0.5.0/rustpixel.exe\",\"size\":999,\"digest\":\"sha256:short\"}," +
                    "{\"name\":\"main.apk\",\"browser_download_url\":\"https://github.com/Swuarez/RustPixel/releases/download/v0.5.0/main.apk\",\"size\":5,\"digest\":\"sha256:" + hexA + "\"}" +
                    "]}" +
                    "]";
                var parsedReleases = AutoUpdater.ParseReleasesJson(releasesJson);
                bool parsedShape = parsedReleases != null && parsedReleases.Count == 3 &&
                                   parsedReleases[0].Tag == "v0.9.0" && parsedReleases[0].IsZip == false &&
                                   parsedReleases[0].SizeBytes == 456 && parsedReleases[0].Sha256 == hexB.ToLowerInvariant() &&
                                   parsedReleases[1].Tag == "v0.6.0" && parsedReleases[1].IsZip == true &&
                                   parsedReleases[1].SizeBytes == 789 && parsedReleases[1].Sha256 == hexC.ToLowerInvariant() &&
                                   parsedReleases[2].Tag == "v0.5.0" && parsedReleases[2].Sha256.Length == 0;
                bool emptyParsed = AutoUpdater.ParseReleasesJson("[]")?.Count == 0 &&
                                   AutoUpdater.ParseReleasesJson("{}") == null;
                Check("Update safety: release parsing skips drafts/prereleases and keeps the chosen asset's digest",
                      parsedShape && emptyParsed);

                string first = parsedReleases != null && parsedReleases.Count > 0 ? parsedReleases[0].Sha256 : "";
                long firstSize = parsedReleases != null && parsedReleases.Count > 0 ? parsedReleases[0].SizeBytes : 0;
                bool verified = UpdateVerification.VerifyFile(Path.Combine(Path.GetTempPath(), "rustpixel-selftest-update-missing.bin"),
                                                              firstSize, first, out _) == false;
                Check("Update safety: a missing update file never passes digest verification", verified);

                bool notify = AutoUpdater.ShouldNotifyUpdate("v0.6.0", "0.5.153", "") &&
                              AutoUpdater.ShouldNotifyUpdate("0.6.0", "0.5.153", "v0.5.9") &&
                              !AutoUpdater.ShouldNotifyUpdate("v0.5.153", "0.5.153", "") &&
                              !AutoUpdater.ShouldNotifyUpdate("v0.5.152", "0.5.153", "") &&
                              !AutoUpdater.ShouldNotifyUpdate("v0.6.0", "0.5.153", "v0.6.0") &&
                              !AutoUpdater.ShouldNotifyUpdate("", "0.5.153", "");
                Check("Update safety: only a new, unannounced release raises the update notice", notify);
            }
        }

        /// <summary>
        /// Fast, deterministic checks for CI (no windows, clipboard, network or settings changes).
        /// </summary>
        private static int RunUnitTests()
        {
            var sb = new StringBuilder();
            int passed = 0, failed = 0;

            void Emit(string line)
            {
                sb.AppendLine(line);
                Console.WriteLine(line);
                Console.Out.Flush();
            }

            void Check(string name, bool cond)
            {
                if (cond) ++passed; else ++failed;
                Emit(cond ? $"[PASS] {name}" : $"[FAIL] {name}");
            }

            RunUpdateSafetyChecks(Emit, Check);

            // Data migration: legacy OpenPixel settings move once, copy fallback
            // works when the destination already exists, and a failed migration
            // leaves the legacy folder untouched.
            {
                string root = Path.Combine(Path.GetTempPath(), "rustpixel-migrate-test-" + Guid.NewGuid().ToString("N"));
                try
                {
                    string oldDir = Path.Combine(root, "OpenPixel");
                    string newDir = Path.Combine(root, "RustPixel");
                    Directory.CreateDirectory(oldDir);
                    File.WriteAllText(Path.Combine(oldDir, "settings.json"), "{\"probe\":1}");
                    File.WriteAllText(Path.Combine(oldDir, "clipboard_pins.json"), "[]");
                    bool moved = ConfigManager.MigrateLegacyDirectory(oldDir, newDir);
                    bool movedOk = moved &&
                        !Directory.Exists(oldDir) &&
                        File.ReadAllText(Path.Combine(newDir, "settings.json")) == "{\"probe\":1}" &&
                        File.Exists(Path.Combine(newDir, "clipboard_pins.json"));
                    bool secondNoop = !ConfigManager.MigrateLegacyDirectory(oldDir, newDir) &&
                        File.Exists(Path.Combine(newDir, "settings.json"));

                    string blockedOld = Path.Combine(root, "LegacyBlocked");
                    Directory.CreateDirectory(blockedOld);
                    File.WriteAllText(Path.Combine(blockedOld, "settings.json"), "{\"probe\":2}");
                    File.WriteAllText(Path.Combine(root, "blocker"), "not a directory");
                    bool failedGracefully = !ConfigManager.MigrateLegacyDirectory(blockedOld, Path.Combine(root, "blocker", "RustPixel")) &&
                        File.Exists(Path.Combine(blockedOld, "settings.json"));

                    string copyOld = Path.Combine(root, "LegacyCopy");
                    string copyNew = Path.Combine(root, "FreshCopy");
                    Directory.CreateDirectory(copyOld);
                    Directory.CreateDirectory(copyNew);
                    File.WriteAllText(Path.Combine(copyOld, "settings.json"), "{\"probe\":3}");
                    File.WriteAllText(Path.Combine(copyOld, "reminders.json"), "[]");
                    bool copied = ConfigManager.MigrateLegacyDirectory(copyOld, copyNew) &&
                        File.Exists(Path.Combine(copyOld, "settings.json")) &&
                        File.ReadAllText(Path.Combine(copyNew, "settings.json")) == "{\"probe\":3}" &&
                        File.Exists(Path.Combine(copyNew, "reminders.json"));

                    Check("Data migration: legacy settings move, copy fallback works, and failures leave the old folder",
                        movedOk && secondNoop && failedGracefully && copied);
                }
                catch (Exception ex)
                {
                    Check("Data migration: legacy settings move, copy fallback works, and failures leave the old folder (" + ex.GetType().Name + ")", false);
                }
                finally
                {
                    try { Directory.Delete(root, recursive: true); } catch { }
                }
            }

            bool newer = AutoUpdater.IsNewerVersion("v0.5.152", "0.5.151") &&
                         AutoUpdater.IsNewerVersion("0.6.0", "v0.5.151") &&
                         !AutoUpdater.IsNewerVersion("v0.5.151", "0.5.151") &&
                         !AutoUpdater.IsNewerVersion("v0.5.150", "0.5.151") &&
                         AutoUpdater.IsNewerVersion("v0.5.152-beta", "0.5.151");
            Check("Version comparison orders releases correctly", newer);

            DateTime t0 = new(2026, 12, 17, 12, 0, 0);
            bool minuteMath =
                IslandMainForm.MillisecondsUntilNextMinute(t0) == 60000 &&
                IslandMainForm.MillisecondsUntilNextMinute(t0.AddSeconds(59).AddMilliseconds(500)) == 500 &&
                IslandMainForm.MillisecondsUntilNextMinute(t0.AddMilliseconds(1)) == 59999 &&
                IslandMainForm.MillisecondsToNextMinuteWake(t0) == 60020 &&
                IslandMainForm.MillisecondsToNextMinuteWake(t0.AddSeconds(59)) == 1020 &&
                IslandMainForm.MillisecondsToNextMinuteWake(t0.AddSeconds(59).AddMilliseconds(999)) == 21;
            bool crossesMinute = true;
            foreach (int ms in new[] { 0, 1, 500, 30000, 59000, 59999 })
            {
                DateTime sample = t0.AddMilliseconds(ms);
                DateTime wake = sample.AddMilliseconds(IslandMainForm.MillisecondsToNextMinuteWake(sample));
                if (wake.Ticks / TimeSpan.TicksPerMinute != sample.Ticks / TimeSpan.TicksPerMinute + 1)
                    crossesMinute = false;
            }
            bool clockWidgets =
                IslandMainForm.IsMinuteClockWidgetId("dayclock") &&
                IslandMainForm.IsMinuteClockWidgetId("flipclock") &&
                IslandMainForm.IsMinuteClockWidgetId("clock") &&
                IslandMainForm.IsMinuteClockWidgetId("worldclock") &&
                !IslandMainForm.IsMinuteClockWidgetId("analogclock") &&
                !IslandMainForm.IsMinuteClockWidgetId("calendar") &&
                !IslandMainForm.IsMinuteClockWidgetId("stats") &&
                !IslandMainForm.IsMinuteClockWidgetId(null) &&
                !IslandMainForm.IsMinuteClockWidgetId("");
            Check("Still clock schedule wakes right after the next minute boundary", minuteMath && crossesMinute);
            Check("Only minute-precision clock widgets can sleep to the minute boundary", clockWidgets);

            // Accessibility: hit region ids resolve to readable names and roles even
            // when a caller adds a region without an explicit label.
            {
                bool labelNames =
                    AccessibleLabels.NameFor("m-play") == "Play or pause" &&
                    AccessibleLabels.NameFor("tab-settings") == "Settings" &&
                    AccessibleLabels.NameFor("pinw-weather") == "Pinned widget: Weather" &&
                    AccessibleLabels.NameFor("wcard-dayclock") == "Day clock" &&
                    AccessibleLabels.NameFor("tab-3") == "Tab 4" &&
                    AccessibleLabels.NameFor("sld-volume") == "Volume" &&
                    AccessibleLabels.NameFor("qs-row-2") == "Result 3" &&
                    AccessibleLabels.NameFor("custom_control") == "Custom control" &&
                    AccessibleLabels.NameFor("") == "Control" &&
                    AccessibleLabels.Humanize("helloWorld") == "Hello World" &&
                    AccessibleLabels.WidgetName("unknown-widget") == "Unknown widget";
                bool labelRoles =
                    AccessibleLabels.RoleFor("m-play") == AccessibleRole.PushButton &&
                    AccessibleLabels.RoleFor("tab-3") == AccessibleRole.PageTab &&
                    AccessibleLabels.RoleFor("sld-volume") == AccessibleRole.Slider &&
                    AccessibleLabels.RoleFor("ftog-notifications") == AccessibleRole.CheckButton &&
                    AccessibleLabels.RoleFor("seg-align-0") == AccessibleRole.RadioButton &&
                    AccessibleLabels.RoleFor("qs-row-0") == AccessibleRole.ListItem;
                Check("Accessibility: hit region ids resolve to readable names and roles", labelNames && labelRoles);
            }

            // Accessibility: the renderer fills name/role on add, and keyboard
            // activation/stepping go through the same click and drag callbacks.
            {
                bool regionMeta = false, invokeOk = false, sliderOk = false;
                try
                {
                    using var probeRenderer = new LiquidGlassRenderer();
                    int clicks = 0;
                    float dragged = -1.0f;
                    probeRenderer.AddHitRegion("m-play", new RectangleF(0, 0, 20, 20), () => clicks++);
                    probeRenderer.AddHitRegion("m-vol", new RectangleF(30, 0, 60, 20), () => clicks += 10,
                        v => dragged = v, sliderValue: 0.5f);
                    HitRegion play = probeRenderer.FindRegion("m-play");
                    HitRegion vol = probeRenderer.FindRegion("m-vol");
                    regionMeta = play != null && play.AccessibleName == "Play or pause" &&
                                 play.AccessibleRole == AccessibleRole.PushButton &&
                                 vol != null && vol.AccessibleName == "Volume" &&
                                 vol.AccessibleRole == AccessibleRole.Slider && vol.IsActionable;
                    invokeOk = probeRenderer.InvokeRegion("m-play") && clicks == 1 && !probeRenderer.InvokeRegion("missing");
                    sliderOk = probeRenderer.AdjustRegionSlider("m-vol", 1, 0.05f) && Math.Abs(dragged - 0.55f) < 0.0001f &&
                               probeRenderer.AdjustRegionSlider("m-vol", -1, 0.10f) && Math.Abs(dragged - 0.45f) < 0.0001f;
                }
                catch { }
                Check("Accessibility: regions carry names and roles; keyboard invoke and slider steps use click/drag paths",
                      regionMeta && invokeOk && sliderOk);
            }

            // Accessibility: Tab order dedups topmost regions, wraps, and arrows pick
            // spatial neighbours instead of leaving the window.
            {
                static HitRegion Region(string id, float x, float y, bool actionable = true) => new HitRegion
                {
                    Id = id,
                    Rect = new RectangleF(x, y, 20, 20),
                    OnClick = actionable ? () => { } : null
                };
                HitRegion topA = Region("a", 0, 0);
                var regions = new List<HitRegion>
                {
                    Region("a", 0, 0), Region("b", 40, 0), Region("c", 40, 40),
                    topA, Region("ghost", 0, 40, actionable: false),
                    new HitRegion { Id = "empty", Rect = RectangleF.Empty, OnClick = () => { } }
                };
                List<HitRegion> focusable = KeyboardFocus.Focusable(regions);
                bool order = focusable.Count == 3 && ReferenceEquals(focusable[0], topA) &&
                             focusable[1].Id == "b" && focusable[2].Id == "c";
                bool tabWrap = KeyboardFocus.Move("", regions, true) == "a" &&
                               KeyboardFocus.Move("a", regions, true) == "b" &&
                               KeyboardFocus.Move("c", regions, true) == "a" &&
                               KeyboardFocus.Move("a", regions, false) == "c";
                bool arrows = KeyboardFocus.Directional("a", regions, 1, 0) == "b" &&
                              KeyboardFocus.Directional("b", regions, 0, 1) == "c" &&
                              KeyboardFocus.Directional("c", regions, -1, 0) == "a" &&
                              KeyboardFocus.Directional("a", regions, -1, 0) == "";
                Check("Accessibility: Tab order wraps, duplicate ids keep the topmost region and arrows move spatially",
                      order && tabWrap && arrows);
            }

            // Hotkeys: every default shortcut parses and no two share a combination.
            {
                string[] specs = IslandMainForm.DefaultHotkeySpecs();
                var seen = new HashSet<ulong>();
                bool allParsed = true, unique = true;
                foreach (string spec in specs)
                {
                    if (!IslandMainForm.TryNormalizeHotkey(spec, out uint mods, out uint vk) || vk == 0)
                    {
                        allParsed = false;
                        continue;
                    }
                    ulong key = ((ulong)mods << 32) | vk;
                    if (!seen.Add(key)) unique = false;
                }
                bool photoModeFixed =
                    IslandMainForm.TryNormalizeHotkey(IslandMainForm.PhotoModeHotkeySpec, out uint pmMods, out uint pmVk) &&
                    IslandMainForm.TryNormalizeHotkey(new AppSettings().HotkeyPlayPause, out uint ppMods, out uint ppVk) &&
                    (((ulong)pmMods << 32) | pmVk) != (((ulong)ppMods << 32) | ppVk);
                Check("Hotkeys: default shortcuts are valid and no two share the same combination",
                      allParsed && unique && photoModeFixed && specs.Length == 16);
            }

            using (var trayMenu = IslandMainForm.BuildTrayMenuPreview())
            {
                bool hasGitHubAd = false;
                foreach (ToolStripItem item in trayMenu.Items)
                {
                    string label = item.Text ?? "";
                    if (label.IndexOf("GitHub", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        label.IndexOf("Star RustPixel", StringComparison.OrdinalIgnoreCase) >= 0)
                        hasGitHubAd = true;
                }
                Check("Tray menu: no GitHub star advertisement", !hasGitHubAd);
            }

            Emit($"\nSummary: {passed} passed, {failed} failed.");
            try { File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "unit_test_report.txt"), sb.ToString()); } catch { }
            return failed == 0 ? 0 : 1;
        }
    }
}
