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
using OpenPixel.Accessibility;
using OpenPixel.Core;
using OpenPixel.Rendering;
using OpenPixel.Services;
using OpenPixel.UI;

namespace OpenPixel
{
    public sealed partial class IslandMainForm : Form
    {
        private readonly GlobalAppState _state = GlobalAppState.Instance;
        private readonly LiquidGlassRenderer _renderer = new();
        private SettingsWindow _settingsWindow;
        private OnboardingWindow _onboardingWindow;
        private Action _onSettingsChanged;
        private SettingsWindow EnsureSettingsWindow() => _settingsWindow ??= new SettingsWindow(_state, _onSettingsChanged, OpenIslandNow, () => EnsureOnboardingWindow().ShowFromStart());
        private OnboardingWindow EnsureOnboardingWindow() => _onboardingWindow ??= new OnboardingWindow(_state, _onSettingsChanged);
        private RadialFileConverterForm _radialConverter;
        private QuickLookPreviewForm _quickLook;
        private RadialConverterHook _radialHook;
        private DesktopWallpaperPickerForm _wallpaperPicker;
        private EasySnapService _easySnap;
        private QuickStartWindow _quickStart;
        private QuickStartWindow EnsureQuickStartWindow() => _quickStart ??= new QuickStartWindow(_state, OpenIslandNow, () => EnsureSettingsWindow().ToggleVisibility());
        private readonly bool _forceOnboarding;
        private NotifyIcon _trayIcon;
        private ContextMenuStrip _trayMenu;
        private readonly List<(ToolStripItem Item, string Key)> _trayTextItems = new();

        private readonly System.Windows.Forms.Timer _animTimer;
        private readonly System.Windows.Forms.Timer _stillClockTimer;
        private readonly ManualResetEventSlim _vsyncWake = new(false);
        private readonly ManualResetEventSlim _vsyncFrameDone = new(false);
        private Thread _vsyncThread;
        private volatile bool _vsyncDisposed;
        private int _vsyncFrameQueued;
        private long _lastUiWakeMs;
        private volatile bool _animLoopRunning;
        public static int VsyncThreadId;
        public static int MainThreadId;
        public static int CollapseCount;
        // Where frames come from, so an idle number can be read: wake, timer, pointer.
        public static int FramesFromWake;
        public static int FramesFromTimer;
        public static int FramesFromSchedule;
        public static int StillMinuteWakes;
        public static int AnimTicks;
        public static int MouseMoveMsgs; public static int MouseDownMsgs;
        // Names the thread that runs a background job, so --idle-test can say which
        // pool thread burned the CPU instead of printing a bare thread id.
        public static readonly System.Collections.Concurrent.ConcurrentDictionary<int, string> JobThreads = new();
        public static void TagJobThread(string job)
        {
            int id = WindowsSystemHooks.CurrentOsThreadId();
            if (!JobThreads.ContainsKey(id)) JobThreads[id] = job;
        }
        public static int PaintMsgs; public static int TimerMsgs;
        private static bool _countedFrame; public static string UnknownFrameStack = "";
        public static string CollapseWhy = "";
        // Harness only: pins the island open so a measurement is not broken up by
        // the close-on-leave rule firing for a pointer that is not really over it.
        private bool _testPinOpen;
        private bool _suppressSpaceKeyPress;
        // Logical id of the hit region that owns keyboard focus (empty when none).
        // Painted as a double focus ring and exposed to UI Automation.
        private string _focusId = "";
        private bool _focusVisible;
        public string FocusedHitId => _focusId;
        // Fixed shortcuts that are not user-editable. Kept in one place so the
        // defaults can be tested for collisions with the editable ones.
        public const string PhotoModeHotkeySpec = "Ctrl+Alt+L";
        public const string RadialConverterHotkeySpec = "Ctrl+Alt+Space";

        protected override AccessibleObject CreateAccessibilityInstance() =>
            new GlassFormAccessibleObject(this, "OpenPixel island", () => _renderer.HitRegions,
                () => _focusId, () => K, RequestKeyboardFocusFromAccessibility);

        private void RequestKeyboardFocusFromAccessibility(string id)
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action(() => SetKeyboardFocus(id, ensureWindowFocus: true))); } catch { }
                return;
            }
            SetKeyboardFocus(id, ensureWindowFocus: true);
        }

        private void SetKeyboardFocus(string id, bool ensureWindowFocus)
        {
            HitRegion region = _renderer.FindRegion(id);
            _focusId = KeyboardFocus.IsFocusable(region) ? region.Id : "";
            _focusVisible = _focusId.Length > 0;
            if (ensureWindowFocus) EnsureKeyboardInteractive();
            if (!IsDisposed && _state.IslandOpen) RenderIslandNow();
        }

        private void EnsureKeyboardInteractive()
        {
            if (!_state.IslandOpen) return;
            try
            {
                if (!ContainsFocus)
                {
                    Win32Layered.SetForegroundWindow(Handle);
                    Activate();
                    Focus();
                }
            }
            catch { }
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmFlush();
        private readonly System.Windows.Forms.Timer _telemetryTimer;
        private readonly System.Windows.Forms.Timer _oneHzTimer;
        private readonly System.Windows.Forms.Timer _hoverOpenTimer;
        private readonly System.Windows.Forms.Timer _hoverCloseTimer;
        private delegate void WinEventDelegate(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);
        [DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc, WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);
        [DllImport("user32.dll")]
        private static extern bool UnhookWinEvent(IntPtr hWinEventHook);
        private WinEventDelegate _winEventDelegate;
        private IntPtr _fgHook = IntPtr.Zero;
        private IntPtr _minHook = IntPtr.Zero;
        private long _lastAnimTimestamp;
        private static readonly long AnimClockStart = Stopwatch.GetTimestamp();

        // Profiling counters surfaced by --idle-test (no per-frame allocation).
        public static double TelemetryMs;
        public static double TelemetryHandlerMs;
        public static int TelemetryHandlerTicks;
        public static double OneHzMs;
        public static int OneHzTicks;
        public static double RemindersMs;
        public static double MediaMs;
        public static double AgentsMs;
        public static double WidgetsMs;
        private int _oneHzTickCounter;
        public static double RenderMs;
        public static double RenderPosMs, RenderBeginMs, RenderDrawMs, RenderEndMs;
        public static int TelemetryTicks;
        public static int RenderCount;
        private bool _renderingIsland = false;
        private bool _islandRepaintQueued = false;
        private Point _mouseDownPt;
        // DPI factor of the monitor the island sits on (225% -> 2.25): window = DIP * K, hit points = px / K.
        private float K => Math.Max(1.0f, DeviceDpi / 96.0f);
        private bool _shelfCandidateDrag = false;
        private bool _shelfDragPosted = false;
        private bool _pendingMusicSeek = false;

        // A pointer message must never paint the glass surface inline: the paint
        // costs more than the 20 ms between two fast clicks, so the next click sat
        // in the queue behind it. Pointer handlers only change state and ask for
        // one frame; the paint runs after every queued click has been handled.
        private bool _inPointerHandler = false;
        private bool _islandFrameScheduled = false;
        private long _lastPeakPollMs = 0;
        // A still open island must not repaint at 60 Hz because some invisible
        // value keeps changing. Only a real event wakes it again.
        private static long _lastUserInputMs;
        private long _lastStillFrameMs;
        private long _lastStillClockMinute = -1;
        private string _lastStillSignature = "";
        private bool _forceFrame;
        public static int StillSkips;

        public IslandMainForm(bool forceOnboarding = false)
        {
            MainThreadId = WindowsSystemHooks.CurrentOsThreadId();
            _forceOnboarding = forceOnboarding;
            Text = $"OpenPixel {AutoUpdater.CurrentVersion}";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            AllowDrop = true;
            StartPosition = FormStartPosition.Manual;

            PositionOnTargetMonitor();

            WindowsSystemHooks.SetUiWakeCallback(() =>
            {
                try
                {
                    if (!IsDisposed && IsHandleCreated)
                    {
                        // Background pollers (media, mic, telemetry, services) ask for a repaint far
                        // more often than the eye can see. Coalesce them: at most one frame every
                        // 100 ms. Nothing is lost, because each frame draws the state as it is then,
                        // and the idle cadence catches anything that lands during the window.
                        long now = Environment.TickCount64;
                        if (_animLoopRunning && now - System.Threading.Interlocked.Read(ref _lastUiWakeMs) < 100) return;
                        System.Threading.Interlocked.Exchange(ref _lastUiWakeMs, now);
                        BeginInvoke(new Action(() =>
                        {
                            if (IsDisposed) return;
                            // A closed resting pill shows nothing a background poller changed.
                            // Starting the timer here used to repaint it on every sensor poll.
                            if (!_state.IslandOpen && !_state.ToastActive && !_state.PointerInsideIsland &&
                                !_state.IsThemeBlending && !AmbienceShouldAnimate() && !IdleFramesShouldRun())
                                return;
                            if (IslandIsStillNow())
                            {
                                if (IslandIsStillClockOnly())
                                {
                                    // A sleeping clock only wakes for a new minute or a
                                    // visible value; an invisible poll keeps it asleep.
                                    if (WakeStillClockIfDue())
                                    {
                                        FramesFromWake++;
                                        _countedFrame = true;
                                    }
                                    else
                                    {
                                        SleepStillClock();
                                    }
                                    return;
                                }
                                StartAnimTimer();
                                return;
                            }
                            StartAnimTimer();
                            if (_stillClockTimer.Enabled) DisarmStillClockTimer();
                            FramesFromWake++;
                            _countedFrame = true;
                            RenderIslandNow();
                        }));
                    }
                }
                catch { }
            });

            _onSettingsChanged = () =>
            {
                PositionOnTargetMonitor();
                WindowsSystemHooks.ApplyWindowCaptureAffinity(Handle, _state);
                AuxiliaryWindows.ForceRepaintAllWidgets(_state);
                // Immediately drive springs & repaint so sliders like Idle Length / Idle Width update live at 120fps!
                InvalidateStillGate();
                StartAnimTimer();
                StepSpringsAndRender();
            };

            // Zero-CPU event-driven foreground & minimize hook:
            // the exact millisecond you exit a fullscreen app or minimize a window to the desktop (including Win+D / Show Desktop),
            // smoothly transition the notch back down with zero polling lag and zero need to click the desktop!
            Action syncWindowStateNow = () =>
            {
                if (IsDisposed) return;
                bool prevFs = _state.IsFullscreenGameActive;
                bool prevMax = _state.IsForegroundMaximized;
                bool prevDesk = _state.IsDesktopForeground;
                if (!Dbg.Off("telemetry")) WindowsSystemHooks.Tick10HzTelemetryAndSensors(_state);
                bool changed = prevFs != _state.IsFullscreenGameActive ||
                               prevMax != _state.IsForegroundMaximized ||
                               prevDesk != _state.IsDesktopForeground;
                if (changed)
                {
                    bool gameHide = _state.IsFullscreenGameActive &&
                                    (!_state.Settings.GameOverlayMasterEnabled ||
                                     _state.Settings.GameOverlayMode == GameOverlayMode.OffHideCompletely);
                    bool hiddenForFs = gameHide && !_state.IslandOpen && !_state.ToastActive;
                    if (!hiddenForFs && !_state.IslandHidden)
                    {
                        if (!Visible) Show();
                        Win32Layered.SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
                        StartAnimTimer();
                        StepSpringsAndRender();
                    }
                    else if (hiddenForFs && Visible)
                    {
                        Hide();
                    }
                }
            };
            var postWinEventTimer = new System.Windows.Forms.Timer { Interval = 130 };
            postWinEventTimer.Tick += (_, _) =>
            {
                postWinEventTimer.Stop();
                syncWindowStateNow();
            };
            _winEventDelegate = (_, _, _, _, _, _, _) =>
            {
                if (IsDisposed || !IsHandleCreated) return;
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        syncWindowStateNow();
                        // Follow-up check 130ms later catches Win+D / Show Desktop & minimize animations once finished
                        postWinEventTimer.Stop();
                        postWinEventTimer.Start();
                    }));
                }
                catch { }
            };
            try
            {
                _fgHook = SetWinEventHook(0x0003, 0x0003, IntPtr.Zero, _winEventDelegate, 0, 0, 0x0000); // EVENT_SYSTEM_FOREGROUND
                _minHook = SetWinEventHook(0x0016, 0x0017, IntPtr.Zero, _winEventDelegate, 0, 0, 0x0000); // EVENT_SYSTEM_MINIMIZESTART..END
            }
            catch { }
            _settingsWindow = new SettingsWindow(_state, _onSettingsChanged, OpenIslandNow, () => EnsureOnboardingWindow().ShowFromStart());

            // Defer non-critical shell registration, startup shortcut sync, and Discord auto-connect
            // to a background thread so cold launch and restarts feel instantaneous.
            _ = Task.Run(async () =>
            {
                try { WindowsAppInstaller.EnsureRegisteredAsWindowsApp(); } catch { }
                try { ShellIntegration.EnsureConverterVerb(); } catch { }
                try { await Task.Delay(900).ConfigureAwait(false); } catch { }
                try { DiscordService.AutoConnectIfConfigured(_state); } catch { }
            });

            // Seamless GitHub Releases auto-updater: downloads & swaps OpenPixel.exe automatically
            if (!Dbg.Off("updater")) AutoUpdater.StartBackgroundLoop(
                _state,
                () =>
                {
                    try
                    {
                        if (!IsDisposed && IsHandleCreated)
                        {
                            BeginInvoke(new Action(() =>
                            {
                                if (IsDisposed) return;
                                StartAnimTimer();
                                RenderIslandNow();
                            }));
                        }
                    }
                    catch { }
                },
                () =>
                {
                    try
                    {
                        if (!IsDisposed && IsHandleCreated)
                        {
                            BeginInvoke(new Action(() =>
                            {
                                try { Application.Exit(); } catch { Environment.Exit(0); }
                            }));
                        }
                        else Environment.Exit(0);
                    }
                    catch { Environment.Exit(0); }
                });

            _stillClockTimer = new System.Windows.Forms.Timer { Interval = 60000 };
            _stillClockTimer.Tick += (_, _) => OnStillClockTick();
            _animTimer = new System.Windows.Forms.Timer { Interval = 16 };
            _animTimer.Tick += (_, _) => { _frameStepSource = "timer"; StepSpringsAndRender(); };

            _hoverOpenTimer = new System.Windows.Forms.Timer { Interval = 150 };
            _hoverOpenTimer.Tick += (_, _) =>
            {
                _hoverOpenTimer.Stop();
                if (_state.PointerInsideIsland && !_state.IslandOpen)
                    OpenIslandNow();
            };

            _hoverCloseTimer = new System.Windows.Forms.Timer { Interval = 380 };
            _hoverCloseTimer.Tick += (_, _) =>
            {
                _hoverCloseTimer.Stop();
                if (_state.Settings.ScreenshotModeBypass) return;
                if (!_state.PointerInsideIsland && _state.IslandOpen && !_testPinOpen) { CollapseWhy = "hover"; CollapseIslandNow(); }
            };

            long lastHeavyTelemetryMs = 0;
            _telemetryTimer = new System.Windows.Forms.Timer { Interval = 180 };
            _telemetryTimer.Tick += (_, _) =>
            {
                long tickStart = Stopwatch.GetTimestamp();
                long nowTickMs = Environment.TickCount64;
                bool activeUi = _state.IslandOpen || _state.PointerInsideIsland || _state.ToastActive;
                // Heavy Win32/WMI/WinRT sensor work (registry, PDH, the media session, CoreAudio)
                // costs far more than a paint, and most of its work runs on worker threads. An
                // open island used to run it on every tick, about eight times a second, and that
                // half of the load was invisible in the paint time. The numbers a panel shows do
                // not need to be fresher than this: only live visuals (mic meter, playing media,
                // a recording, a toast) ask for the fast cadence.
                bool liveNow = _state.Sensors.MicActive || _state.IsRecordingScreen ||
                               _state.ObsRecordingActive || _state.ToastActive ||
                               (_state.Media.HasSession && _state.Media.IsPlaying);
                long heavyPeriod = activeUi ? (liveNow ? 150 : 500) : 2000;
                bool runHeavy = (nowTickMs - lastHeavyTelemetryMs) >= heavyPeriod;
                bool windowStateChanged = false;
                if (runHeavy)
                {
                    lastHeavyTelemetryMs = nowTickMs;
                    long profStart = Stopwatch.GetTimestamp();
                    bool prevFs = _state.IsFullscreenGameActive;
                    bool prevMax = _state.IsForegroundMaximized;
                    bool prevDesktop = _state.IsDesktopForeground;
                    // Only measure what the screen shows. The audio meter, the
                    // network counters and the privacy dots are device and WinRT
                    // reads, and a still island shows none of them.
                    bool anyIsland = _state.IslandOpen || _state.ToastActive;
                    bool showsLevel = _state.ActivePanel == PanelId.Calls ||
                                      (_state.Settings.ShowVoiceWaveBar && anyIsland);
                    bool showsNet = _state.ActivePanel == PanelId.Widgets &&
                                    (_state.Settings.IslandWidgets?.Contains("netspeed") ?? false);
                    // A frozen run measures the app with every device read off.
                    WindowsSystemHooks.WantMicMeter = showsLevel && anyIsland && !FreezeMode;
                    WindowsSystemHooks.WantNetwork = anyIsland && showsNet && !FreezeMode;
                    WindowsSystemHooks.WantCapabilityProbe = anyIsland && !FreezeMode &&
                        (_state.ActivePanel == PanelId.Calls || _state.Settings.ShowVoiceWaveBar);
                    if (!Dbg.Off("telemetry")) WindowsSystemHooks.Tick10HzTelemetryAndSensors(_state);
                    WindowsSystemHooks.ApplyCaptureAffinityToOwnedWindows(_state);
                    TelemetryMs += Stopwatch.GetElapsedTime(profStart).TotalMilliseconds;
                    ++TelemetryTicks;
                    windowStateChanged = prevFs != _state.IsFullscreenGameActive ||
                                         prevMax != _state.IsForegroundMaximized ||
                                         prevDesktop != _state.IsDesktopForeground;
                    if (!prevFs && _state.IsFullscreenGameActive && _state.IslandOpen && !_state.Settings.ScreenshotModeBypass)
                    {
                        CollapseIslandNow();
                    }
                }
                bool gameHide = _state.IsFullscreenGameActive &&
                                (!_state.Settings.GameOverlayMasterEnabled ||
                                 _state.Settings.GameOverlayMode == GameOverlayMode.OffHideCompletely);
                bool hiddenForFs = gameHide && !_state.IslandOpen && !_state.ToastActive;
                if (windowStateChanged)
                {
                    if (!hiddenForFs && !_state.IslandHidden && !Visible) Show();
                    if (!hiddenForFs && !_state.IslandHidden && Visible)
                    {
                        // Keep the notch strictly above browsers, Files, and maximized apps
                        Win32Layered.SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
                    }
                    if (!hiddenForFs) StartAnimTimer();
                    InvalidateStillGate(); // a window-state change repaints at once
                    RenderIslandNow();
                }
                else if (runHeavy && !hiddenForFs &&
                    ((_state.IsFullscreenGameActive && _state.Settings.GameOverlayMasterEnabled) ||
                     _state.ToastActive || _state.IsRecordingScreen ||
                     _state.ObsRecordingActive || (_state.Media.HasSession && _state.Media.IsPlaying) ||
                     _state.Sensors.MicActive))
                {
                    RenderIslandNow();
                }

                // Bulletproof top-edge hover wake: even if a browser/OS chrome momentarily ate
                // a MouseMove message over the slim strip — or when Idle length is 0% (hidden) —
                // moving the cursor to the very top-center notch zone always reveals & opens the notch.
                if (!hiddenForFs && !_state.IslandHidden && !_state.IslandOpen && Visible &&
                    (!_state.IsFullscreenGameActive || _state.IsGameCursorShowing))
                {
                    Point cur = Cursor.Position;
                    // Multi-monitor auto-follow: only query Screen.AllScreens if cursor left current monitor bounds (0 alloc on idle)
                    if (_state.Settings.FollowActiveMonitor && (cur.X < Bounds.Left || cur.X >= Bounds.Right))
                    {
                        Screen[] allScr = Screen.AllScreens;
                        if (allScr.Length > 1)
                        {
                            for (int si = 0; si < allScr.Length; ++si)
                            {
                                if (allScr[si].Bounds.Contains(cur))
                                {
                                    if (si != _activeFollowMonitorIdx)
                                    {
                                        _activeFollowMonitorIdx = si;
                                        _state.ActiveFollowMonitorIndex = si;
                                        PositionOnTargetMonitor(si);
                                        RenderIslandNow();
                                    }
                                    break;
                                }
                            }
                        }
                    }
                    IslandTabsRenderer.ComputeCurrentIslandGeometry(_state, Width / K, out float il, out float it, out float iw, out float ih, out _);
                    bool inZone;
                    if (iw > 1.0f)
                    {
                        int hitL = Bounds.Left + (int)((il - 8.0f) * K);
                        int hitR = Bounds.Left + (int)((il + iw + 8.0f) * K);
                        int hitT = Bounds.Top;
                        int hitB = Bounds.Top + (int)(Math.Max(it + ih + 10.0f, 16.0f) * K);
                        inZone = cur.X >= hitL && cur.X <= hitR && cur.Y >= hitT && cur.Y <= hitB;
                    }
                    else
                    {
                        // Idle line hidden (IdleNotchLengthPercent == 0): reveal when mouse touches very top-center of monitor
                        int cx = Bounds.Left + Width / 2;
                        inZone = cur.X >= cx - (int)(88 * K) && cur.X <= cx + (int)(88 * K) && cur.Y >= Bounds.Top && cur.Y <= Bounds.Top + (int)(10 * K);
                    }
                    if (inZone)
                    {
                        Win32Layered.SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
                        if (!_state.PointerInsideIsland)
                        {
                            _state.PointerInsideIsland = true;
                            _hoverCloseTimer.Stop();
                            int delayMs = (int)(Math.Clamp(_state.Settings.HoverOpenDelaySec, 0.0f, 1.5f) * 1000.0f);
                            if (delayMs <= 15) OpenIslandNow();
                            else if (!_hoverOpenTimer.Enabled) { _hoverOpenTimer.Interval = delayMs; _hoverOpenTimer.Start(); }
                        }
                    }
                }
                // During fullscreen games, throttle telemetry to 750ms (~1.3Hz) so OpenPixel
                // causes zero CPU/DWM frame-pacing stutter in DirectX/Vulkan games.
                bool liveSensors = _state.Sensors.MicActive || _state.IsRecordingScreen ||
                                   _state.ObsRecordingActive || _state.ToastActive ||
                                   (_state.Media.HasSession && _state.Media.IsPlaying) ||
                                   _state.ActivePanel == PanelId.Terminal;
                int want = (_state.IsFullscreenGameActive && !_state.IslandOpen)
                    ? 750
                    : (IslandIsStillClockOnly()
                        ? 500
                        : (liveSensors ? 33
                            : ((_state.IslandOpen || _state.PointerInsideIsland) ? 120 : 200)));
                if (_telemetryTimer.Interval != want) _telemetryTimer.Interval = want;
                if (!_animTimer.Enabled && !hiddenForFs && !IslandIsStillClockOnly() &&
                    (AmbienceShouldAnimate() || IdleFramesShouldRun()))
                    StartAnimTimer();
                ++TelemetryHandlerTicks;
                TelemetryHandlerMs += Stopwatch.GetElapsedTime(tickStart).TotalMilliseconds;
            };
            _telemetryTimer.Start();

            _oneHzTimer = new System.Windows.Forms.Timer { Interval = 1000 };
            _oneHzTimer.Tick += (_, _) =>
            {
                long profStart = Stopwatch.GetTimestamp();
                int tick = ++_oneHzTickCounter;

                long subStart = Stopwatch.GetTimestamp();
                WindowsSystemHooks.Tick1HzRemindersAndTimers(_state);
                RemindersMs += Stopwatch.GetElapsedTime(subStart).TotalMilliseconds;

                // Media/agent polling walks COM + the process list; throttle aggressively on idle for ~0% CPU.
                subStart = Stopwatch.GetTimestamp();
                // A media session query walks COM and can wake the audio engine. Ask
                // only while Now Playing is on screen, or every five seconds so a
                // widget that comes back has something to show.
                bool nowPlayingShown = _state.IslandOpen && _state.ActivePanel == PanelId.Music;
                if (!FreezeMode && (nowPlayingShown || _state.MediaLoopEnabled ||
                    (_state.Media.HasSession && _state.Media.IsPlaying) || tick % 5 == 0))
                    WindowsSystemHooks.PollRealMediaSession(_state);
                if (_state.MediaLoopEnabled && _state.Media.HasSession && _state.Media.IsPlaying &&
                    _state.Media.DurationSec > 5.0 && _state.Media.PositionSec >= _state.Media.DurationSec - 1.5)
                {
                    WindowsSystemHooks.SeekMediaPosition(_state, 0.0);
                    _state.Media.PositionSec = 0.0;
                }
                MediaMs += Stopwatch.GetElapsedTime(subStart).TotalMilliseconds;

                subStart = Stopwatch.GetTimestamp();
                // The agent poll walks the transcript folders of every coding tool
                // on disk. With the island open it ran every second and showed up as
                // the most expensive thread in --idle-freeze. Read it only while a
                // panel that lists agents is on screen, or once every 30 s so a
                // badge is roughly right.
                bool showsAgents = _state.IslandOpen && (_state.ActivePanel == PanelId.AiChat ||
                                                         _state.ActivePanel == PanelId.AiUsage);
                if (!Dbg.Off("agents") && !FreezeMode && (showsAgents || tick % 30 == 0)) WindowsSystemHooks.PollCodingAgents(_state);
                AgentsMs += Stopwatch.GetElapsedTime(subStart).TotalMilliseconds;

                if (!Dbg.Off("configsave")) ConfigManager.FlushPersistentCollectionsIfChanged(_state);
                MaybeShowDailyStarReminder();

                if (tick % 5 == 0)
                {
                    try { WallpaperService.Tick(_state); } catch { }
                }

                subStart = Stopwatch.GetTimestamp();
                if (_state.Settings.PinnedWidgets.Count > 0)
                    AuxiliaryWindows.RefreshAllDesktopWidgets(_state);
                if (_state.IslandOpen || tick % 5 == 0)
                    WindowsSystemHooks.ApplyCaptureAffinityToOwnedWindows(_state);
                WidgetsMs += Stopwatch.GetElapsedTime(subStart).TotalMilliseconds;
                OneHzMs += Stopwatch.GetElapsedTime(profStart).TotalMilliseconds;
                ++OneHzTicks;

                bool liveUi = _state.IslandOpen || _state.ToastActive ||
                              (_state.Media.HasSession && _state.Media.IsPlaying) || _state.Sensors.MicActive ||
                              _state.FocusTimerRunning;
                if (_state.IslandOpen && IslandIsStillClockOnly())
                {
                    // The wall-clock minute timer owns the clock frame. The 1 Hz
                    // timer only steps in for a visible value that changed between
                    // minute boundaries, and keeps the sleep schedule armed.
                    if (!WakeStillClockIfDue()) SleepStillClock();
                }
                // True 0% idle CPU: never re-render a still resting pill every second.
                // Only repaint on live UI updates, window switches, or minute boundary.
                else if (liveUi || DateTime.Now.Second == 0)
                {
                    RenderIslandNow();
                }
                else if (!_animTimer.Enabled && !_state.PointerInsideIsland && tick % 4 == 0)
                {
                    // Release idle Skia/GDI/wallpaper buffers & trim working set while resting
                    // (works for BOTH Auto-Hide AND Always-On resting pill modes!)
                    if (!Dbg.Off("trimmer")) _renderer.TrimIdleMemory();
                    if (!Dbg.Off("trimmer")) MemoryTrimmer.RequestTrim(collect: true, minIntervalMs: 8000);
                }
            };
            _oneHzTimer.Start();

            _radialConverter = new RadialFileConverterForm(_state);
            _quickLook = new QuickLookPreviewForm(_state);
            _radialHook = new RadialConverterHook(_state, this, _radialConverter, _quickLook);
            _wallpaperPicker = new DesktopWallpaperPickerForm(_state);
            _easySnap = new EasySnapService(_state);

            var trayMenu = new ContextMenuStrip();
            _trayMenu = trayMenu;
            foreach (string key in TrayMenuKeys)
            {
                if (key == "Quit OpenPixel") trayMenu.Items.Add(new ToolStripSeparator());
                AddTrayItem(trayMenu, key, TrayHandler(key));
            }
            // The menu is built once, so it must re-read its text when the language changes.
            Core.Localization.LanguageChanged += () =>
            {
                try
                {
                    if (IsHandleCreated && !IsDisposed) BeginInvoke(new Action(RefreshTrayMenuText));
                }
                catch { }
            };

            _trayIcon = new NotifyIcon
            {
                Icon = BrandLogo.TrayIcon() ?? SystemIcons.Application,
                Text = $"OpenPixel {AutoUpdater.CurrentVersion} (Liquid Glass)",
                ContextMenuStrip = trayMenu,
                Visible = true
            };
            _trayIcon.MouseClick += (_, e) =>
            {
                if (e.Button == MouseButtons.Left)
                {
                    if (_state.IslandOpen) CollapseIslandNow();
                    else OpenIslandNow();
                }
            };
        }

        // One source for the tray menu, so the live menu and the self-test preview can
        // never drift apart.
        private static readonly string[] TrayMenuKeys =
        {
            "OpenPixel {0} Settings",
            "Quick Start (Alt+Space)",
            "Desktop Wallpaper Picker (Ctrl+Alt+W)",
            "Welcome setup",
            "Star OpenPixel on GitHub",
            "Pin Desktop Day Clock",
            "Toggle Live Video Wallpaper",
            "Quit OpenPixel"
        };

        private void AddTrayItem(ContextMenuStrip menu, string key, EventHandler onClick)
        {
            ToolStripItem item = menu.Items.Add(TrayText(key), null, onClick);
            _trayTextItems.Add((item, key));
        }

        private static string TrayText(string key)
        {
            string text = Core.Localization.T(key);
            return key.Contains("{0}") ? string.Format(text, AutoUpdater.CurrentVersion) : text;
        }

        private static EventHandler TrayHandler(string key)
        {
            switch (key)
            {
                case "OpenPixel {0} Settings": return (_, _) => _instance?.EnsureSettingsWindow().ToggleVisibility();
                case "Quick Start (Alt+Space)": return (_, _) => _instance?.EnsureQuickStartWindow().TogglePalette();
                case "Desktop Wallpaper Picker (Ctrl+Alt+W)": return (_, _) => _instance?._wallpaperPicker?.TogglePicker();
                case "Welcome setup": return (_, _) => _instance?.EnsureOnboardingWindow().ShowFromStart();
                case "Star OpenPixel on GitHub": return (_, _) => OpenGitHubPage();
                case "Pin Desktop Day Clock": return (_, _) => AuxiliaryWindows.ToggleDesktopWidget(GlobalAppState.Instance, WidgetType.DayClock);
                case "Toggle Live Video Wallpaper":
                    return (_, _) =>
                    {
                        GlobalAppState s = GlobalAppState.Instance;
                        s.Settings.LiveVideoWallpaperEnabled = !s.Settings.LiveVideoWallpaperEnabled;
                        AuxiliaryWindows.UpdateLiveVideoWallpaper(s);
                    };
                case "Quit OpenPixel": return (_, _) => _instance?.Close();
                default: return (_, _) => { };
            }
        }

        /// <summary>Tray menu with the real items and no actions, so a test can render it.</summary>
        public static ContextMenuStrip BuildTrayMenuPreview()
        {
            var menu = new ContextMenuStrip();
            foreach (string key in TrayMenuKeys)
            {
                if (key == "Quit OpenPixel") menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add(TrayText(key));
            }
            return menu;
        }

        private void RefreshTrayMenuText()
        {
            foreach (var (item, key) in _trayTextItems)
            {
                if (item == null || item.IsDisposed) continue;
                item.Text = TrayText(key);
            }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00080000 | 0x00000080 | 0x08000000; // LAYERED | TOOLWINDOW | NOACTIVATE
                return cp;
            }
        }

        protected override bool ShowWithoutActivation => true;

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            BeginInvoke(new Action(() =>
            {
                // The glass reads the desktop with one screen copy now, so every
                // window of ours must be invisible to that copy.
                WindowsSystemHooks.ExcludeOwnWindowsFromCapture();
                AuxiliaryWindows.HookDisplayReclamp(_state);
                AuxiliaryWindows.RestorePinnedWidgets(_state);
                if (_forceOnboarding || !_state.Settings.HasCompletedOnboarding)
                {
                    _state.Settings.LastSeenVersion = AppVersion.Value;
                    EnsureOnboardingWindow().ShowFromStart();
                }
                else if (!string.Equals(_state.Settings.LastSeenVersion, AppVersion.Value, StringComparison.OrdinalIgnoreCase))
                {
                    string notes = _state.Settings.PendingUpdateNotes;
                    _state.Settings.LastSeenVersion = AppVersion.Value;
                    _state.Settings.PendingUpdateNotes = "";
                    ConfigManager.SaveAtomic(_state);
                    WhatsNewWindow.ShowFor(_state, notes);
                }
            }));
            Win32Layered.AddClipboardFormatListener(Handle);
            DragAcceptFiles(Handle, true);
            WindowsSystemHooks.ApplyWindowCaptureAffinity(Handle, _state);

            _instance = this;
            RegisterConfiguredHotkeys();
            for (int i = 0; i < 6; ++i)
            {
                Win32Layered.RegisterHotKey(Handle, HK_SLOT_BASE + i, 0x4003, (uint)(Keys.D1 + i));
            }

            if (_state.Settings.BottomTaskbarEnabled) AuxiliaryWindows.UpdateBottomTaskbar(_state);
            if (_state.Settings.LiveVideoWallpaperEnabled) AuxiliaryWindows.UpdateLiveVideoWallpaper(_state);
            RegisterUsbDeviceNotifications();
            WindowsToastInterceptor.Start(_state);
            RenderIslandNow();
            if (AmbienceShouldAnimate()) StartAnimTimer();

            // Trim startup working-set spike once initialization settles, then periodically while idle
            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                await System.Threading.Tasks.Task.Delay(8000).ConfigureAwait(false);
                if (!Dbg.Off("trimmer")) MemoryTrimmer.RequestTrim(collect: true, minIntervalMs: 0);
                while (!IsDisposed)
                {
                    await System.Threading.Tasks.Task.Delay(25000).ConfigureAwait(false);
                    if (!IsDisposed && !_state.IslandOpen)
                        if (!Dbg.Off("trimmer")) MemoryTrimmer.RequestTrim(collect: true, minIntervalMs: 45000);
                    if (!IsDisposed && _state.Settings.MemoryAutoCleanEnabled)
                        MemoryOptimizerService.CheckAutoClean(true, _state.Settings.MemoryAutoCleanThreshold, _state.IsFullscreenGameActive);
                }
            });
        }

        private static IslandMainForm _instance;

        private static bool TryParseHotkey(string spec, out uint mods, out uint vk)
        {
            mods = 0x4000; // MOD_NOREPEAT
            vk = 0;
            if (string.IsNullOrWhiteSpace(spec)) return false;
            string[] parts = spec.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (string raw in parts)
            {
                string p = raw.Trim();
                if (p.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) || p.Equals("Control", StringComparison.OrdinalIgnoreCase)) mods |= 0x0002;
                else if (p.Equals("Alt", StringComparison.OrdinalIgnoreCase)) mods |= 0x0001;
                else if (p.Equals("Shift", StringComparison.OrdinalIgnoreCase)) mods |= 0x0004;
                else if (p.Equals("Win", StringComparison.OrdinalIgnoreCase)) mods |= 0x0008;
                else if (Enum.TryParse<Keys>(p, true, out Keys k)) vk = (uint)k;
                else if (p.Length == 1 && char.IsLetterOrDigit(p[0])) vk = (uint)char.ToUpperInvariant(p[0]);
            }
            return vk != 0;
        }

        public static void OpenGitHubPage()
        {
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    Process.Start(new ProcessStartInfo("https://github.com/JustNightt/OpenPixel")
                    {
                        UseShellExecute = true
                    });
                }
                catch
                {
                    // Opening a browser is a convenience; never let it take down the island.
                }
            });
        }

        // Shows at most once per local calendar day. The item is always stored in
        // the Notifications list; the transient toast only appears when the resting
        // island is clear. It never blocks or changes a feature.
        private void MaybeShowDailyStarReminder()
        {
            AppSettings s = _state.Settings;
            if (s == null || !s.DailyStarReminder || !s.NotificationsInIsland) return;

            string today = DateTime.Now.ToString("yyyy-MM-dd");
            // A new field (rather than the old reminder-date field) lets people who
            // saw the previous toast-only version get the new Notifications entry
            // once after updating, without changing the daily cadence afterwards.
            if (string.Equals(s.LastStarNotificationDate, today, StringComparison.Ordinal)) return;

            s.LastStarNotificationDate = today;
            // Always store it in the Notifications tab. Only pop the toast when the
            // resting island is actually available, so it never covers an open card
            // or replaces another notice.
            bool showToast = !_state.IslandHidden && !_state.IslandOpen &&
                             !_state.IsFullscreenGameActive && !_state.ToastActive;
            WindowsSystemHooks.PushNotification(
                _state,
                "OpenPixel",
                "Don't forget to star OpenPixel",
                "Support OpenPixel on GitHub",
                Color.FromArgb(255, 232, 192, 39),
                Environment.ProcessId,
                "https://github.com/JustNightt/OpenPixel",
                showNotchToast: showToast);
            try { ConfigManager.SaveAtomic(_state); } catch { }
            RenderIslandNow();
        }

        public static void ReRegisterGlobalHotkeys()
        {
            var inst = _instance;
            if (inst == null || inst.IsDisposed || !inst.IsHandleCreated) return;
            try { inst.BeginInvoke(new Action(inst.RegisterConfiguredHotkeys)); } catch { }
        }

        private void RegisterConfiguredHotkeys()
        {
            for (int id = HK_OPEN_ISLAND; id <= HK_QUICK_START; ++id)
                Win32Layered.UnregisterHotKey(Handle, id);
            var s = _state.Settings;
            void Reg(int id, string spec, uint fallbackMods, uint fallbackVk)
            {
                if (TryParseHotkey(spec, out uint m, out uint vk))
                    Win32Layered.RegisterHotKey(Handle, id, m, vk);
                else
                    Win32Layered.RegisterHotKey(Handle, id, fallbackMods, fallbackVk);
            }
            Reg(HK_OPEN_ISLAND,  s.HotkeyOpenIsland,  0x4003, (uint)Keys.N);
            Reg(HK_PLAY_PAUSE,   s.HotkeyPlayPause,   0x4003, (uint)Keys.P);
            Reg(HK_MUTE_MIC,     s.HotkeyMuteMic,     0x4003, (uint)Keys.M);
            Reg(HK_HIDE_ISLAND,  s.HotkeyHideIsland,  0x4003, (uint)Keys.H);
            Reg(HK_SCREENSHOT,   s.HotkeyScreenshot,  0x4003, (uint)Keys.S);
            Reg(HK_COLOR_PICKER, s.HotkeyColorPicker, 0x4003, (uint)Keys.C);
            if (TryParseHotkey(PhotoModeHotkeySpec, out uint pmMods, out uint pmVk))
                Win32Layered.RegisterHotKey(Handle, HK_PHOTO_MODE, pmMods, pmVk);
            else
                Win32Layered.RegisterHotKey(Handle, HK_PHOTO_MODE, 0x4003, (uint)Keys.L);
            Reg(HK_WALLPAPER_PK, s.HotkeyWallpaperPicker, 0x4003, (uint)Keys.W);
            if (TryParseHotkey(RadialConverterHotkeySpec, out uint rcMods, out uint rcVk))
                Win32Layered.RegisterHotKey(Handle, HK_RADIAL_SECRET, rcMods, rcVk);
            else
                Win32Layered.RegisterHotKey(Handle, HK_RADIAL_SECRET, 0x4003, (uint)Keys.Space);
            if (s.QuickStartEnabled)
                Reg(HK_QUICK_START, s.HotkeyQuickStart, 0x4001, (uint)Keys.Space);
        }

        // Every shortcut that is registered by default. The unit tests compare
        // these so two defaults can never silently shadow each other again.
        public static string[] DefaultHotkeySpecs()
        {
            var s = new AppSettings();
            var specs = new List<string>
            {
                s.HotkeyOpenIsland, s.HotkeyPlayPause, s.HotkeyMuteMic, s.HotkeyHideIsland,
                s.HotkeyScreenshot, s.HotkeyColorPicker, PhotoModeHotkeySpec, s.HotkeyWallpaperPicker,
                RadialConverterHotkeySpec, s.HotkeyQuickStart
            };
            for (int i = 0; i < 6; ++i) specs.Add("Ctrl+Alt+" + (1 + i));
            return specs.ToArray();
        }

        public static bool TryNormalizeHotkey(string spec, out uint mods, out uint vk)
        {
            bool ok = TryParseHotkey(spec, out mods, out vk);
            // Alt+Space and similar have a modifier; a bare letter is also valid.
            return ok;
        }

        private IntPtr _usbNotifyHandle = IntPtr.Zero;
        private long _lastUsbToastMs = 0;
        private readonly long _usbStartupIgnoreUntilMs = ConfigManager.GetTickMs() + 5000;
        private readonly Dictionary<string, long> _usbDeviceCooldownMs = new(StringComparer.OrdinalIgnoreCase);

        [StructLayout(LayoutKind.Sequential)]
        private struct DEV_BROADCAST_DEVICEINTERFACE
        {
            public int dbcc_size;
            public int dbcc_devicetype;
            public int dbcc_reserved;
            public Guid dbcc_classguid;
            public short dbcc_name;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr RegisterDeviceNotificationW(IntPtr hRecipient, IntPtr notificationFilter, uint flags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterDeviceNotification(IntPtr handle);

        private void RegisterUsbDeviceNotifications()
        {
            if (_usbNotifyHandle != IntPtr.Zero || !IsHandleCreated) return;
            try
            {
                var filter = new DEV_BROADCAST_DEVICEINTERFACE
                {
                    dbcc_size = Marshal.SizeOf<DEV_BROADCAST_DEVICEINTERFACE>(),
                    dbcc_devicetype = 5, // DBT_DEVTYP_DEVICEINTERFACE
                    dbcc_classguid = new Guid("A5DCBF10-6530-11D2-901F-00C04FB951ED") // GUID_DEVINTERFACE_USB_DEVICE
                };
                IntPtr buf = Marshal.AllocHGlobal(filter.dbcc_size);
                try
                {
                    Marshal.StructureToPtr(filter, buf, false);
                    _usbNotifyHandle = RegisterDeviceNotificationW(Handle, buf, 0);
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }
            }
            catch { }
        }

        private int _activeFollowMonitorIdx = -1;

        public void PositionOnTargetMonitor(int? overrideMonitorIdx = null)
        {
            Screen[] screens = Screen.AllScreens;
            int desiredIdx = overrideMonitorIdx ?? (_state.Settings.FollowActiveMonitor && _activeFollowMonitorIdx >= 0
                ? _activeFollowMonitorIdx
                : _state.Settings.MonitorIndex);
            int idx = Math.Clamp(desiredIdx, 0, Math.Max(0, screens.Length - 1));
            if (_activeFollowMonitorIdx < 0) _activeFollowMonitorIdx = idx;
            _state.ActiveFollowMonitorIndex = idx;
            Rectangle mon = screens.Length > 0 ? screens[idx].Bounds : new Rectangle(0, 0, 1920, 1080);

            float textFit = _state.Settings.TextScale > 1.0f
                ? Math.Clamp(1.0f + (_state.Settings.TextScale - 1.0f) * 0.45f, 1.0f, 1.30f)
                : 1.0f;
            float scale = Math.Clamp(Math.Max(
                _state.Settings.OpenSizePercent / 100.0f,
                1.0f + Math.Max(0.0f, _state.Settings.PillSizePercent / 100.0f - 1.0f) * 0.55f) * textFit, 0.7f, 2.0f);
            float maxCardW = Math.Max(DipMetrics.CardW + 24.0f, Math.Max(DipMetrics.CardWTerminal, DipMetrics.CardWGitHub));
            float maxCardH = Math.Max(
                Math.Max(DipMetrics.HNotifications, DipMetrics.HMusic + 152.0f),
                Math.Max(DipMetrics.HAiChat, Math.Max(DipMetrics.HTerminal, DipMetrics.HGitHub)));
            int w = Math.Min(Math.Min(4096, mon.Width), (int)MathF.Ceiling(Math.Max(520, (int)MathF.Ceiling(maxCardW * scale) + 80) * K));
            int h = Math.Min(Math.Min(4096, mon.Height), (int)MathF.Ceiling(Math.Max(300, (int)MathF.Ceiling(maxCardH * scale) + 64) * K));
            int x = mon.Left + (mon.Width - w) / 2;
            int y = mon.Top;
            if (_state.Settings.Edge == EdgePlacement.LeftEdge) x = mon.Left;
            else if (_state.Settings.Edge == EdgePlacement.RightEdge) x = mon.Right - w;

            var target = new Rectangle(x, y, w, h);
            if (Bounds != target) Bounds = target;
            // Always re-assert HWND_TOPMOST without activating so the notch never slips behind newly opened windows/tabs.
            if (IsHandleCreated && Visible)
            {
                try { Win32Layered.SetWindowPos(Handle, new IntPtr(-1), x, y, w, h, 0x0010 /* SWP_NOACTIVATE */); } catch { }
            }
        }

        public static void ShowConverterForPath(string path)
        {
            IslandMainForm form = _instance;
            if (form == null || form.IsDisposed) return;
            try
            {
                if (form.IsHandleCreated)
                    form.BeginInvoke(new Action(() => form.ShowConverterOnUi(path)));
                else
                    form.ShowConverterOnUi(path);
            }
            catch { }
        }

        public static void ShowRadialConverterDemo()
        {
            IslandMainForm form = _instance;
            if (form == null || form.IsDisposed) return;
            try
            {
                if (form.IsHandleCreated)
                    form.BeginInvoke(new Action(() => form._radialConverter?.ShowForFile("sample.png", demoPreview: true)));
            }
            catch { }
        }

        public static void ToggleWallpaperPicker()
        {
            IslandMainForm form = _instance;
            if (form == null || form.IsDisposed) return;
            try
            {
                if (form.IsHandleCreated)
                    form.BeginInvoke(new Action(() => form._wallpaperPicker?.TogglePicker()));
            }
            catch { }
        }

        private void ShowConverterOnUi(string path)
        {
            FeatureActions.SetConversionSource(_state, path);
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                _radialConverter?.ShowForFile(path);
            }
        }

        public void OpenIslandNow()
        {
            // Only a real open counts as input. Re-asserting an island that is already
            // open must not restart the still-island frame budget.
            if (!_state.IslandOpen) NoteUserInput();
            lock (_state.SyncRoot)
            {
                if (!_state.Settings.ReopenOnLastTab)
                {
                    _state.ActivePanel = PanelId.Music;
                    _state.ShownPanel = PanelId.Music;
                    _state.PanelSpring.Snap(100.0f);
                }
                else
                {
                    _state.ShownPanel = _state.ActivePanel;
                    _state.PanelSpring.Snap(100.0f);
                }
                float targetH = ThemeSpec.GetExpandedHeight(_state.ShownPanel)
                              + (_state.ShownPanel == PanelId.Music && _state.ShowLyricsInIsland ? 76.0f : 0.0f);
                _state.CardHeightSpring.SetTarget(targetH, _state.Settings.ReduceMotion);
                _state.IslandOpen = true;
                _state.OpenSpring.SetTarget(100.0f, _state.Settings.ReduceMotion);
                _state.FadeSpring.SetTarget(100.0f, _state.Settings.ReduceMotion);
            }
            if (IsHandleCreated)
            {
                try { Win32Layered.SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 /* SWP_NOSIZE|SWP_NOMOVE|SWP_NOACTIVATE */); } catch { }
            }
            StartAnimTimer();
            StepSpringsAndRender();
        }

        // OLE delivers a drag and its drop on the UI thread and does not return until
        // this handler does. Opening the island and painting the first shelf frame
        // inline made the whole drag wait for a paint, and the paint waits on the app
        // behind the notch, which is often the app that is dragging (Explorer). That
        // cycle froze the island: black window, no clicks, "not responding".
        // The handler now only books the state change and posts the open.
        private void OpenIslandNowPosted()
        {
            if (IsDisposed) return;
            if (!IsHandleCreated)
            {
                OpenIslandNow();
                return;
            }
            try { BeginInvoke(new Action(() => { if (!IsDisposed) OpenIslandNow(); })); }
            catch { OpenIslandNow(); }
        }

        // The shell drag must not start from inside the mouse handler: DoDragDrop
        // runs its own message loop and would hold the pointer event for the whole
        // drag, so no frame could be painted while the file travels to a folder.
        // It is posted instead and starts from a free loop, button still down.
        private void StartShelfDragOutPosted()
        {
            if (_shelfDragPosted || IsDisposed) return;
            if (!IsHandleCreated)
            {
                WindowsSystemHooks.StartShelfDragOut(this, _state);
                return;
            }
            _shelfDragPosted = true;
            try
            {
                BeginInvoke(new Action(() =>
                {
                    _shelfDragPosted = false;
                    if (!IsDisposed) WindowsSystemHooks.StartShelfDragOut(this, _state);
                }));
            }
            catch { _shelfDragPosted = false; }
        }

        public void CollapseIslandNow()
        {
            CollapseCount++;
            _focusId = "";
            _focusVisible = false;

            lock (_state.SyncRoot)
            {
                _state.IslandOpen = false;
                _state.OpenSpring.SetTarget(0.0f, _state.Settings.ReduceMotion);
                _state.FadeSpring.SetTarget(0.0f, _state.Settings.ReduceMotion);
                // When collapsing over another app with auto-hide/slim-strip active, go directly
                // into the idle state instead of flashing the intermediate normal/voice pill first.
                bool slimOverApps = _state.Settings.NotchAutoHide;
                if (slimOverApps && _state.IsForegroundMaximized && !_state.ToastActive && !_state.IsFullscreenGameActive)
                {
                    _state.SlimIdleSpring.Snap(100.0f);
                }
            }
            StartAnimTimer();
            StepSpringsAndRender();
        }

    }
}
