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
using RustPixel.Core;
using RustPixel.Rendering;
using Windows.ApplicationModel;
using Windows.Devices.Radios;
using Windows.Graphics.Imaging;
using Windows.Media.Control;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace RustPixel.Services
{
    // ========================================================================
    // Real Windows System Hooks (Zero Placeholders)
    // - CoreAudio IAudioEndpointVolume + IAudioEndpointVolumeCallback + IMMNotificationClient + IAudioMeterInformation
    // - Display Brightness (WMI WmiMonitorBrightness + scaled DDC/CI per target monitor)
    // - WinRT SMTC Media Sessions + Real Artwork + Dominant Color + Store App Icons + Seek + LRCLIB Lyrics
    // - Real PDH GPU Engine Utilization + per-process display-present FPS (with *Available flags)
    // - Win32 NonPackaged + UWP Packaged Privacy Sensors (Mic, Camera, Screen Capture)
    // - Global Multi-Mic Mute (Ctrl+Alt+M) + USB Reconnect Resilience + Muted-Mic Speaking Notice
    // - Free Buff (JsonDocument) + Claude Code, Codex, Antigravity, Hermes, Custom Agents + Exited-Process Pruning
    // - Persistent Tabbed Clipboard (Text, Links, Images + WinRT OCR, Files) & File Shelf Drag-In / Multi-Drag-Out
    // - 1 Hz Reminders Scheduler (Snooze, Done, Repeats) & Real Quick Toggles (Wi-Fi, BT, Night Light, Focus, Power)
    // - Monitor-Aware Screenshot, Translucent Region Snip, Color Picker & Media Foundation H.264 MP4 Screen Recorder
    // ========================================================================
    public static partial class WindowsSystemHooks
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct SYSTEM_POWER_STATUS
        {
            public byte ACLineStatus;
            public byte BatteryFlag;
            public byte BatteryLifePercent;
            public byte SystemStatusFlag;
            public int BatteryLifeTime;
            public int BatteryFullLifeTime;
        }

        [DllImport("kernel32.dll")]
        private static extern bool GetSystemPowerStatus(ref SYSTEM_POWER_STATUS status);

        [DllImport("kernel32.dll")]
        private static extern int GetCurrentThreadId();

        public static int CurrentOsThreadId() => GetCurrentThreadId();

        private static int _hasBatteryProbe = -1;

        // A PC has a battery only when Windows reports one. A desktop answers "no system
        // battery" on every read, so the battery widget and every battery percentage must
        // stay off that machine. Probed once, then cached.
        public static bool HasBattery
        {
            get
            {
                int cached = System.Threading.Volatile.Read(ref _hasBatteryProbe);
                if (cached >= 0) return cached != 0;
                bool has = false;
                try
                {
                    PowerStatus ps = System.Windows.Forms.SystemInformation.PowerStatus;
                    has = ps.BatteryChargeStatus != BatteryChargeStatus.NoSystemBattery ||
                          (ps.BatteryLifePercent > 0.0f && ps.BatteryLifePercent <= 1.0f);
                }
                catch { }
                if (!has)
                {
                    try
                    {
                        var raw = new SYSTEM_POWER_STATUS();
                        // BatteryFlag 128 means the machine reports no system battery at all.
                        if (GetSystemPowerStatus(ref raw) && (raw.BatteryFlag & 128) == 0 && raw.BatteryFlag != 0)
                            has = true;
                    }
                    catch { }
                }
                System.Threading.Volatile.Write(ref _hasBatteryProbe, has ? 1 : 0);
                return has;
            }
        }
        private static ulong _prevIdleTime;
        // While a real fullscreen app is running, shell overlays (Start menu, search,
        // taskbar flyouts) open above it without ending the slim notch state.
        private static IntPtr _fullscreenLatchHwnd = IntPtr.Zero;
        private static IntPtr _lastGlassFgHwnd = IntPtr.Zero;
        private static bool _lastRealFgWasDesktop = true;
        private static long _lastMicActiveMs = 0;
        private static string _lastMicAppName = "";
        private static ulong _prevKernelTime;
        private static ulong _prevUserTime;
        private static long _prevNetInBytes;
        private static long _prevNetOutBytes;
        private static long _prevNetTickMs;

        private static short _prevCapsState;
        private static short _prevNumState;
        private static short _prevScrollState;

        private static readonly HttpClient SharedHttp = CreateSharedHttpClient();
        private static readonly object MediaLock = new();
        private static GlobalSystemMediaTransportControlsSessionManager _smtcManager;
        private static GlobalSystemMediaTransportControlsSession _activeSmtcSession;
        private static GlobalSystemMediaTransportControlsSession _subscribedSmtcSession;
        private static Windows.Foundation.TypedEventHandler<GlobalSystemMediaTransportControlsSession, PlaybackInfoChangedEventArgs> _playbackChangedHandler;
        private static Windows.Foundation.TypedEventHandler<GlobalSystemMediaTransportControlsSession, MediaPropertiesChangedEventArgs> _propsChangedHandler;
        private static Windows.Foundation.TypedEventHandler<GlobalSystemMediaTransportControlsSession, TimelinePropertiesChangedEventArgs> _timelineChangedHandler;
        private static bool _smtcInitialized = false;
        private static string _cachedMediaArtKey = "";
        private static string _cachedAppIconId = "";
        private static DateTimeOffset _unknownDurTrackStartUtc = DateTimeOffset.UtcNow;
        private static CancellationTokenSource _lyricsCts;
        private static Action _uiWakeCallback;

        // PDH GPU Engine telemetry
        private static readonly object TelemetryLock = new();
        private static IntPtr _pdhQuery = IntPtr.Zero;
        private static IntPtr _pdhGpuCounter = IntPtr.Zero;
        private static bool _pdhInitialized = false;
        private static long _lastGpuPollMs = 0;
        private static long _lastAudioSyncMs = 0;
        private static long _lastDiskSampleMs = 0;
        private static float _lastDiskPct = 0.0f;

        // DWM FPS telemetry (legacy fallback; the counters stop advancing on
        // modern flip-model desktops, so real FPS comes from display presents below)
        private static ulong _prevDwmFramesDisplayed = 0;
        private static ulong _prevDwmFramesPresented = 0;
        private static long _prevDwmTickMs = 0;
        private static long _lastDwmProgressMs = 0;

        // Per-process FPS from D3DKMT display-source present counters.
        // DWM composition counters read 0 on Windows 11, but the kernel still
        // counts every frame a game queues to the monitor, including exclusive
        // fullscreen / independent flip and OpenGL/Vulkan presents (Minecraft).
        private static readonly object PresentFpsLock = new();
        private static readonly byte[] PresentStatsBuffer = new byte[4096];
        private static readonly List<LUID> AdapterLuids = new();
        private static readonly HashSet<string> PresentQueryInvalid = new();
        private static IntPtr _presentFpsProcess = IntPtr.Zero;
        private static uint _presentFpsPid = 0;
        private static long _presentFpsTickMs = 0;
        private static long _presentFpsLastProgressMs = 0;
        private static ulong _presentFpsFrames = 0;
        private static float _presentFpsValue = 0.0f;
        private static bool _presentFpsAvailable = false;
        private static long _adapterLuidsTickMs = 0;

        // CoreAudio device-switch & muted-mic notice guards
        private static long _lastMutedMicNoticeMs = 0;
        private static bool _wasMicActiveLastTick = false;

        // Brightness cache
        private static int _lastBrightnessMonitorIndex = -1;
        private static long _lastBrightnessRefreshMs = 0;

        // Quick-toggle change detection (mirrors UI direct mutations to real OS hooks)
        private static bool _toggleBaselineInit = false;
        private static bool _lastSyncedWifi = true;
        private static bool _lastSyncedBt = true;
        private static bool _lastSyncedFocus = false;
        private static int _lastSyncedPower = 1;
        private static bool _lastSyncedRecording = false;
        private static bool _nightLightAppliedByApp = false;

        // Clipboard self-copy suppression
        private static long _suppressClipboardUntilMs = 0;
        private static string _lastClipboardSignature = "";

        // Screen recording (Media Foundation MP4)
        private static readonly object RecLock = new();
        private static Thread _recThread;
        private static volatile bool _recStopRequested = false;
        private static string _activeRecPath = "";

        private static HttpClient CreateSharedHttpClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
            try { client.DefaultRequestHeaders.UserAgent.ParseAdd($"RustPixel/{AutoUpdater.CurrentVersion}"); } catch { }
            return client;
        }

        public static void SetUiWakeCallback(Action callback) => _uiWakeCallback = callback;

        // Background services ask the island to repaint after they update state.
        public static void RequestUiWake() => NotifyUiWake();

        private static void NotifyUiWake()
        {
            try { _uiWakeCallback?.Invoke(); } catch { }
        }

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        public static void Initialize(GlobalAppState state)
        {
            // Fixed hardware fact: set before the first frame so a desktop never flashes
            // a battery widget or a battery percentage.
            try { state.Telemetry.HasBattery = HasBattery; } catch { }
            _prevCapsState = Win32Layered.GetKeyState(0x14);   // VK_CAPITAL
            _prevNumState = Win32Layered.GetKeyState(0x90);    // VK_NUMLOCK
            _prevScrollState = Win32Layered.GetKeyState(0x91); // VK_SCROLL

            if (GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user))
            {
                _prevIdleTime = ToUInt64(idle);
                _prevKernelTime = ToUInt64(kernel);
                _prevUserTime = ToUInt64(user);
            }

            // Offload heavy WMI / PDH / COM / SMTC initialization to a background thread so
            // the notch renders its first frame immediately instead of blocking startup for 1-2s.
            _ = Task.Run(() =>
            {
                try { CoreAudioInterop.EnsureRegistered(state, NotifyUiWake); } catch { }
                try { SyncSystemAudioState(state, allowPopup: false); } catch { }
                try { InitializePdhGpuCounter(); } catch { }
                try
                {
                    if (ReadMonitorBrightnessLevel(state, out float br))
                    {
                        lock (state.SyncRoot)
                        {
                            state.MonitorBrightness = br;
                            state.BrightnessSupported = true;
                        }
                    }
                }
                catch { }
                try { SyncInitialSystemToggles(state); } catch { }
                try { NativeOsd.StartBrightnessWatcher(state); } catch { }
                try { if (!RustPixel.Dbg.Off("media")) InitializeSmtcAsync(state); } catch { }
                try { PollRealMediaSession(state); } catch { }
                try { PollCodingAgents(state); } catch { }
                RequestUiWake();
            });
        }

        public static void Shutdown(GlobalAppState state)
        {
            try { StopScreenRecording(state); } catch { }
            try { NativeOsd.Shutdown(); } catch { }
            try { UI.TrayIcons.Shutdown(); } catch { }
            try { CoreAudioInterop.Shutdown(); } catch { }
            try { _lyricsCts?.Cancel(); } catch { }
            try
            {
                if (_nightLightAppliedByApp)
                {
                    SetNightLightEnabled(false);
                    _nightLightAppliedByApp = false;
                }
            }
            catch { }
            lock (TelemetryLock)
            {
                if (_pdhQuery != IntPtr.Zero)
                {
                    try { PdhCloseQuery(_pdhQuery); } catch { }
                    _pdhQuery = IntPtr.Zero;
                    _pdhGpuCounter = IntPtr.Zero;
                    _pdhInitialized = false;
                }
            }
        }

        private static readonly HashSet<IntPtr> _affinityApplied = new();
        private static readonly HashSet<IntPtr> _registeredOwnedWindows = new();

        public static void RegisterOwnedWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            lock (_registeredOwnedWindows) { _registeredOwnedWindows.Add(hwnd); }
        }

        public static void UnregisterOwnedWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            lock (_registeredOwnedWindows) { _registeredOwnedWindows.Remove(hwnd); }
        }

        // Every visible window the app owns (island, taskbar, WorkerW desktop widgets, settings)
        // must carry the same capture-exclusion affinity as the glass surface.
        private static bool? _lastExcludeDecision;

        public static void ApplyCaptureAffinityToOwnedWindows(GlobalAppState state)
        {
            uint ownPid = (uint)Environment.ProcessId;

            // The answer can flip while the process runs (the screenshot setting is
            // toggled, or Snipping Tool starts and stops capturing), so every window
            // gets told again whenever it does.
            bool exclude = ShouldExcludeFromCapture(state);
            if (_lastExcludeDecision != exclude)
            {
                _lastExcludeDecision = exclude;
                _affinityApplied.Clear();
            }

            // 1. Update ONLY visible top-level windows owned by this process (notch, taskbar, settings).
            // Never call SetWindowDisplayAffinity on hidden/unshown WinForms windows — DWM composites a white ghost box at (0,0)!
            Win32Layered.EnumWindows((hwnd, _) =>
            {
                Win32Layered.GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid == ownPid && Win32Layered.IsWindowVisible(hwnd) && _affinityApplied.Add(hwnd))
                {
                    ApplyWindowCaptureAffinity(hwnd, state);
                }
                return true;
            }, IntPtr.Zero);

            // 2. Also update WorkerW-parented child windows (DesktopWidgetForm), which EnumWindows skips!
            IntPtr[] extra;
            lock (_registeredOwnedWindows)
            {
                extra = new IntPtr[_registeredOwnedWindows.Count];
                _registeredOwnedWindows.CopyTo(extra);
            }
            foreach (IntPtr hwnd in extra)
            {
                if (hwnd != IntPtr.Zero && Win32Layered.IsWindow(hwnd) && _affinityApplied.Add(hwnd))
                {
                    ApplyWindowCaptureAffinity(hwnd, state);
                }
            }
        }

        public static bool ShouldExcludeFromCapture(GlobalAppState state)
        {
            // Keep everything (notch, widgets, taskbar, wallpaper) visible in screenshots, OBS,
            // and Discord by default, without ever freezing Liquid Glass or disabling auto-hide.
            SkiaLiquidGlass.FreezeBackdropCapture = false;
            lock (state.SyncRoot)
            {
                return state.Settings.HideFromScreenshots;
            }
        }

        public static void ApplyWindowCaptureAffinity(IntPtr hwnd, GlobalAppState state)
        {
            if (hwnd == IntPtr.Zero || !Win32Layered.IsWindow(hwnd)) return;
            bool exclude = ShouldExcludeFromCapture(state);
            Win32Layered.SetWindowDisplayAffinity(hwnd, exclude ? Win32Layered.WDA_EXCLUDEFROMCAPTURE : Win32Layered.WDA_NONE);
        }

        // Fullscreen is not the same thing as a game. These desktop apps commonly run
        // borderless/fullscreen (or cover an auto-hidden taskbar) and must never be
        // mistaken for a game and trigger the FPS strip.
        public static bool IsKnownNonGameDesktopApp(string appName)
        {
            if (string.IsNullOrWhiteSpace(appName)) return false;
            string n = appName.Trim().ToLowerInvariant();
            if (n.EndsWith(".exe", StringComparison.Ordinal)) n = n[..^4];

            // Electron/WebView shells sometimes ship versioned or vendor-suffixed exe
            // names (ChatGPT-Desktop, Claude-Setup...), so match those families too.
            if (n.Contains("chatgpt") || n.Contains("claude") || n.Contains("copilot") ||
                n.Contains("perplexity") || n.Contains("msedgewebview2") || n.Contains("discord") ||
                n.Contains("telegram") || n.Contains("whatsapp") || n.Contains("streamlabs") ||
                n.Contains("obs-studio") || n.Contains("obs64"))
                return true;

            switch (n)
            {
                // AI assistants, chat and productivity
                case "chatgpt": case "claude": case "copilot": case "perplexity":
                case "gemini": case "grok": case "monica": case "cursor":
                case "windsurf": case "zed": case "notion": case "obsidian":
                case "evernote": case "logseq": case "slack": case "discord":
                case "discordptb": case "discordcanary": case "teams": case "ms-teams":
                case "zoom": case "webex": case "telegram": case "whatsapp":
                case "signal": case "skype": case "line": case "viber": case "wechat":
                // Browsers (fullscreen video, presentations, web apps)
                case "chrome": case "msedge": case "firefox": case "brave": case "opera":
                case "opera_gx": case "vivaldi": case "arc": case "chromium": case "thorium":
                case "waterfox": case "librewolf": case "zen": case "safari": case "iexplore":
                // Editors, 3D/CAD and office
                case "code": case "code - insiders": case "devenv": case "rider64": case "idea64":
                case "pycharm64": case "webstorm64": case "goland64": case "clion64":
                case "phpstorm64": case "rubymine64": case "datagrip64": case "sublime_text":
                case "notepad++": case "notepad": case "wordpad": case "winword": case "excel":
                case "powerpnt": case "onenote": case "outlook": case "acrobat": case "acrord32":
                case "photoshop": case "illustrator": case "figma": case "canva": case "gimp":
                case "krita": case "inkscape": case "mspaint": case "paint": case "blender":
                // Media players and capture/streaming tools
                case "spotify": case "tidal": case "deezer": case "amazon music": case "vlc":
                case "mpv": case "wmplayer": case "music.ui": case "video.ui": case "plex":
                case "plexamp": case "potplayermini64": case "foobar2000": case "aimp":
                case "itunes": case "obs64": case "obs32": case "streamlabs": case "twitchstudio":
                // Windows shell, settings and remote desktop
                case "explorer": case "applicationframehost": case "systemsettings":
                case "photos": case "calculator": case "taskmgr": case "mstsc":
                case "anydesk": case "teamviewer": case "parsec": case "rustdesk":
                    return true;
                default:
                    return false;
            }
        }

        // Screen capture tools draw a fullscreen overlay and grab the desktop. They
        // must never be mistaken for a fullscreen app (that hid the notch mid-snip),
        // and our own windows must stay capturable while they run.
        public static bool IsScreenCaptureToolName(string appName)
        {
            if (string.IsNullOrWhiteSpace(appName)) return false;
            string n = appName.ToLowerInvariant();
            return n.Contains("snipping") || n.Contains("screensketch") ||
                   n.Contains("screenclippinghost") || n.Contains("snip & sketch") ||
                   n.Contains("sharex") || n.Contains("greenshot") || n.Contains("lightshot");
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        private static bool IsSnippingWindowTitle(string title)
        {
            if (string.IsNullOrWhiteSpace(title)) return false;
            string t = title.ToLowerInvariant();
            return t.Contains("snipping tool") || t.Contains("snip & sketch") || t.Contains("screen snipping");
        }

        private static long _lastVisibleSnipCheckMs = 0;
        private static bool _visibleSnipWindow = false;

        public static bool IsScreenCaptureToolActive(GlobalAppState state)
        {
            lock (state.SyncRoot)
            {
                if (state.Settings.ScreenshotModeBypass) return true;
                if (IsScreenCaptureToolName(state.Sensors.ScreenAppName)) return true;
            }

            IntPtr fg = Win32Layered.GetForegroundWindow();
            if (fg != IntPtr.Zero)
            {
                Win32Layered.GetWindowThreadProcessId(fg, out uint pid);
                try
                {
                    using var proc = Process.GetProcessById((int)pid);
                    if (IsScreenCaptureToolName(proc.ProcessName)) return true;
                }
                catch { }
                var titleSb = new StringBuilder(128);
                if (GetWindowTextW(fg, titleSb, titleSb.Capacity) > 0 && IsSnippingWindowTitle(titleSb.ToString()))
                    return true;
            }

            // Detect an actually VISIBLE, non-minimized Snipping Tool window (including Win11
            // ApplicationFrameHost-hosted "Snipping Tool"), ignoring sleeping background processes.
            long now = Environment.TickCount64;
            if (now - _lastVisibleSnipCheckMs >= 350)
            {
                _lastVisibleSnipCheckMs = now;
                bool visible = false;
                var titleSb = new StringBuilder(128);
                Win32Layered.EnumWindows((hwnd, _) =>
                {
                    if (!Win32Layered.IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;
                    const int DWMWA_CLOAKED = 14;
                    if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                        return true;
                    titleSb.Clear();
                    if (GetWindowTextW(hwnd, titleSb, titleSb.Capacity) > 0 && IsSnippingWindowTitle(titleSb.ToString()))
                    {
                        visible = true;
                        return false;
                    }
                    return true;
                }, IntPtr.Zero);
                _visibleSnipWindow = visible;
            }
            return _visibleSnipWindow;
        }

        // ====================================================================
        // Real CoreAudio Master Volume & Mute + Callbacks + Multi-Mic Mute
        // ====================================================================
        public static void SyncSystemAudioState(GlobalAppState state, bool allowPopup)
        {
            try
            {
                if (CoreAudioInterop.TryGetDefaultEndpointState(isCapture: false, out string devId, out float scalar, out bool muted))
                {
                    float newVolPct = MathF.Round(Math.Clamp(scalar, 0.0f, 1.0f) * 100.0f);
                    lock (state.SyncRoot)
                    {
                        bool deviceChanged = !string.IsNullOrEmpty(state.ActiveAudioRenderDeviceId) &&
                                             devId != state.ActiveAudioRenderDeviceId;
                        bool inSwitchGuard = CoreAudioInterop.IsInDeviceSwitchGuard();
                        bool volChanged = MathF.Abs(newVolPct - state.MasterVolume) >= 1.0f ||
                                          muted != state.MasterOutputMuted;

                        state.ActiveAudioRenderDeviceId = devId;
                        state.MasterVolume = newVolPct;
                        state.MasterOutputMuted = muted;

                        if (allowPopup && state.AudioBaselineInitialized && volChanged && !deviceChanged && !inSwitchGuard && !state.IslandOpen)
                        {
                            ShowVolumeToastLocked(state, newVolPct, muted);
                        }
                        state.AudioBaselineInitialized = true;
                    }
                }

                if (CoreAudioInterop.TryGetEffectiveMicMuted(out bool micMuted))
                {
                    // If any live audio peak is detected on capture, mic is definitely live (not muted).
                    if (micMuted && CoreAudioInterop.TryGetCapturePeakLevel() > 0.01f)
                        micMuted = false;
                    lock (state.SyncRoot)
                    {
                        state.GlobalMicMuted = micMuted;
                    }
                }
            }
            catch { }
        }

        internal static void ShowVolumeToastLocked(GlobalAppState state, float volPct, bool muted)
        {
            if (state == null || !state.Settings.VolumeInIsland) return;
            state.ToastPopupType = TopPopupType.Volume;
            state.ToastProgress01 = muted ? 0.0f : (volPct / 100.0f);
            state.ToastTitle = muted ? "Muted" : $"{(int)volPct}%";
            state.ToastSubtitle = "Volume";
            state.ToastAccent = Color.FromArgb(255, 239, 237, 232);
            state.ToastIsReminder = false;
            state.ToastActive = true;
            state.ToastExpireMs = ConfigManager.GetTickMs() + 2200;
        }

        public static void SetMasterVolume(GlobalAppState state, float volume0to100, bool showPopup = true)
        {
            float clamped = MathF.Round(Math.Clamp(volume0to100, 0.0f, 100.0f));
            // State and popup first and together, so no frame animates the level before the popup exists.
            lock (state.SyncRoot)
            {
                state.MasterVolume = clamped;
                if (clamped > 0.0f) state.MasterOutputMuted = false;

                if (showPopup && !state.IslandOpen)
                {
                    ShowVolumeToastLocked(state, clamped, state.MasterOutputMuted);
                }
            }

            try
            {
                CoreAudioInterop.TrySetDefaultEndpointVolume(isCapture: false, clamped / 100.0f, unmuteIfPositive: clamped > 0.0f);
            }
            catch { }
        }

        public static void ToggleMasterOutputMute(GlobalAppState state, bool showPopup = false)
        {
            bool nextMute;
            lock (state.SyncRoot)
            {
                nextMute = !state.MasterOutputMuted;
                state.MasterOutputMuted = nextMute;
                if (showPopup && !state.IslandOpen) ShowVolumeToastLocked(state, state.MasterVolume, nextMute);
            }
            try { CoreAudioInterop.TrySetDefaultEndpointMute(isCapture: false, nextMute); } catch { }
        }

        public static void SetGlobalMicMute(GlobalAppState state, bool mute, bool showNotice = true)
        {
            lock (state.SyncRoot)
            {
                state.GlobalMicMuted = mute;
                if (mute) state.MicPeakLevel = 0.0f;
            }

            try
            {
                CoreAudioInterop.TrySetAllCaptureEndpointsMute(mute);
            }
            catch { }

            if (showNotice)
            {
                lock (state.SyncRoot)
                {
                    if (state.Settings.ShowGlobalMuteNotice)
                    {
                        state.ToastPopupType = TopPopupType.MicMute;
                        state.ToastTitle = mute ? "muted" : "unmuted";
                        state.ToastSubtitle = "Ctrl+Alt+M";
                        state.ToastAccent = mute ? Color.FromArgb(255, 255, 69, 58) : Color.FromArgb(255, 48, 209, 88);
                        state.ToastIsReminder = false;
                        state.ToastActive = true;
                        state.ToastExpireMs = ConfigManager.GetTickMs() + (long)(state.Settings.NoticeDurationSec * 1000.0f);
                    }
                }
            }
        }

        public static void ToggleGlobalMicMute(GlobalAppState state)
        {
            bool newMute;
            lock (state.SyncRoot) newMute = !state.GlobalMicMuted;
            SetGlobalMicMute(state, newMute, showNotice: true);
        }

        public static void PushNotification(
            GlobalAppState state, string appName, string title, string body, Color accent,
            int processId = 0, string targetUrl = "", bool showNotchToast = true)
        {
            if (state == null || !state.Settings.NotificationsInIsland || (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(body))) return;
            // Respect user-excluded notification apps
            var excluded = state.Settings.ExcludedNotificationApps;
            if (excluded != null && excluded.Count > 0 && !string.IsNullOrWhiteSpace(appName))
            {
                foreach (string ex in excluded)
                {
                    if (!string.IsNullOrWhiteSpace(ex) &&
                        appName.Contains(ex.Trim(), StringComparison.OrdinalIgnoreCase))
                        return;
                }
            }
            long nowMs = ConfigManager.GetTickMs();
            bool inserted = false;
            lock (state.SyncRoot)
            {
                // Deduplicate identical alerts within 20 seconds so false/duplicate bursts never spam the notch
                for (int i = 0; i < Math.Min(6, state.Notifications.Count); ++i)
                {
                    var existing = state.Notifications[i];
                    if ((nowMs - existing.Id) < 20_000 &&
                        string.Equals(existing.Title, title, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(existing.Body, body, StringComparison.OrdinalIgnoreCase))
                    {
                        return;
                    }
                }

                state.Notifications.Insert(0, new NotificationItem
                {
                    Id = nowMs,
                    AppName = appName ?? "",
                    Title = title ?? "",
                    Body = body ?? "",
                    TimeStr = DateTime.Now.ToString(state.Settings.Use24HourClock ? "HH:mm" : "h:mm tt"),
                    RelativeStr = "now",
                    AccentColor = accent,
                    ProcessId = processId,
                    TargetUrl = targetUrl ?? ""
                });
                if (state.Notifications.Count > 24) state.Notifications.RemoveAt(state.Notifications.Count - 1);
                inserted = true;

                if (showNotchToast && !state.FocusModeEnabled)
                {
                    state.ToastPopupType = TopPopupType.Notice;
                    state.ToastTitle = string.IsNullOrWhiteSpace(title) ? appName : title;
                    state.ToastSubtitle = body ?? "";
                    state.ToastAccent = accent;
                    state.ToastIsReminder = false;
                    state.ToastStartMs = nowMs;
                    state.ToastActive = true;
                    state.ToastExpireMs = nowMs + (long)Math.Clamp(state.Settings.NoticeDurationSec * 1000.0f, 2200.0f, 10000.0f);
                }
            }
            if (inserted) NotifyUiWake();
        }

        public static bool IsCloaked(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            try
            {
                const int DWMWA_CLOAKED = 14;
                return DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloakedVal, sizeof(int)) == 0 && cloakedVal != 0;
            }
            catch { return false; }
        }

        /// <summary>
        /// Checks whether visible, non-cloaked app windows collectively cover the given monitor working area
        /// (e.g. a maximized window OR two side-by-side tiled/snapped windows). Samples a 16x12 grid.
        /// </summary>
        public static bool IsScreenCoveredByAppWindows(Rectangle workArea)
        {
            if (workArea.Width <= 32 || workArea.Height <= 32) return false;
            var rects = new List<Rectangle>();
            int ownPid = Environment.ProcessId;
            try
            {
                Win32Layered.EnumWindows((hwnd, _) =>
                {
                    try
                    {
                        if (!Win32Layered.IsWindowVisible(hwnd) || IsIconic(hwnd) || IsCloaked(hwnd)) return true;
                        long ex = Win32Layered.GetWindowLongPtr(hwnd, -20).ToInt64();
                        if ((ex & 0x80L) != 0 || (ex & 0x08000000L) != 0 || (ex & 0x20L) != 0) return true; // TOOLWINDOW | NOACTIVATE | TRANSPARENT
                        Win32Layered.GetWindowThreadProcessId(hwnd, out uint pid);
                        if (pid == 0 || (int)pid == ownPid) return true;
                        var clsSb = new StringBuilder(64);
                        Win32Layered.GetClassNameW(hwnd, clsSb, clsSb.Capacity);
                        string cls = clsSb.ToString();
                        if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd")
                            return true;
                        if (!Win32Layered.GetWindowRect(hwnd, out var rc)) return true;
                        var r = Rectangle.FromLTRB(rc.left, rc.top, rc.right, rc.bottom);
                        if (r.Width < 120 || r.Height < 120) return true;
                        var inter = Rectangle.Intersect(r, workArea);
                        if (inter.Width >= 80 && inter.Height >= 80) rects.Add(inter);
                    }
                    catch { }
                    return true;
                }, IntPtr.Zero);
            }
            catch { return false; }

            if (rects.Count == 0) return false;
            const int cols = 16, rows = 12;
            int covered = 0;
            int total = cols * rows;
            for (int gy = 0; gy < rows; ++gy)
            {
                int py = workArea.Top + (int)((gy + 0.5f) * workArea.Height / rows);
                for (int gx = 0; gx < cols; ++gx)
                {
                    int px = workArea.Left + (int)((gx + 0.5f) * workArea.Width / cols);
                    for (int i = 0; i < rects.Count; ++i)
                    {
                        if (rects[i].Contains(px, py)) { covered++; break; }
                    }
                }
            }
            return covered >= (int)(total * 0.90f);
        }

        [DllImport("shell32.dll")]
        private static extern int SHQueryUserNotificationState(out int pquns);

        [DllImport("user32.dll")]
        private static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsZoomed(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);

        [StructLayout(LayoutKind.Sequential)]
        private struct MonRect { public int left, top, right, bottom; }

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out MonRect lpRect);

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowTextLength(IntPtr hWnd);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

        private static bool HasMaximizedWindowOnMonitor(Rectangle notchBounds, uint ownPid)
        {
            if (notchBounds.Width <= 0 || notchBounds.Height <= 0) return false;
            bool found = false;
            long notchArea = Math.Max(1L, (long)notchBounds.Width * notchBounds.Height);
            try
            {
                EnumWindows((hWnd, _) =>
                {
                    if (hWnd == IntPtr.Zero || !IsWindowVisible(hWnd) || IsIconic(hWnd)) return true;
                    GetWindowThreadProcessId(hWnd, out uint pid);
                    if (pid == ownPid) return true;

                    // Skip tool windows, non-activating overlays, click-through layers, and untitled frames
                    int exStyle = GetWindowLong(hWnd, -20 /* GWL_EXSTYLE */);
                    if ((exStyle & 0x00000080 /* WS_EX_TOOLWINDOW */) != 0) return true;
                    if ((exStyle & 0x08000000 /* WS_EX_NOACTIVATE */) != 0) return true;
                    if ((exStyle & 0x00000020 /* WS_EX_TRANSPARENT */) != 0) return true;
                    if (GetWindowTextLength(hWnd) <= 0) return true;

                    if (DwmGetWindowAttribute(hWnd, 14 /* DWMWA_CLOAKED */, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                        return true;

                    var clsSb = new System.Text.StringBuilder(128);
                    GetClassName(hWnd, clsSb, clsSb.Capacity);
                    string cls = clsSb.ToString();
                    if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" ||
                        cls == "Shell_SecondaryTrayWnd" || cls == "NotifyIconOverflowWindow" ||
                        cls == "Windows.UI.Core.CoreWindow" || cls == "ForegroundStaging" ||
                        cls == "Xaml_WindowedPopupClass" || cls == "TaskListThumbnailWnd" ||
                        cls == "MultitaskingViewFrame" || cls == "tooltips_class32" || cls == "#32768")
                        return true;

                    if (!IsZoomed(hWnd)) return true;
                    if (!GetWindowRect(hWnd, out MonRect rc)) return true;
                    int w = rc.right - rc.left;
                    int h = rc.bottom - rc.top;
                    if (w < 200 || h < 120) return true;

                    Rectangle overlap = Rectangle.Intersect(new Rectangle(rc.left, rc.top, w, h), notchBounds);
                    long ovArea = (long)overlap.Width * overlap.Height;
                    if (ovArea < (long)(notchArea * 0.50)) return true;

                    bool touchesTop = rc.top <= notchBounds.Top + 48 && w >= (int)(notchBounds.Width * 0.70f);
                    if (!touchesTop) return true;

                    // Exclude RustPixelPlayer (live video wallpaper), RustPixel, shell hosts, and wallpaper engines
                    try
                    {
                        using var p = Process.GetProcessById((int)pid);
                        string pn = p.ProcessName ?? "";
                        if (pn.Equals("RustPixelPlayer", StringComparison.OrdinalIgnoreCase) ||
                            pn.Equals("RustPixel", StringComparison.OrdinalIgnoreCase) ||
                            pn.Equals("SearchHost", StringComparison.OrdinalIgnoreCase) ||
                            pn.Equals("StartMenuExperienceHost", StringComparison.OrdinalIgnoreCase) ||
                            pn.Equals("ShellExperienceHost", StringComparison.OrdinalIgnoreCase) ||
                            pn.Equals("TextInputHost", StringComparison.OrdinalIgnoreCase) ||
                            pn.Equals("LockApp", StringComparison.OrdinalIgnoreCase) ||
                            pn.Equals("wallpaper32", StringComparison.OrdinalIgnoreCase) ||
                            pn.Equals("wallpaper64", StringComparison.OrdinalIgnoreCase) ||
                            pn.Equals("Lively", StringComparison.OrdinalIgnoreCase) ||
                            (pn.Equals("explorer", StringComparison.OrdinalIgnoreCase) && cls != "CabinetWClass" && cls != "ExploreWClass"))
                        {
                            return true;
                        }
                    }
                    catch { }

                    found = true;
                    return false;
                }, IntPtr.Zero);
            }
            catch { }
            return found;
        }

        public static void OpenNotificationTarget(NotificationItem n)
        {
            if (n == null) return;
            if (!string.IsNullOrWhiteSpace(n.TargetUrl))
            {
                try { Process.Start(new ProcessStartInfo(n.TargetUrl) { UseShellExecute = true }); return; } catch { }
            }

            IntPtr hwnd = IntPtr.Zero;
            if (n.ProcessId > 0)
            {
                try
                {
                    using var p = Process.GetProcessById(n.ProcessId);
                    if (p.MainWindowHandle != IntPtr.Zero) hwnd = p.MainWindowHandle;
                }
                catch { }
            }

            if (hwnd == IntPtr.Zero && !string.IsNullOrWhiteSpace(n.AppName))
            {
                string key = n.AppName.Trim().ToLowerInvariant();
                string alias = key switch
                {
                    var k when k.Contains("chrome") => "chrome",
                    var k when k.Contains("edge") => "msedge",
                    var k when k.Contains("firefox") => "firefox",
                    var k when k.Contains("brave") => "brave",
                    var k when k.Contains("opera") => "opera",
                    var k when k.Contains("visual studio code") || k == "vscode" => "code",
                    var k when k.Contains("discord") => "discord",
                    var k when k.Contains("spotify") => "spotify",
                    var k when k.Contains("telegram") => "telegram",
                    var k when k.Contains("whatsapp") => "whatsapp",
                    var k when k.Contains("slack") => "slack",
                    var k when k.Contains("teams") => "teams",
                    var k when k.Contains("steam") => "steam",
                    var k when k.Contains("outlook") => "olk",
                    var k when k.Contains("settings") => "systemsettings",
                    _ => key.Replace(" ", "")
                };
                try
                {
                    foreach (var p in Process.GetProcesses())
                    {
                        try
                        {
                            if (p.MainWindowHandle == IntPtr.Zero) continue;
                            string pname = (p.ProcessName ?? "").ToLowerInvariant();
                            string wtitle = (p.MainWindowTitle ?? "").ToLowerInvariant();
                            if (pname == alias || pname.Contains(alias) || alias.Contains(pname) ||
                                pname.Contains(key) || key.Contains(pname) ||
                                (!string.IsNullOrEmpty(wtitle) && (wtitle.Contains(key) || wtitle.Contains(alias))))
                            {
                                hwnd = p.MainWindowHandle;
                                break;
                            }
                        }
                        catch { }
                        finally { p.Dispose(); }
                    }
                }
                catch { }
            }

            if (hwnd != IntPtr.Zero)
            {
                try
                {
                    if (IsIconic(hwnd)) ShowWindowAsync(hwnd, 9); // SW_RESTORE
                    else ShowWindowAsync(hwnd, 5); // SW_SHOW
                    Win32Layered.SetForegroundWindow(hwnd);
                }
                catch { }
            }
        }

        // ====================================================================
        // Real Display Brightness (WMI + Scaled DDC/CI per Target Monitor)
        // ====================================================================
        public static Screen GetTargetScreen(GlobalAppState state)
        {
            Screen[] screens = Screen.AllScreens;
            if (screens.Length == 0) return Screen.PrimaryScreen;
            int idx = 0;
            if (state != null)
            {
                lock (state.SyncRoot) idx = Math.Clamp(state.Settings.MonitorIndex, 0, screens.Length - 1);
            }
            return screens[idx];
        }

        public static uint ScaleDdcBrightness(float pct0to100, uint minB, uint maxB)
        {
            if (maxB <= minB) return minB;
            float clamped = Math.Clamp(pct0to100, 0.0f, 100.0f);
            uint scaled = minB + (uint)MathF.Round((clamped / 100.0f) * (maxB - minB));
            return Math.Clamp(scaled, minB, maxB);
        }

        public static bool ReadMonitorBrightnessLevel(out float brightness0to100)
            => ReadMonitorBrightnessLevel(GlobalAppState.Instance, out brightness0to100);

        public static bool ReadMonitorBrightnessLevel(GlobalAppState state, out float brightness0to100)
        {
            brightness0to100 = 80.0f;
            Screen target = GetTargetScreen(state);

            // 1. Try DDC/CI on the target monitor first (external monitors & supported panels)
            if (TryReadDdcBrightness(target, out float ddcBr))
            {
                brightness0to100 = ddcBr;
                return true;
            }

            // 2. Try WMI WmiMonitorBrightness (internal laptop displays)
            if (TryReadWmiBrightness(target, out float wmiBr))
            {
                brightness0to100 = wmiBr;
                return true;
            }

            return false;
        }

        private static readonly object BrightnessWriteGate = new();
        private static float _pendingBrightness = -1.0f;
        private static Screen _pendingBrightnessScreen;
        private static GlobalAppState _pendingBrightnessState;
        private static bool _brightnessWriterRunning = false;
        private static long _lastSelfBrightnessWriteMs = 0;

        public static bool IsRecentSelfBrightnessWrite()
            => (ConfigManager.GetTickMs() - System.Threading.Volatile.Read(ref _lastSelfBrightnessWriteMs)) < 700;

        public static void SetMonitorBrightnessLevel(GlobalAppState state, float brightness0to100, bool showPopup = true)
        {
            float clamped = MathF.Round(Math.Clamp(brightness0to100, 0.0f, 100.0f));
            Screen target = GetTargetScreen(state);

            // Update UI state immediately (0ms UI latency) and coalesce DDC/CI + WMI writes on a background thread
            System.Threading.Volatile.Write(ref _lastSelfBrightnessWriteMs, ConfigManager.GetTickMs());
            lock (state.SyncRoot)
            {
                state.MonitorBrightness = clamped;
                if (showPopup && !state.IslandOpen)
                {
                    state.ToastPopupType = TopPopupType.Brightness;
                    state.ToastProgress01 = clamped / 100.0f;
                    state.ToastTitle = $"{(int)clamped}%";
                    state.ToastSubtitle = "Brightness";
                    state.ToastAccent = Color.FromArgb(255, 239, 237, 232);
                    state.ToastIsReminder = false;
                    state.ToastActive = true;
                    state.ToastExpireMs = ConfigManager.GetTickMs() + 2200;
                }
            }

            bool startWorker = false;
            lock (BrightnessWriteGate)
            {
                _pendingBrightness = clamped;
                _pendingBrightnessScreen = target;
                _pendingBrightnessState = state;
                if (!_brightnessWriterRunning)
                {
                    _brightnessWriterRunning = true;
                    startWorker = true;
                }
            }

            if (startWorker)
            {
                _ = Task.Run(() =>
                {
                    while (true)
                    {
                        float val;
                        Screen scr;
                        GlobalAppState st;
                        lock (BrightnessWriteGate)
                        {
                            if (_pendingBrightness < 0.0f)
                            {
                                _brightnessWriterRunning = false;
                                return;
                            }
                            val = _pendingBrightness;
                            scr = _pendingBrightnessScreen;
                            st = _pendingBrightnessState;
                            _pendingBrightness = -1.0f;
                        }
                        try
                        {
                            bool written = TryWriteDdcBrightness(scr, val);
                            if (!written) written = TryWriteWmiBrightness(scr, (byte)val);
                            else TryWriteWmiBrightnessIfMatched(scr, (byte)val);
                            System.Threading.Volatile.Write(ref _lastSelfBrightnessWriteMs, ConfigManager.GetTickMs());
                            if (written && st != null)
                            {
                                lock (st.SyncRoot) st.BrightnessSupported = true;
                            }
                        }
                        catch { }
                    }
                });
            }
        }

        private static IntPtr GetHMonitorForScreen(Screen scr)
        {
            if (scr == null) return MonitorFromPoint(new Win32Layered.POINT { x = 0, y = 0 }, 2);
            var pt = new Win32Layered.POINT
            {
                x = scr.Bounds.Left + scr.Bounds.Width / 2,
                y = scr.Bounds.Top + scr.Bounds.Height / 2
            };
            return MonitorFromPoint(pt, 2 /* MONITOR_DEFAULTTONEAREST */);
        }

        private static bool TryReadDdcBrightness(Screen target, out float brightness0to100)
        {
            brightness0to100 = 80.0f;
            try
            {
                IntPtr hMon = GetHMonitorForScreen(target);
                if (hMon != IntPtr.Zero && GetNumberOfPhysicalMonitorsFromHMONITOR(hMon, out uint num) && num > 0)
                {
                    var phys = new PHYSICAL_MONITOR[num];
                    bool ok = false;
                    if (GetPhysicalMonitorsFromHMONITOR(hMon, num, phys))
                    {
                        for (uint i = 0; i < num; ++i)
                        {
                            if (GetMonitorBrightness(phys[i].hPhysicalMonitor, out uint minB, out uint curB, out uint maxB) && maxB > minB)
                            {
                                brightness0to100 = MathF.Round(((float)(curB - minB) * 100.0f) / (maxB - minB));
                                ok = true;
                                break;
                            }
                        }
                        DestroyPhysicalMonitors(num, phys);
                    }
                    if (ok) return true;
                }
            }
            catch { }
            return false;
        }

        private static bool TryWriteDdcBrightness(Screen target, float clamped0to100)
        {
            try
            {
                IntPtr hMon = GetHMonitorForScreen(target);
                if (hMon != IntPtr.Zero && GetNumberOfPhysicalMonitorsFromHMONITOR(hMon, out uint num) && num > 0)
                {
                    var phys = new PHYSICAL_MONITOR[num];
                    bool anyOk = false;
                    if (GetPhysicalMonitorsFromHMONITOR(hMon, num, phys))
                    {
                        for (uint i = 0; i < num; ++i)
                        {
                            if (GetMonitorBrightness(phys[i].hPhysicalMonitor, out uint minB, out uint _, out uint maxB) && maxB > minB)
                            {
                                uint scaled = ScaleDdcBrightness(clamped0to100, minB, maxB);
                                if (SetMonitorBrightness(phys[i].hPhysicalMonitor, scaled)) anyOk = true;
                            }
                        }
                        DestroyPhysicalMonitors(num, phys);
                    }
                    return anyOk;
                }
            }
            catch { }
            return false;
        }

        private static string GetMonitorHardwareTag(Screen scr)
        {
            if (scr == null || string.IsNullOrEmpty(scr.DeviceName)) return "";
            try
            {
                var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
                if (EnumDisplayDevicesW(scr.DeviceName, 0, ref dd, 0) && !string.IsNullOrEmpty(dd.DeviceID))
                {
                    // DeviceID looks like "MONITOR\BOE0B33\{guid}\0001"
                    string[] parts = dd.DeviceID.Split('\\');
                    if (parts.Length >= 2) return parts[1];
                }
            }
            catch { }
            return "";
        }

        private static bool TryReadWmiBrightness(Screen target, out float brightness0to100)
        {
            brightness0to100 = 80.0f;
            try
            {
                string hwTag = GetMonitorHardwareTag(target);
                var scope = new ManagementScope(@"\\.\root\wmi");
                scope.Connect();
                using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT InstanceName, CurrentBrightness FROM WmiMonitorBrightness"));
                using var results = searcher.Get();

                float fallbackVal = -1;
                int count = 0;
                foreach (ManagementObject obj in results)
                {
                    using (obj)
                    {
                        count++;
                        string inst = obj["InstanceName"]?.ToString() ?? "";
                        float val = Convert.ToSingle(obj["CurrentBrightness"]);
                        if (!string.IsNullOrEmpty(hwTag) && inst.Contains(hwTag, StringComparison.OrdinalIgnoreCase))
                        {
                            brightness0to100 = Math.Clamp(val, 0.0f, 100.0f);
                            return true;
                        }
                        if (fallbackVal < 0) fallbackVal = val;
                    }
                }
                if (fallbackVal >= 0 && (target == null || target.Primary || count == 1))
                {
                    brightness0to100 = Math.Clamp(fallbackVal, 0.0f, 100.0f);
                    return true;
                }
            }
            catch { }
            return false;
        }

        private static bool TryWriteWmiBrightnessIfMatched(Screen target, byte level)
        {
            string hwTag = GetMonitorHardwareTag(target);
            if (string.IsNullOrEmpty(hwTag)) return false;
            return TryWriteWmiBrightnessInternal(target, level, requireMatch: true);
        }

        private static bool TryWriteWmiBrightness(Screen target, byte level)
            => TryWriteWmiBrightnessInternal(target, level, requireMatch: false);

        private static bool TryWriteWmiBrightnessInternal(Screen target, byte level, bool requireMatch)
        {
            try
            {
                string hwTag = GetMonitorHardwareTag(target);
                var scope = new ManagementScope(@"\\.\root\wmi");
                scope.Connect();
                using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM WmiMonitorBrightnessMethods"));
                using var results = searcher.Get();

                ManagementObject fallbackObj = null;
                int count = 0;
                foreach (ManagementObject obj in results)
                {
                    count++;
                    string inst = obj["InstanceName"]?.ToString() ?? "";
                    if (!string.IsNullOrEmpty(hwTag) && inst.Contains(hwTag, StringComparison.OrdinalIgnoreCase))
                    {
                        using (obj)
                        {
                            using var inParams = obj.GetMethodParameters("WmiSetBrightness");
                            inParams["Timeout"] = 0u;
                            inParams["Brightness"] = level;
                            obj.InvokeMethod("WmiSetBrightness", inParams, null);
                            fallbackObj?.Dispose();
                            return true;
                        }
                    }
                    if (fallbackObj == null) fallbackObj = obj;
                    else obj.Dispose();
                }
                if (fallbackObj != null)
                {
                    using (fallbackObj)
                    {
                        if (!requireMatch && (target == null || target.Primary || count == 1))
                        {
                            using var inParams = fallbackObj.GetMethodParameters("WmiSetBrightness");
                            inParams["Timeout"] = 0u;
                            inParams["Brightness"] = level;
                            fallbackObj.InvokeMethod("WmiSetBrightness", inParams, null);
                            return true;
                        }
                    }
                }
            }
            catch { }
            return false;
        }

        // ====================================================================
        // Real Quick Toggles (Night Light, Wi-Fi, Bluetooth, Focus Mode, Power)
        // ====================================================================
        public static unsafe void SetNightLightEnabled(bool enabled)
        {
            _nightLightAppliedByApp = enabled;
            try
            {
                IntPtr hdc = Win32Layered.GetDC(IntPtr.Zero);
                if (hdc != IntPtr.Zero)
                {
                    ushort* ramp = stackalloc ushort[3 * 256];
                    for (int i = 0; i < 256; ++i)
                    {
                        int val = i * 257;
                        ramp[i] = (ushort)val;
                        ramp[256 + i] = (ushort)(enabled ? (val * 88 / 100) : val);
                        ramp[512 + i] = (ushort)(enabled ? (val * 72 / 100) : val);
                    }
                    Win32Layered.SetDeviceGammaRamp(hdc, ramp);
                    Win32Layered.ReleaseDC(IntPtr.Zero, hdc);
                }
            }
            catch { }

            // Also update Windows CloudStore Night Light flag when accessible
            try
            {
                const string regPath = @"Software\Microsoft\Windows\CurrentVersion\CloudStore\Store\DefaultAccount\Current\default$windows.data.bluelightreduction.bluelightreductionstate\windows.data.bluelightreduction.bluelightreductionstate";
                using RegistryKey key = Registry.CurrentUser.OpenSubKey(regPath, writable: true);
                if (key?.GetValue("Data") is byte[] data && data.Length > 24)
                {
                    bool currentlyOn = data[18] == 0x15;
                    if (currentlyOn != enabled)
                    {
                        byte[] next = (byte[])data.Clone();
                        if (enabled)
                        {
                            if (next.Length > 25)
                            {
                                Array.Resize(ref next, next.Length + 2);
                                System.Buffer.BlockCopy(next, 23, next, 25, next.Length - 25);
                                next[18] = 0x15;
                                next[23] = 0x10;
                                next[24] = 0x00;
                            }
                        }
                        else if (next.Length > 26)
                        {
                            System.Buffer.BlockCopy(next, 25, next, 23, next.Length - 25);
                            Array.Resize(ref next, next.Length - 2);
                            next[18] = 0x13;
                        }
                        key.SetValue("Data", next, RegistryValueKind.Binary);
                    }
                }
            }
            catch { }
        }

        private static bool ReadWindowsNightLightEnabled()
        {
            try
            {
                const string regPath = @"Software\Microsoft\Windows\CurrentVersion\CloudStore\Store\DefaultAccount\Current\default$windows.data.bluelightreduction.bluelightreductionstate\windows.data.bluelightreduction.bluelightreductionstate";
                using RegistryKey key = Registry.CurrentUser.OpenSubKey(regPath);
                if (key?.GetValue("Data") is byte[] data && data.Length > 18)
                    return data[18] == 0x15;
            }
            catch { }
            return false;
        }

        public static void SetWifiEnabled(GlobalAppState state, bool enabled)
        {
            lock (state.SyncRoot) state.WifiEnabled = enabled;
            _lastSyncedWifi = enabled;
            _ = Task.Run(async () =>
            {
                bool done = await TrySetWinRtRadioAsync(RadioKind.WiFi, enabled).ConfigureAwait(false);
                if (!done)
                {
                    try
                    {
                        var psi = new ProcessStartInfo("netsh", $"interface set interface name=\"Wi-Fi\" admin={(enabled ? "enabled" : "disabled")}")
                        {
                            CreateNoWindow = true,
                            UseShellExecute = false
                        };
                        using var p = Process.Start(psi);
                        p?.WaitForExit(3000);
                    }
                    catch { }
                }
            });
        }

        public static void SetBluetoothEnabled(GlobalAppState state, bool enabled)
        {
            lock (state.SyncRoot) state.BluetoothEnabled = enabled;
            _lastSyncedBt = enabled;
            _ = Task.Run(async () =>
            {
                await TrySetWinRtRadioAsync(RadioKind.Bluetooth, enabled).ConfigureAwait(false);
            });
        }

        private static async Task<bool> TrySetWinRtRadioAsync(RadioKind kind, bool enabled)
        {
            try
            {
                var access = await Radio.RequestAccessAsync();
                if (access != RadioAccessStatus.Allowed) return false;
                var radios = await Radio.GetRadiosAsync();
                bool any = false;
                foreach (var r in radios)
                {
                    if (r.Kind == kind)
                    {
                        var res = await r.SetStateAsync(enabled ? RadioState.On : RadioState.Off);
                        if (res == RadioAccessStatus.Allowed) any = true;
                    }
                }
                return any;
            }
            catch { return false; }
        }

        public static void SetFocusModeEnabled(GlobalAppState state, bool enabled)
        {
            lock (state.SyncRoot) state.FocusModeEnabled = enabled;
            _lastSyncedFocus = enabled;
            try
            {
                // Publish Windows Quiet Hours / Focus Assist profile state (0=Off, 1=PriorityOnly)
                ulong wnfQuietHours = 0xD83063EA3BC1035UL; // WNF_SHEL_QUIETHOURS_ACTIVE_PROFILE_CHANGED
                int profile = enabled ? 1 : 0;
                RtlPublishWnfStateData(wnfQuietHours, IntPtr.Zero, ref profile, 4, IntPtr.Zero);
            }
            catch { }
        }

        public static void SetPowerMode(GlobalAppState state, int modeIndex)
        {
            int idx = ((modeIndex % 3) + 3) % 3;
            lock (state.SyncRoot) state.PowerModeIndex = idx;
            _lastSyncedPower = idx;

            try
            {
                // 0 = Eco / Better Battery, 1 = Balanced, 2 = Best Performance
                Guid overlayGuid = idx switch
                {
                    0 => new Guid("961cc777-2547-4f9d-8174-7d86181b8a7a"),
                    2 => new Guid("ded574b5-45a0-4f42-8737-46345c09c238"),
                    _ => Guid.Empty
                };
                uint rc = PowerSetActiveOverlayScheme(overlayGuid);
                if (rc != 0)
                {
                    Guid scheme = idx switch
                    {
                        0 => new Guid("a1841308-3541-4fab-bc81-f71556f20b4a"),
                        2 => new Guid("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c"),
                        _ => new Guid("381b4222-f694-41f0-9685-ff5bb260df2e")
                    };
                    PowerSetActiveScheme(IntPtr.Zero, ref scheme);
                }
            }
            catch { }
        }

        private static void SyncInitialSystemToggles(GlobalAppState state)
        {
            bool night = ReadWindowsNightLightEnabled();
            int powerIdx = 1;
            try
            {
                if (PowerGetEffectiveOverlayScheme(out Guid eff) == 0)
                {
                    if (eff == new Guid("961cc777-2547-4f9d-8174-7d86181b8a7a")) powerIdx = 0;
                    else if (eff == new Guid("ded574b5-45a0-4f42-8737-46345c09c238")) powerIdx = 2;
                    else powerIdx = 1;
                }
            }
            catch { }

            bool wifi = true;
            bool bt = true;
            try
            {
                var t = Task.Run(async () =>
                {
                    try
                    {
                        var radios = await Radio.GetRadiosAsync();
                        bool foundW = false, foundB = false;
                        foreach (var r in radios)
                        {
                            if (r.Kind == RadioKind.WiFi) { wifi = r.State == RadioState.On; foundW = true; }
                            if (r.Kind == RadioKind.Bluetooth) { bt = r.State == RadioState.On; foundB = true; }
                        }
                        lock (state.SyncRoot)
                        {
                            if (foundW) state.WifiEnabled = wifi;
                            if (foundB) state.BluetoothEnabled = bt;
                            _lastSyncedWifi = state.WifiEnabled;
                            _lastSyncedBt = state.BluetoothEnabled;
                        }
                    }
                    catch { }
                });
                t.Wait(350);
            }
            catch { }

            lock (state.SyncRoot)
            {
                state.NightLightEnabled = night;
                state.PowerModeIndex = powerIdx;
                _lastSyncedWifi = state.WifiEnabled;
                _lastSyncedBt = state.BluetoothEnabled;
                _lastSyncedFocus = state.FocusModeEnabled;
                _lastSyncedPower = state.PowerModeIndex;
                _lastSyncedRecording = state.IsRecordingScreen;
                _toggleBaselineInit = true;
            }
        }

        public static void SyncSystemTogglesIfChanged(GlobalAppState state)
        {
            if (state == null || !_toggleBaselineInit) return;
            bool curW, curB, curF, curR;
            int curP;
            lock (state.SyncRoot)
            {
                curW = state.WifiEnabled;
                curB = state.BluetoothEnabled;
                curF = state.FocusModeEnabled;
                curP = state.PowerModeIndex;
                curR = state.IsRecordingScreen;
            }

            if (curW != _lastSyncedWifi) SetWifiEnabled(state, curW);
            if (curB != _lastSyncedBt) SetBluetoothEnabled(state, curB);
            if (curF != _lastSyncedFocus) SetFocusModeEnabled(state, curF);
            if (curP != _lastSyncedPower) SetPowerMode(state, curP);
            if (curR != _lastSyncedRecording)
            {
                if (curR) StartScreenRecording(state);
                else StopScreenRecording(state);
            }
        }




        public static bool IsDiscordMicApp(string appName)
        {
            if (string.IsNullOrWhiteSpace(appName)) return false;
            return appName.Contains("discord", StringComparison.OrdinalIgnoreCase);
        }

        private static void CheckLockKey(GlobalAppState state, int vk, ref short prevState, string keyName)
        {
            short cur = Win32Layered.GetKeyState(vk);
            if ((cur & 1) != (prevState & 1))
            {
                prevState = cur;
                lock (state.SyncRoot)
                {
                    if (state.IsFullscreenGameActive) return;
                    bool isOn = (cur & 1) != 0;
                    state.ToastPopupType = TopPopupType.LockKey;
                    state.ToastTitle = $"{keyName} {(isOn ? "ON" : "OFF")}";
                    state.ToastSubtitle = "";
                    state.ToastAccent = isOn ? Color.FromArgb(255, 48, 209, 88) : Color.FromArgb(255, 185, 182, 174);
                    state.ToastIsReminder = false;
                    state.ToastActive = true;
                    state.ToastExpireMs = ConfigManager.GetTickMs() + (long)(state.Settings.NoticeDurationSec * 1000.0f);
                }
            }
        }

        private static bool IsSystemServiceApp(string appOrPath)
        {
            if (string.IsNullOrWhiteSpace(appOrPath)) return true;
            string name = Path.GetFileName(appOrPath);
            if (name.Equals("RustPixel.exe", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("svchost.exe", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("audiodg.exe", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("System", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("SearchHost.exe", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("RuntimeBroker.exe", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("backgroundTaskHost.exe", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            if (appOrPath.Contains(@"\Windows\System32\", StringComparison.OrdinalIgnoreCase) &&
                name.Equals("svchost.exe", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            return false;
        }

        internal static bool IsSensorAppIgnored(GlobalAppState state, string appOrPath)
        {
            if (IsSystemServiceApp(appOrPath)) return true;
            string exeName = Path.GetFileName(appOrPath);
            lock (state.SyncRoot)
            {
                foreach (string ig in state.Settings.IgnoredSensorApps)
                {
                    if (string.IsNullOrWhiteSpace(ig)) continue;
                    if (ig.Equals(exeName, StringComparison.OrdinalIgnoreCase) ||
                        ig.Equals(appOrPath, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        internal static string FormatFriendlyAppName(string raw, int pid = 0)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string name = raw.Trim();
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                name = name.Substring(0, name.Length - 4);
            string low = name.ToLowerInvariant();

            // If a browser is capturing audio/mic, inspect its window title to identify the web app (Gemini, Meet, Discord, etc.)
            if (low == "chrome" || low == "msedge" || low == "firefox" || low == "brave" || low == "opera" || low == "vivaldi" || low == "arc")
            {
                string webApp = TryDetectBrowserWebAppTitle(name, pid);
                if (!string.IsNullOrEmpty(webApp)) return webApp;
                return low switch
                {
                    "chrome" => "Chrome",
                    "msedge" => "Edge",
                    "firefox" => "Firefox",
                    "brave" => "Brave",
                    "opera" => "Opera",
                    "vivaldi" => "Vivaldi",
                    "arc" => "Arc",
                    _ => name
                };
            }

            if (low.Contains("wispr")) return "Wispr Flow";
            if (low == "discord" || low == "discordptb" || low == "discordcanary") return "Discord";
            if (low == "ms-teams" || low == "teams") return "Microsoft Teams";
            if (low == "zoom") return "Zoom";
            if (low == "slack") return "Slack";
            if (low == "obs64" || low == "obs32") return "OBS Studio";
            if (low == "spotify") return "Spotify";
            if (low == "antigravity") return "Antigravity";
            if (low == "code") return "VS Code";
            return name;
        }

        private static string TryDetectBrowserWebAppTitle(string procName, int pid)
        {
            try
            {
                string title = "";
                if (pid > 0)
                {
                    try
                    {
                        using var p = Process.GetProcessById(pid);
                        if (!string.IsNullOrWhiteSpace(p.MainWindowTitle)) title = p.MainWindowTitle;
                    }
                    catch { }
                }
                if (string.IsNullOrWhiteSpace(title))
                {
                    var procs = Process.GetProcessesByName(procName);
                    foreach (var p in procs)
                    {
                        try
                        {
                            if (string.IsNullOrWhiteSpace(title) && !string.IsNullOrWhiteSpace(p.MainWindowTitle))
                                title = p.MainWindowTitle;
                        }
                        catch { }
                        finally { p.Dispose(); }
                    }
                }
                if (string.IsNullOrWhiteSpace(title)) return "";
                string tl = title.ToLowerInvariant();
                if (tl.Contains("gemini")) return "Gemini";
                if (tl.Contains("chatgpt")) return "ChatGPT";
                if (tl.Contains("claude")) return "Claude";
                if (tl.Contains("google meet") || tl.Contains("meet -")) return "Google Meet";
                if (tl.Contains("discord")) return "Discord";
                if (tl.Contains("zoom")) return "Zoom";
                if (tl.Contains("teams")) return "Teams";
                if (tl.Contains("slack")) return "Slack";
                if (tl.Contains("youtube")) return "YouTube";
                if (tl.Contains("twitch")) return "Twitch";
                if (tl.Contains("whatsapp")) return "WhatsApp";
                if (tl.Contains("messenger")) return "Messenger";
            }
            catch { }
            return "";
        }

        private static string QueryActiveCapabilityApp(GlobalAppState state, string capability)
        {
            try
            {
                string capRoot = $@"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\{capability}";
                RegistryKey[] hives = { Registry.CurrentUser, Registry.LocalMachine };

                string bestApp = "";
                long bestStart = -1;

                foreach (RegistryKey hive in hives)
                {
                    // 1. Win32 NonPackaged apps (pick most recently started active app instead of alphabetical first)
                    using (RegistryKey nonPkg = hive.OpenSubKey(capRoot + @"\NonPackaged"))
                    {
                        if (nonPkg != null)
                        {
                            foreach (string subName in nonPkg.GetSubKeyNames())
                            {
                                using RegistryKey sub = nonPkg.OpenSubKey(subName);
                                if (sub == null) continue;
                                if (sub.GetValue("LastUsedTimeStop") is long stopTime && stopTime == 0)
                                {
                                    long startTime = sub.GetValue("LastUsedTimeStart") is long st ? st : 0;
                                    string decodedPath = subName.Replace('#', '\\');
                                    string exe = Path.GetFileName(decodedPath);
                                    if (!IsSensorAppIgnored(state, decodedPath) && !IsSensorAppIgnored(state, exe))
                                    {
                                        if (startTime >= bestStart)
                                        {
                                            bestStart = startTime;
                                            bestApp = FormatFriendlyAppName(exe);
                                        }
                                    }
                                }
                            }
                        }
                    }

                    // 2. Packaged UWP Store apps directly under ConsentStore\{capability}
                    using (RegistryKey pkgRoot = hive.OpenSubKey(capRoot))
                    {
                        if (pkgRoot != null)
                        {
                            foreach (string subName in pkgRoot.GetSubKeyNames())
                            {
                                if (subName.Equals("NonPackaged", StringComparison.OrdinalIgnoreCase)) continue;
                                using RegistryKey sub = pkgRoot.OpenSubKey(subName);
                                if (sub == null) continue;
                                if (sub.GetValue("LastUsedTimeStop") is long stopTime && stopTime == 0)
                                {
                                    long startTime = sub.GetValue("LastUsedTimeStart") is long st ? st : 0;
                                    string friendly = ResolveUwpPackageFriendlyName(subName);
                                    if (!IsSensorAppIgnored(state, subName) && !IsSensorAppIgnored(state, friendly))
                                    {
                                        if (startTime >= bestStart)
                                        {
                                            bestStart = startTime;
                                            bestApp = FormatFriendlyAppName(friendly);
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
                return bestApp;
            }
            catch { }
            return "";
        }

        public static void RefreshAppAudioSessions(GlobalAppState state, bool force = false)
        {
            if (state == null) return;
            long now = ConfigManager.GetTickMs();
            if (!force && (now - state.LastAppAudioScanMs) < 900) return;
            state.LastAppAudioScanMs = now;
            var list = CoreAudioInterop.GetRenderAppAudioSessions();
            lock (state.SyncRoot)
            {
                state.AppAudioSessions.Clear();
                state.AppAudioSessions.AddRange(list);
            }
        }

        public static void SetAppAudioVolume(GlobalAppState state, int pid, string processName, float volume01)
        {
            float clamped = Math.Clamp(volume01, 0.0f, 1.0f);
            CoreAudioInterop.SetAppVolume(pid, processName, clamped);
            lock (state.SyncRoot)
            {
                foreach (var s in state.AppAudioSessions)
                {
                    if ((pid > 0 && s.ProcessId == pid) ||
                        (!string.IsNullOrEmpty(processName) && string.Equals(s.ProcessName, processName, StringComparison.OrdinalIgnoreCase)))
                    {
                        s.Volume01 = clamped;
                        if (clamped > 0.01f) s.Muted = false;
                    }
                }
            }
            RequestUiWake();
        }

        public static void ToggleAppAudioMute(GlobalAppState state, int pid, string processName)
        {
            bool newMuted = CoreAudioInterop.ToggleAppMute(pid, processName);
            lock (state.SyncRoot)
            {
                foreach (var s in state.AppAudioSessions)
                {
                    if ((pid > 0 && s.ProcessId == pid) ||
                        (!string.IsNullOrEmpty(processName) && string.Equals(s.ProcessName, processName, StringComparison.OrdinalIgnoreCase)))
                    {
                        s.Muted = newMuted;
                    }
                }
            }
            RequestUiWake();
        }

        private static string ResolveUwpPackageFriendlyName(string packageFamilyName)
        {
            if (string.IsNullOrWhiteSpace(packageFamilyName)) return "";
            try
            {
                var info = AppInfo.GetFromAppUserModelId(packageFamilyName + "!App");
                if (!string.IsNullOrWhiteSpace(info?.DisplayInfo?.DisplayName))
                    return info.DisplayInfo.DisplayName;
            }
            catch { }
            int under = packageFamilyName.IndexOf('_');
            string pkg = under > 0 ? packageFamilyName.Substring(0, under) : packageFamilyName;
            int dot = pkg.LastIndexOf('.');
            return (dot >= 0 && dot + 1 < pkg.Length) ? pkg.Substring(dot + 1) : pkg;
        }

        // ====================================================================
        // 1 Hz Reminders Scheduler, Repeat Rules, Focus Timer & Lyrics Index
        // ====================================================================
        private static bool _chargingBaselineInitialized = false;
        private static bool _wifiBaselineInitialized = false;
        private static bool _prevWifiUp = false;
        private static bool _btBaselineInitialized = false;
        private static readonly HashSet<string> _prevConnectedBt = new(StringComparer.OrdinalIgnoreCase);
        private static long _lastConnectivityPollMs = 0;
        private static int _connectivityPollRunning = 0;

        [StructLayout(LayoutKind.Sequential)]
        private struct BLUETOOTH_DEVICE_SEARCH_PARAMS
        {
            public int dwSize;
            [MarshalAs(UnmanagedType.Bool)] public bool fReturnAuthenticated;
            [MarshalAs(UnmanagedType.Bool)] public bool fReturnRemembered;
            [MarshalAs(UnmanagedType.Bool)] public bool fReturnUnknown;
            [MarshalAs(UnmanagedType.Bool)] public bool fReturnConnected;
            [MarshalAs(UnmanagedType.Bool)] public bool fIssueInquiry;
            public byte cTimeoutMultiplier;
            public IntPtr hRadio;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct BLUETOOTH_DEVICE_INFO
        {
            public int dwSize;
            public ulong Address;
            public uint ulClassofDevice;
            [MarshalAs(UnmanagedType.Bool)] public bool fConnected;
            [MarshalAs(UnmanagedType.Bool)] public bool fRemembered;
            [MarshalAs(UnmanagedType.Bool)] public bool fAuthenticated;
            public SYSTEMTIME stLastSeen;
            public SYSTEMTIME stLastUsed;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)]
            public string szName;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SYSTEMTIME
        {
            public ushort wYear, wMonth, wDayOfWeek, wDay, wHour, wMinute, wSecond, wMilliseconds;
        }

        [DllImport("BluetoothAPIs.dll", SetLastError = true)]
        private static extern IntPtr BluetoothFindFirstDevice(ref BLUETOOTH_DEVICE_SEARCH_PARAMS searchParams, ref BLUETOOTH_DEVICE_INFO deviceInfo);

        [DllImport("BluetoothAPIs.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool BluetoothFindNextDevice(IntPtr hFind, ref BLUETOOTH_DEVICE_INFO deviceInfo);

        [DllImport("BluetoothAPIs.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool BluetoothFindDeviceClose(IntPtr hFind);

        private static string QueryCurrentWifiSsid()
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo
                {
                    FileName = "netsh.exe",
                    Arguments = "wlan show interfaces",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true
                });
                if (p == null) return "";
                string txt = p.StandardOutput.ReadToEnd();
                p.WaitForExit(1500);
                foreach (string rawLine in txt.Split('\n'))
                {
                    string line = rawLine.Trim();
                    if (line.StartsWith("SSID", StringComparison.OrdinalIgnoreCase) &&
                        !line.StartsWith("BSSID", StringComparison.OrdinalIgnoreCase))
                    {
                        int colon = line.IndexOf(':');
                        if (colon >= 0)
                        {
                            string ssid = line.Substring(colon + 1).Trim();
                            if (!string.IsNullOrWhiteSpace(ssid)) return ssid;
                        }
                    }
                }
            }
            catch { }
            return "";
        }

        private static List<string> QueryConnectedBluetoothNames()
        {
            var list = new List<string>();
            try
            {
                var sp = new BLUETOOTH_DEVICE_SEARCH_PARAMS
                {
                    dwSize = Marshal.SizeOf<BLUETOOTH_DEVICE_SEARCH_PARAMS>(),
                    fReturnAuthenticated = false,
                    fReturnRemembered = false,
                    fReturnUnknown = false,
                    fReturnConnected = true,
                    fIssueInquiry = false,
                    cTimeoutMultiplier = 0,
                    hRadio = IntPtr.Zero
                };
                var info = new BLUETOOTH_DEVICE_INFO { dwSize = Marshal.SizeOf<BLUETOOTH_DEVICE_INFO>() };
                IntPtr hFind = BluetoothFindFirstDevice(ref sp, ref info);
                if (hFind != IntPtr.Zero)
                {
                    try
                    {
                        do
                        {
                            if (info.fConnected && !string.IsNullOrWhiteSpace(info.szName))
                                list.Add(info.szName.Trim());
                        }
                        while (BluetoothFindNextDevice(hFind, ref info));
                    }
                    finally
                    {
                        BluetoothFindDeviceClose(hFind);
                    }
                }
            }
            catch { }
            return list;
        }

        private static void PollHardwareConnectivityPopups(GlobalAppState state, long nowMs)
        {
            if (nowMs - _lastConnectivityPollMs < 2000) return;
            if (Interlocked.Exchange(ref _connectivityPollRunning, 1) != 0) return;
            _lastConnectivityPollMs = nowMs;

            _ = Task.Run(() =>
            {
                try
                {
                    // 1. Wi-Fi connection transition
                    bool wifiUp = false;
                    try
                    {
                        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                        {
                            if (nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 &&
                                nic.OperationalStatus == OperationalStatus.Up)
                            {
                                wifiUp = true;
                                break;
                            }
                        }
                    }
                    catch { }

                    if (!_wifiBaselineInitialized)
                    {
                        _wifiBaselineInitialized = true;
                        _prevWifiUp = wifiUp;
                    }
                    else if (!_prevWifiUp && wifiUp)
                    {
                        _prevWifiUp = true;
                        string ssid = QueryCurrentWifiSsid();
                        long tNow = ConfigManager.GetTickMs();
                        lock (state.SyncRoot)
                        {
                            state.ToastPopupType = TopPopupType.Wifi;
                            state.ToastTitle = "Wi-Fi Connected";
                            state.ToastSubtitle = string.IsNullOrWhiteSpace(ssid) ? "Online" : ssid;
                            state.ToastAccent = Color.FromArgb(255, 56, 189, 248);
                            state.ToastIsReminder = false;
                            state.ToastStartMs = tNow;
                            state.ToastExpireMs = tNow + 3400;
                            state.ToastActive = true;
                        }
                        RequestUiWake();
                    }
                    else
                    {
                        _prevWifiUp = wifiUp;
                    }

                    // 2. Bluetooth device connection transition (instant in-memory Windows BT stack query)
                    var btNow = QueryConnectedBluetoothNames();
                    if (!_btBaselineInitialized)
                    {
                        _btBaselineInitialized = true;
                        _prevConnectedBt.Clear();
                        foreach (string name in btNow) _prevConnectedBt.Add(name);
                    }
                    else
                    {
                        string newlyConnected = null;
                        foreach (string name in btNow)
                        {
                            if (!_prevConnectedBt.Contains(name))
                            {
                                newlyConnected = name;
                                break;
                            }
                        }
                        _prevConnectedBt.Clear();
                        foreach (string name in btNow) _prevConnectedBt.Add(name);

                        if (!string.IsNullOrWhiteSpace(newlyConnected))
                        {
                            long tNow = ConfigManager.GetTickMs();
                            lock (state.SyncRoot)
                            {
                                state.ToastPopupType = TopPopupType.Bluetooth;
                                state.ToastTitle = newlyConnected;
                                state.ToastSubtitle = "Connected";
                                state.ToastAccent = Color.FromArgb(255, 10, 132, 255);
                                state.ToastIsReminder = false;
                                state.ToastStartMs = tNow;
                                state.ToastExpireMs = tNow + 3600;
                                state.ToastActive = true;
                            }
                            RequestUiWake();
                        }
                    }
                }
                catch { }
                finally
                {
                    Interlocked.Exchange(ref _connectivityPollRunning, 0);
                }
            });
        }


        // Native P/Invokes
        [StructLayout(LayoutKind.Sequential)]
        private struct FILETIME { public uint dwLowDateTime; public uint dwHighDateTime; }
        private static ulong ToUInt64(FILETIME ft) => ((ulong)ft.dwHighDateTime << 32) | ft.dwLowDateTime;

        [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);

        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }
        [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PHYSICAL_MONITOR
        {
            public IntPtr hPhysicalMonitor;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string szPhysicalMonitorDescription;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DISPLAY_DEVICE
        {
            public int cb;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
            public uint StateFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
        }

        [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(Win32Layered.POINT pt, uint dwFlags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplayDevicesW(string lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);
        [DllImport("dxva2.dll")] private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, out uint pdwNumberOfPhysicalMonitors);
        [DllImport("dxva2.dll", CharSet = CharSet.Unicode)] private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, uint dwPhysicalMonitorArraySize, [Out] PHYSICAL_MONITOR[] pPhysicalMonitorArray);
        [DllImport("dxva2.dll")] private static extern bool GetMonitorBrightness(IntPtr hMonitor, out uint pdwMinimumBrightness, out uint pdwCurrentBrightness, out uint pdwMaximumBrightness);
        [DllImport("dxva2.dll")] private static extern bool SetMonitorBrightness(IntPtr hMonitor, uint dwNewBrightness);
        [DllImport("dxva2.dll")] private static extern bool DestroyPhysicalMonitors(uint dwPhysicalMonitorArraySize, [In] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

        // PDH P/Invokes
        private const uint PDH_FMT_DOUBLE = 0x00000200;

        [StructLayout(LayoutKind.Sequential)]
        private struct PDH_FMT_COUNTERVALUE
        {
            public uint CStatus;
            private uint _pad;
            public double doubleValue;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PDH_FMT_COUNTERVALUE_ITEM_DOUBLE
        {
            public IntPtr szName;
            public PDH_FMT_COUNTERVALUE FmtValue;
        }

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhOpenQueryW(string szDataSource, IntPtr dwUserData, out IntPtr phQuery);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhAddEnglishCounterW(IntPtr hQuery, string szFullCounterPath, IntPtr dwUserData, out IntPtr phCounter);
        [DllImport("pdh.dll")] private static extern uint PdhCollectQueryData(IntPtr hQuery);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhGetFormattedCounterArrayW(IntPtr hCounter, uint dwFormat, ref uint lpdwBufferSize, ref uint lpdwItemCount, IntPtr itemBuffer);
        [DllImport("pdh.dll")] private static extern uint PdhCloseQuery(IntPtr hQuery);

        // DWM Timing Info
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct UNSIGNED_RATIO { public uint uiNumerator; public uint uiDenominator; }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct DWM_TIMING_INFO
        {
            public int cbSize;
            public UNSIGNED_RATIO rateRefresh;
            public ulong qpcRefreshPeriod;
            public UNSIGNED_RATIO rateCompose;
            public ulong qpcVBlank;
            public ulong cRefresh;
            public uint cDXRefresh;
            public ulong qpcCompose;
            public ulong cFrame;
            public uint cDXPresent;
            public ulong cRefreshFrame;
            public ulong cFrameSubmitted;
            public uint cDXPresentSubmitted;
            public ulong cFrameConfirmed;
            public uint cDXPresentConfirmed;
            public ulong cRefreshConfirmed;
            public uint cDXRefreshConfirmed;
            public ulong cFramesLate;
            public uint cFramesOutstanding;
            public ulong cFrameDisplayed;
            public ulong qpcFrameDisplayed;
            public ulong cRefreshFrameDisplayed;
            public ulong cFrameComplete;
            public ulong qpcFrameComplete;
            public ulong cFramePending;
            public ulong qpcFramePending;
            public ulong cFramesDisplayed;
            public ulong cFramesComplete;
            public ulong cFramesPending;
            public ulong cFramesAvailable;
            public ulong cFramesDropped;
            public ulong cFramesMissed;
            public ulong cRefreshNextDisplayed;
            public ulong cRefreshNextPresented;
            public ulong cRefreshesDisplayed;
            public ulong cRefreshesPresented;
            public ulong cRefreshStarted;
            public ulong cPixelsReceived;
            public ulong cPixelsDrawn;
            public ulong cBuffersEmpty;
        }
        [DllImport("dwmapi.dll")] private static extern int DwmGetCompositionTimingInfo(IntPtr hwnd, ref DWM_TIMING_INFO pTimingInfo);

        // Display-present FPS (D3DKMT per-process VidPn source statistics)
        [StructLayout(LayoutKind.Sequential)]
        private struct LUID { public uint LowPart; public int HighPart; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DXGI_ADAPTER_DESC1
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
            public uint VendorId;
            public uint DeviceId;
            public uint SubSysId;
            public uint Revision;
            public UIntPtr DedicatedVideoMemory;
            public UIntPtr DedicatedSystemMemory;
            public UIntPtr SharedSystemMemory;
            public LUID AdapterLuid;
            public uint Flags;
        }

        private delegate int EnumAdapters1Delegate(IntPtr self, uint index, out IntPtr adapter);
        private delegate int GetDesc1Delegate(IntPtr self, IntPtr desc);
        private delegate uint ReleaseDelegate(IntPtr self);

        [DllImport("dxgi.dll")] private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);
        [DllImport("gdi32.dll")] private static extern int D3DKMTQueryStatistics([In, Out] byte[] data);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr handle);

        // Power & Quiet Hours WNF
        [DllImport("powrprof.dll")] private static extern uint PowerGetEffectiveOverlayScheme(out Guid EffectiveOverlayPolicyGuid);
        [DllImport("powrprof.dll")] private static extern uint PowerSetActiveOverlayScheme(Guid OverlayPolicyGuid);
        [DllImport("powrprof.dll")] private static extern uint PowerSetActiveScheme(IntPtr UserRootPowerKey, ref Guid SchemeGuid);
        [DllImport("ntdll.dll")] private static extern int RtlPublishWnfStateData(ulong StateName, IntPtr TypeId, ref int Buffer, int Length, IntPtr ExplicitScope);
    }
}
