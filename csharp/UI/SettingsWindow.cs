using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using OpenPixel.Accessibility;
using OpenPixel.Core;
using OpenPixel.Rendering;
using OpenPixel.Services;

namespace OpenPixel.UI
{
    // ========================================================================
    // OpenPixel Settings - a calm, spacious menu:
    // - Inter typeface (bundled) with a single consistent type scale
    // - Animated navigation pill, hover fades, sliding segmented pills,
    //   springing toggle knobs, eased scrolling and a content fade/slide
    // - Every visible control is wired to real behaviour
    // ========================================================================
    public sealed partial class SettingsWindow : Form
    {
        private const float UiScaleBase = 1.15f;
        private const float RailWidth = 228.0f;
        private const float ContentLeft = 262.0f;
        private const float TopBarHeight = 46.0f;
        private const float HeaderBottom = 114.0f;
        private const float ViewTop = 122.0f;
        private const float ViewBottomPad = 18.0f;

        // Scales row heights cleanly whenever the user increases Font size (TextScale > 100%)
        private float UiScale => Math.Max(1.0f, Math.Clamp(_state.Settings.TextScale, 0.80f, 1.50f));
        // Russian segmented rows stack the label above the track, so they are taller.
        private float SegH => 40.0f + (UiScale - 1.0f) * 20.0f + (Localization.IsRussian ? 38.0f : 0.0f);
        // Russian descriptions wrap to a second line, so toggle rows are taller.
        private float ToggleRowH => 44.0f + (UiScale - 1.0f) * 28.0f + (Localization.IsRussian ? 12.0f : 0.0f);
        private float SliderH => 32.0f + (UiScale - 1.0f) * 14.0f;
        private const float HairH = 14.0f;

        private readonly GlobalAppState _state;
        private readonly Action _onSettingsChanged;
        private readonly Action _onOpenIslandPreview;
        private readonly Action _onOpenOnboarding;
        private readonly LiquidGlassRenderer _renderer = new();

        private bool _langDropdownOpen = false;
        private RectangleF _langAnchorRect = RectangleF.Empty;
        private bool _versionDropdownOpen = false;
        private RectangleF _versionAnchorRect = RectangleF.Empty;
        private int _versionDropdownStart = 0;
        private long _lastAboutPaintMs = 0;
        private int _aboutReleasesRevision = 0;
        private Bitmap _wheelBitmap;
        private RectangleF _wheelRect = RectangleF.Empty;
        private RectangleF _valBarRect = RectangleF.Empty;
        private bool _draggingWheel = false;
        private bool _draggingValBar = false;
        private float _wheelHue = 0.0f;
        private float _wheelSat = 0.0f;
        private float _wheelVal = 1.0f;
        private int _wheelSyncArgb = 0;

        // Every language the app has text for, in display order.
        private static readonly (string Code, string Label)[] LanguageOptions = Localization.LanguageOptions;

        private static string AppVersionString
        {
            get
            {
                Version v = typeof(SettingsWindow).Assembly.GetName().Version;
                return v != null ? v.ToString(4) : AutoUpdater.CurrentVersion + ".0";
            }
        }

        private float _uiScale = UiScaleBase;
        private float LogicalWidth => Width / _uiScale;
        private float LogicalHeight => Height / _uiScale;

        private float _mouseX = -1000.0f;
        private float _mouseY = -1000.0f;
        private float _scrollShown = 0.0f;
        private float _scrollTarget = 0.0f;
        private float _previewTimeSec = 0.0f;
        private float _previewOpenAnim = 1.0f;
        private float _maxScroll = 0.0f;

        private bool _draggingTitlebar = false;
        private bool _maximized = false;
        private Rectangle _preMaximizeBounds = Rectangle.Empty;
        private int _dragOffX, _dragOffY;
        private long _lastDiscordJoinMs = 0;

        private readonly System.Windows.Forms.Timer _saveTimer = new() { Interval = 350 };
        private readonly System.Windows.Forms.Timer _animTimer = new() { Interval = 16 };
        private long _lastAnimMs;
        private bool _savePending = false;
        private bool _rendering = false;
        private bool _repaintQueued = false;

        // Cached composited window backdrop (glass blur + scrim + sheen + borders)
        // so scrolling and hover animations blit in <0.5ms instead of re-blurring/re-blending the full window.
        private Bitmap _bgCacheBitmap;
        private Rectangle _bgCacheBounds = Rectangle.Empty;
        private SurfaceTheme _bgCacheTheme = (SurfaceTheme)(-1);
        private float _bgCacheBlur = -1.0f;
        private float _bgCacheScale = -1.0f;
        private long _bgCacheMs = 0;

        // Animated state
        private float _navY = 0.0f;
        private float _navTargetY = 0.0f;
        private float _contentFade = 1.0f;
        private float _windowReveal = 1.0f;
        private float _scrollBarFade = 0.0f;
        private bool _searchFocused;
        private bool _suppressActivationKeyPress;
        // Keyboard focus ring over the painted hit regions (Settings is also fully
        // custom drawn, so WinForms never creates real child controls to focus).
        private string _focusId = "";
        private bool _focusVisible;
        internal string FocusedHitId => _focusId;
        private long _lastSearchPaintMs;
        private long _lastSearchKeystrokeMs;

        private static readonly RectangleF SearchFieldRect = new(12, 50, RailWidth - 24, 32);
        private readonly Dictionary<string, float> _toggleValue = new();
        private readonly Dictionary<string, float> _toggleTarget = new();
        private readonly Dictionary<string, float> _segValue = new();
        private readonly Dictionary<string, float> _segTarget = new();
        private readonly Dictionary<string, float> _hoverValue = new();
        private readonly Dictionary<string, float> _hoverTarget = new();
        private readonly List<(SettingsCategory Cat, string Label, string Icon)> _visibleCats = new();
        private DesktopWidgetForm _widgetPreviewForm;
        private readonly HashSet<WidgetType> _failedDesktopPreviews = new();

        private static readonly (SettingsCategory Cat, string Label, string Icon)[] Categories =
        {
            (SettingsCategory.General,       "General",       "sliders-horizontal"),
            (SettingsCategory.Appearance,    "Appearance",    "palette"),
            (SettingsCategory.Island,        "Notch & Island","island"),
            (SettingsCategory.Panels,        "Notifications", "bell"),
            (SettingsCategory.Taskbar,       "Taskbar",       "taskbar"),
            (SettingsCategory.Widgets,       "Widgets",       "gauge"),
            (SettingsCategory.Wallpaper,     "Wallpaper",     "image"),
            (SettingsCategory.Calls,         "Calls",         "mic"),
            (SettingsCategory.Streaming,     "Streaming",     "radio"),
            (SettingsCategory.Gaming,        "Gaming",        "gamepad"),
            (SettingsCategory.AiAgents,      "AI Agents",     "terminal"),
            (SettingsCategory.Tools,         "Phone & Tools", "zap"),
            (SettingsCategory.Keys,          "Shortcuts",     "keyboard"),
            (SettingsCategory.Accessibility, "Accessibility", "eye"),
            (SettingsCategory.About,         "About",         "info"),
            (SettingsCategory.Configs,       "Configs",       "clipboard")
        };

        private readonly record struct SearchSettingItem(
            string Title, string Description, SettingsCategory Cat, string Keywords);

        private static readonly SearchSettingItem[] SearchCatalog =
        {
            // General
            new("Language", "Choose the display language for OpenPixel", SettingsCategory.General, "language locale english spanish french german"),
            new("Run at startup", "Start OpenPixel automatically when signing in to Windows", SettingsCategory.General, "startup boot autostart launch windows login"),
            new("Draw with the processor", "Software rendering fallback if GPU driver causes black box or flicker", SettingsCategory.General, "cpu processor software render black box flicker gpu"),
            new("Easy Snap (Window Zones)", "Drag any window + hold Shift to snap into custom per-monitor zones", SettingsCategory.General, "easy snap window zones tiling shift layout spacing gap"),

            // Appearance
            new("Shape (Island / Notch)", "Floating island or notch joined to the top edge", SettingsCategory.Appearance, "shape island notch pill style"),
            new("Size & Open size", "Adjust the resting pill size and expanded open notch size", SettingsCategory.Appearance, "size pill open width height scale"),
            new("Idle length & Idle width", "Customize the length and thickness of the slim idle strip (or hide it)", SettingsCategory.Appearance, "idle length width thickness slim line hidden bar"),
            new("Font size", "Scale text across OpenPixel (80% – 140%)", SettingsCategory.Appearance, "font size text scale bigger smaller readability"),
            new("Motion speed", "Fluid, balanced, or battery saver spring animations", SettingsCategory.Appearance, "motion animation speed fluid balanced battery"),
            new("Theme & Surface (Liquid Glass / Acrylic)", "Switch between Liquid Glass, Candy Glass, Acrylic, Pure Black, Soft themes", SettingsCategory.Appearance, "theme surface liquid glass acrylic candy frosted dark light rose lavender peach sakura"),
            new("Glass blur", "Adjust Liquid Glass & Acrylic backdrop blur intensity", SettingsCategory.Appearance, "glass blur radius transparency frosted"),
            new("Accent color & Sync to audio", "Pick a custom accent color or tint UI to match playing music", SettingsCategory.Appearance, "accent color palette sync audio music tint"),
            new("Card background & Corners", "Album colors vs plain surface and corner roundness", SettingsCategory.Appearance, "card background corners radius roundness"),
            new("Music visuals (Progress bar & Visualizer)", "Customize scrub bar animation and closed-pill equaliser style", SettingsCategory.Appearance, "music visuals progress bar wave pixels comet visualizer equalizer"),

            // Notch & Island
            new("Auto-hide notch", "Keep normal pill on desktop and collapse to slim strip over maximized apps", SettingsCategory.Island, "auto hide autohide slim strip collapse idle maximized"),
            new("When the island opens (Last tab / Music)", "Reopen onto the last-viewed tab or always open on Music", SettingsCategory.Island, "reopen last tab music open behavior"),
            new("Edge & Monitor placement", "Choose Top centre / Left / Right edge, target display, or follow cursor", SettingsCategory.Island, "edge monitor display multi monitor follow cursor placement"),
            new("Hover open delay", "How long to hover before the notch expands", SettingsCategory.Island, "hover delay open speed sensitivity"),
            new("Tab scroll speed", "Customize mouse scroll-wheel speed across notch tabs", SettingsCategory.Island, "tab scroll speed wheel sensitivity"),
            new("Show clock when idle", "Toggle the live clock on or off in the resting idle notch", SettingsCategory.Island, "clock time idle resting hide show"),
            new("Show song title in closed island", "Display track name between cover art and equalizer bars", SettingsCategory.Island, "song title track name closed pill"),
            new("Show live lyrics on resting notch", "Display synced Spotify lyrics directly on the resting notch", SettingsCategory.Island, "lyrics spotify resting notch live"),
            new("Screenshot mode & Privacy", "Lock notch open (Ctrl+Alt+L), mockup music, or hide from screenshots/OBS", SettingsCategory.Island, "screenshot privacy hide obs discord lock open mockup"),
            new("Notch modules (Reorder & Toggle)", "Enable, disable, and drag-reorder tabs in the notch", SettingsCategory.Island, "modules tabs reorder drag calendar focus weather stocks notes todo ram storage terminal"),

            // Notifications
            new("Notifications in the island", "Show incoming Windows & phone notifications in the notch", SettingsCategory.Panels, "notifications alerts banner popup toast"),
            new("Clock timestamps in notifications", "Show exact time (14:32) instead of relative time", SettingsCategory.Panels, "timestamps clock time notifications"),
            new("Volume in the island", "Show volume level OSD popup in the top notch", SettingsCategory.Panels, "volume osd sound audio popup"),
            new("Clipboard history", "Keep local history of copied text & verification codes", SettingsCategory.Panels, "clipboard history copy paste otp"),
            new("Excluded notification apps", "Block notifications from specific apps (Discord, Chrome, Slack...)", SettingsCategory.Panels, "exclude block mute apps notifications"),

            // Taskbar
            new("OpenPixel bottom taskbar", "Custom Liquid Glass taskbar with Start, pinned apps, tray overflow & clock", SettingsCategory.Taskbar, "taskbar bottom bar dock tray overflow arrow"),
            new("Auto-hide taskbar when maximized", "Hide custom taskbar behind maximized windows", SettingsCategory.Taskbar, "taskbar auto hide maximized"),
            new("Show on every monitor & Window previews", "Multi-monitor taskbar, per-screen apps, hover previews, Win+1-9 shortcuts", SettingsCategory.Taskbar, "taskbar monitor previews win number shortcut"),

            // Widgets
            new("Desktop widgets", "Day clock, minimal clock, vinyl player, album card, lyrics, calendar, focus, weather, stats, todo, batteries", SettingsCategory.Widgets, "widgets desktop clock vinyl album lyrics calendar focus weather stats todo world clock photos batteries"),
            new("Widget style & color wheel", "Resize desktop widgets and pick global or per-widget colors", SettingsCategory.Widgets, "widget style color wheel hex size outline"),

            // Wallpaper
            new("Desktop wallpaper picker", "Carousel picker for images & videos with per-monitor screen selector", SettingsCategory.Wallpaper, "wallpaper picker folder carousel monitor screen per screen"),
            new("Play a live video wallpaper", "Hardware-accelerated looping MP4/MOV/MKV/WebM wallpaper across all monitors", SettingsCategory.Wallpaper, "live video wallpaper mp4 mkv mov webm openplayer multi monitor"),
            new("Pause wallpaper under maximized windows", "Automatically pause live video when covered by a maximized window or game", SettingsCategory.Wallpaper, "pause video wallpaper covered maximized battery cpu gpu"),
            new("Wallpaper colors (Hue, Saturation, Brightness, Contrast)", "Live color grading sliders for your video wallpaper", SettingsCategory.Wallpaper, "hue saturation brightness contrast color grading wallpaper"),

            // Calls
            new("Global mic mute notice & voice waveform", "Ctrl+Alt+M mute banner and curved voice wave bar along the notch", SettingsCategory.Calls, "microphone mic mute voice waveform discord call"),

            // Streaming
            new("Stream chat drawer & OBS recording pill", "Movable Twitch/YouTube chat overlay and live OBS recording timer", SettingsCategory.Streaming, "stream twitch youtube chat obs recording"),

            // Gaming
            new("Fullscreen game overlay & FPS strip", "Show compact telemetry/FPS strip or hide OpenPixel completely in games", SettingsCategory.Gaming, "gaming fps overlay fullscreen strip"),

            // AI Agents
            new("Coding agent monitor (AI tokens)", "Track Claude Code, Codex, and Antigravity live & all-time token usage", SettingsCategory.AiAgents, "ai agents claude codex antigravity tokens usage tracker"),

            // Phone & Tools
            new("PC Deck & Phone App (Android & iOS)", "Wireless Wi-Fi remote, QR pairing for Android APK & iOS Web App, OTP sync", SettingsCategory.Tools, "phone deck android ios iphone qr pair wifi otp sms"),
            new("Stream Deck keys (Phone Apps)", "Configure 6 quick-launch app slots for your phone remote", SettingsCategory.Tools, "stream deck launcher keys phone apps"),
            new("Second Screen (phone as extra display)", "Show this PC's screen on the paired phone and control the mouse and keyboard over Wi-Fi", SettingsCategory.Tools, "second screen monitor display phone extra display remote touch"),
            new("Radial File Converter", "GTA-style radial wheel to convert images, audio, and video files", SettingsCategory.Tools, "radial file converter png jpg webp mp3 mp4"),

            // Shortcuts
            new("Quick Start launcher (Alt + Space)", "Raycast-style Rust command palette for apps, math, units & clipboard", SettingsCategory.Keys, "quick start raycast launcher alt space calculator"),
            new("Global shortcuts", "Customize keyboard hotkeys for OpenPixel actions", SettingsCategory.Keys, "shortcuts hotkeys keybindings keyboard"),

            // Accessibility
            new("Higher contrast & Reduce motion", "Stronger borders, snap transitions without spring bounce, notice duration", SettingsCategory.Accessibility, "accessibility contrast reduce motion notice duration"),

            // About
            new("Version, Updates & Rollback", "Install the latest version, roll back, or pick any older release. Export diagnostics, rerun setup, join Discord.", SettingsCategory.About, "about version update rollback downgrade older release history diagnostics onboarding discord github star"),

            // Configs
            new("Share your look, or load a look from a friend", "A config is one short line. Send it in a chat, paste it here, and the island looks the same.", SettingsCategory.Configs, "configs config profile profiles share export import paste copy look theme template"),
            new("Profiles", "Each saved look has a name. Use one to switch the whole look at once.", SettingsCategory.Configs, "profiles use delete rename name saved")
        };

        private static string CategoryLabelFor(SettingsCategory cat)
        {
            var found = Array.Find(Categories, c => c.Cat == cat);
            return string.IsNullOrEmpty(found.Label) ? cat.ToString() : found.Label;
        }

        // Built once: the search filter asks for every category on every frame, and
        // the old version built fifteen strings per frame for the same answer.
        private static readonly Dictionary<SettingsCategory, string> _searchKeywordsCache = new();

        private static string SearchKeywordsFor(SettingsCategory cat)
        {
            if (_searchKeywordsCache.TryGetValue(cat, out string cached)) return cached;
            var sb = new System.Text.StringBuilder();
            foreach (var item in SearchCatalog)
            {
                if (item.Cat == cat)
                {
                    sb.Append(item.Title).Append(' ').Append(item.Description).Append(' ').Append(item.Keywords).Append(' ');
                }
            }
            cached = sb.ToString();
            _searchKeywordsCache[cat] = cached;
            return cached;
        }

        private static readonly Color[] AccentChoices =
        {
            Color.FromArgb(255, 88, 166, 255), Color.FromArgb(255, 156, 113, 255),
            Color.FromArgb(255, 255, 105, 180), Color.FromArgb(255, 255, 159, 67),
            Color.FromArgb(255, 48, 209, 88), Color.FromArgb(255, 245, 245, 247)
        };

        public SettingsWindow(GlobalAppState state, Action onSettingsChanged, Action onOpenIslandPreview = null, Action onOpenOnboarding = null)
        {
            _state = state;
            _onSettingsChanged = onSettingsChanged;
            _onOpenIslandPreview = onOpenIslandPreview;
            _onOpenOnboarding = onOpenOnboarding;
            Text = $"OpenPixel {AutoUpdater.CurrentVersion} Settings";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            try { Icon = BrandLogo.WindowIcon() ?? System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? ""); } catch { }
            TopMost = false;
            KeyPreview = true;
            StartPosition = FormStartPosition.Manual;
            _saveTimer.Tick += (_, _) => FlushPendingSave();
            _animTimer.Tick += (_, _) => StepAnimations();

            Rectangle work = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1366, 768);
            float dpi = 1.0f;
            try
            {
                using var probe = Graphics.FromHwnd(IntPtr.Zero);
                dpi = Math.Clamp(probe.DpiX / 96.0f, 1.0f, 2.5f);
            }
            catch { }
            _uiScale = Math.Min(UiScaleBase * dpi, 4.0f);

            int w = Math.Min(Math.Max((int)(860 * dpi), 680), (int)(work.Width * 0.90f));
            int h = Math.Min(Math.Max((int)(620 * dpi), 500), (int)(work.Height * 0.88f));
            Bounds = new Rectangle(work.Left + (work.Width - w) / 2, work.Top + (work.Height - h) / 2, w, h);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00080000; // WS_EX_LAYERED
                return cp;
            }
        }

        private bool _swallowing = false;
        private Rectangle _normalBounds = Rectangle.Empty;
        private readonly List<(PanelId Pid, RectangleF GripRect, RectangleF RowRect, int OrderPos, string Name, string Sub)> _moduleDragSlots = new();
        private PanelId? _dragModulePid;
        private float _dragModuleOffsetY;
        private float _dragModuleCurY;
        private float _dragModuleTargetY;
        private string _dragModuleName = "";
        private string _dragModuleSub = "";

        // The Settings window is borderless, so Windows does not offer its own
        // maximize box. Toggle between the saved floating bounds and the monitor
        // work area (so the taskbar stays visible) from the title button or a
        // title-bar double-click.
        public void ToggleMaximize()
        {
            if (IsDisposed) return;
            Rectangle work = Screen.FromControl(this).WorkingArea;
            if (!_maximized)
            {
                _preMaximizeBounds = Bounds;
                _maximized = true;
                Bounds = work;
            }
            else
            {
                _maximized = false;
                Rectangle restore = !_preMaximizeBounds.IsEmpty ? _preMaximizeBounds : _normalBounds;
                if (restore.IsEmpty || restore.Width < 600 || restore.Height < 400)
                {
                    work = Screen.FromControl(this).WorkingArea;
                    int w = Math.Min(860, (int)(work.Width * 0.90f));
                    int h = Math.Min(620, (int)(work.Height * 0.88f));
                    restore = new Rectangle(work.Left + (work.Width - w) / 2, work.Top + (work.Height - h) / 2, w, h);
                }
                Bounds = restore;
            }
            _normalBounds = _maximized ? _preMaximizeBounds : Bounds;
            _bgCacheBounds = Rectangle.Empty;
            _lastAnimMs = Environment.TickCount64;
            if (!_animTimer.Enabled) _animTimer.Start();
            RenderNow();
        }

        public void DismissWithSwallow()
        {
            FlushPendingSave();
            _langDropdownOpen = false;
            _versionDropdownOpen = false;
            _draggingTitlebar = false;
            _draggingWheel = false;
            _draggingValBar = false;
            _dragModulePid = null;
            Cursor = Cursors.Default;
            _focusId = "";
            _focusVisible = false;
            _renderer.ClearActiveDrag();
            if (Capture) Capture = false;
            if (!Visible) return;
            if (!_swallowing && !_maximized && Width >= 600 && Height >= 400) _normalBounds = Bounds;
            if (_state.Settings.ReduceMotion)
            {
                _swallowing = false;
                Hide();
                return;
            }
            _swallowing = true;
            _lastAnimMs = Environment.TickCount64;
            if (!_animTimer.Enabled) _animTimer.Start();
        }

        public void ToggleVisibility()
        {
            if (Visible && !_swallowing) DismissWithSwallow();
            else
            {
                _swallowing = false;
                _draggingTitlebar = false;
                _draggingWheel = false;
                _draggingValBar = false;
                _dragModulePid = null;
                Cursor = Cursors.Default;
                _renderer.ClearActiveDrag();
                if (_maximized)
                {
                    Bounds = Screen.FromControl(this).WorkingArea;
                }
                else if (!_normalBounds.IsEmpty && _normalBounds.Width >= 600 && _normalBounds.Height >= 400)
                    Bounds = _normalBounds;
                else if (Width >= 600 && Height >= 400)
                    _normalBounds = Bounds;

                if (_state.Settings.ReduceMotion)
                {
                    _windowReveal = 1.0f;
                    _contentFade = 1.0f;
                }
                else
                {
                    // No fade-in and no slide: the window and its glass are complete
                    // on the first frame. Only the close still fades out.
                    _windowReveal = 1.0f;
                    _contentFade = 0.0f;
                }
                _bgCacheBounds = Rectangle.Empty;
                _lastAnimMs = Environment.TickCount64;
                Show();
                Activate();
                if (!_animTimer.Enabled) _animTimer.Start();
                RenderNow();
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            _draggingTitlebar = false;
            _draggingWheel = false;
            _draggingValBar = false;
            if (_dragModulePid.HasValue)
            {
                _dragModulePid = null;
                Cursor = Cursors.Default;
                RequestRender();
            }
            _renderer.ClearActiveDrag();
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            bool needRepaint = _searchFocused || _langDropdownOpen || _versionDropdownOpen;
            _searchFocused = false;
            _langDropdownOpen = false;
            _versionDropdownOpen = false;
            _draggingTitlebar = false;
            _draggingWheel = false;
            _draggingValBar = false;
            _renderer.ClearActiveDrag();
            if (Capture) Capture = false;
            _mouseX = -1000.0f;
            _mouseY = -1000.0f;
            if (needRepaint) RequestRender();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible) _searchFocused = false;
            if (Visible)
            {
                _lastAnimMs = 0;
                _animTimer.Start();
                RenderNow();
            }
            else
            {
                _animTimer.Stop();
                FlushPendingSave();
                _bgCacheBitmap?.Dispose();
                _bgCacheBitmap = null;
                _renderer.TrimIdleMemory();
                MemoryTrimmer.RequestTrim();
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                DismissWithSwallow();
                return;
            }
            base.OnFormClosing(e);
        }

        private int _recordingShortcutIdx = -1;

        private string GetShortcutValue(int idx) => idx switch
        {
            0 => _state.Settings.HotkeyOpenIsland,
            1 => _state.Settings.HotkeyPlayPause,
            2 => _state.Settings.HotkeyMuteMic,
            3 => _state.Settings.HotkeyHideIsland,
            4 => _state.Settings.HotkeyScreenshot,
            5 => _state.Settings.HotkeyColorPicker,
            6 => string.IsNullOrWhiteSpace(_state.Settings.HotkeyQuickStart) ? "Alt+Space" : _state.Settings.HotkeyQuickStart,
            _ => "Ctrl+Alt+N"
        };

        private void SetShortcutValue(int idx, string val)
        {
            switch (idx)
            {
                case 0: _state.Settings.HotkeyOpenIsland = val; break;
                case 1: _state.Settings.HotkeyPlayPause = val; break;
                case 2: _state.Settings.HotkeyMuteMic = val; break;
                case 3: _state.Settings.HotkeyHideIsland = val; break;
                case 4: _state.Settings.HotkeyScreenshot = val; break;
                case 5: _state.Settings.HotkeyColorPicker = val; break;
                case 6: _state.Settings.HotkeyQuickStart = val; break;
            }
            NotifyChanged();
            IslandMainForm.ReRegisterGlobalHotkeys();
        }


        private void NotifyChanged()
        {
            _savePending = true;
            _saveTimer.Stop();
            _saveTimer.Start();
            _onSettingsChanged?.Invoke();
            RequestRender();
        }

        private void FlushPendingSave()
        {
            _saveTimer.Stop();
            if (!_savePending) return;
            _savePending = false;
            ConfigManager.SaveAtomic(_state);
        }

        private bool _repaintScheduled;

        // Toggles used to paint the whole panel synchronously, so every click paid
        // for a full Liquid Glass capture. Coalesce bursts of changes into one
        // paint on the next message loop turn instead.
        private void RequestRender()
        {
            if (IsDisposed || !IsHandleCreated || !Visible) return;
            if (_rendering) { _repaintQueued = true; return; }
            if (_repaintScheduled) return;
            _repaintScheduled = true;
            try
            {
                BeginInvoke(new Action(() =>
                {
                    _repaintScheduled = false;
                    if (!IsDisposed && Visible) RenderNow();
                }));
            }
            catch
            {
                _repaintScheduled = false;
            }
        }

        private void ScheduleRepaint()
        {
            try
            {
                if (IsHandleCreated && !IsDisposed)
                    BeginInvoke(new Action(() => { if (!IsDisposed) RenderNow(); }));
            }
            catch { }
        }

        // ---- --perf-test counters -------------------------------------------
        // Frame cost of this window, so the benchmark reports a measured number
        // instead of an opinion. Incrementing two longs per frame costs nothing.
        public static int PerfFrames;
        public static double PerfFrameMs;
        public static double PerfFrameMaxMs;
        public static int PerfDragFrames;
        // Bounds.Top of the backdrop the last frame actually sampled.
        public static int PerfFrameTop;
        public static bool PerfMeasuring;
        // Did the very first presented frame already show the blurred desktop?
        public static bool PerfFirstFrameGlass;
        public static int PerfFramesWithGlass;

        public void RenderNow()
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (_rendering) { _repaintQueued = true; return; }
            _rendering = true;
            long perfStart = PerfMeasuring ? Stopwatch.GetTimestamp() : 0;
            try { RenderFrame(); }
            catch { /* A failed GDI+ frame must never take down the app. */ }
            finally
            {
                _rendering = false;
                if (perfStart != 0)
                {
                    double ms = Stopwatch.GetElapsedTime(perfStart).TotalMilliseconds;
                    ++PerfFrames;
                    PerfFrameMs += ms;
                    if (ms > PerfFrameMaxMs) PerfFrameMaxMs = ms;
                }
                if (_repaintQueued)
                {
                    _repaintQueued = false;
                    ScheduleRepaint();
                }
            }
        }

        private long _lastDragPaintMs;

        // Title drag moved the window. This used to do nothing, so the glass kept
        // the backdrop of the old position until the mouse came up. Repaint at
        // 30 fps while dragging: the glass then tracks the window in real time.
        private void OnTitleDragMoved()
        {
            long now = Environment.TickCount64;
            if (now - _lastDragPaintMs < 33) return;
            _lastDragPaintMs = now;
            RenderNow();
        }

        // --perf-test hook: move the window exactly the way a title drag does,
        // then let the production drag path decide when to repaint.
        public void TestDragStep(int dx, int dy)
        {
            _draggingTitlebar = true;
            Location = new Point(Left + dx, Top + dy);
            OnTitleDragMoved();
        }

        // Dev harness: the pixels of the last presented frame, for the before/after
        // image compare of the Settings window.
        public bool SaveFramePng(string path) => _renderer.SaveSurfacePng(path);

        internal float TestUiScale => _uiScale;
        internal string TestQuery => _state.SettingsSearchQuery ?? "";
        internal float TestMaxScroll => _maxScroll;

        // Dev harness: jump the page to a scroll offset without a mouse wheel.
        public void TestScrollTo(float y)
        {
            _scrollTarget = y;
            _scrollShown = y;
        }

        // Dev harness: press a drawn control the same way a mouse click does, so the
        // click path itself is tested and not only the method behind it.
        public bool TestClickHit(string id)
        {
            IReadOnlyList<HitRegion> regions = _renderer.HitRegions;
            for (int i = regions.Count - 1; i >= 0; --i)
            {
                HitRegion region = regions[i];
                if (region == null || !string.Equals(region.Id, id, StringComparison.Ordinal)) continue;
                try { region.OnClick?.Invoke(); } catch { return false; }
                return true;
            }
            return false;
        }

        // Dev harness: put text in the Configs name field as if it had been typed.
        public void TestSetConfigName(string name) => _cfgName = name ?? "";

        public void TestDragEnd()
        {
            _draggingTitlebar = false;
            _bgCacheBounds = Rectangle.Empty;
            RequestRender();
        }

        // --------------------------------------------------------------------
        // Animation clock
        // --------------------------------------------------------------------
        private static float Approach(float value, float target, float dt, float rate)
            => value + (target - value) * (1.0f - MathF.Exp(-rate * dt));

        private static bool EaseMap(Dictionary<string, float> values, Dictionary<string, float> targets, float dt, float rate)
        {
            bool moved = false;
            foreach (var pair in targets)
            {
                if (!values.TryGetValue(pair.Key, out float current)) current = pair.Value;
                float target = pair.Value;
                float next = current + (target - current) * Math.Min(1.0f, dt * rate);
                if (MathF.Abs(next - target) < 0.004f)
                {
                    next = target;
                    moved |= MathF.Abs(current - target) > 0.0001f;
                }
                else moved = true;
                values[pair.Key] = next;
            }
            return moved;
        }

        private void StepAnimations()
        {
            if (!Visible)
            {
                _animTimer.Stop();
                return;
            }

            long now = Environment.TickCount64;
            float dt = _lastAnimMs > 0 ? Math.Clamp((now - _lastAnimMs) / 1000.0f, 0.001f, 0.08f) : 0.016f;
            _lastAnimMs = now;

            bool moved = false;

            float nav = Approach(_navY, _navTargetY, dt, 11.5f);
            if (MathF.Abs(nav - _navTargetY) > 0.15f) moved = true; else nav = _navTargetY;
            _navY = nav;

            float revealTarget = _swallowing ? 0.0f : 1.0f;
            float revealRate = _swallowing ? 14.5f : 9.5f;
            float reveal = Approach(_windowReveal, revealTarget, dt, revealRate);
            if (MathF.Abs(reveal - revealTarget) > 0.012f) moved = true;
            else reveal = revealTarget;
            _windowReveal = reveal;


            if (_swallowing && _windowReveal <= 0.015f)
            {
                _swallowing = false;
                if (_maximized && !_preMaximizeBounds.IsEmpty) Bounds = _preMaximizeBounds;
                else if (!_normalBounds.IsEmpty) Bounds = _normalBounds;
                Hide();
                return;
            }

            if (_contentFade < 1.0f)
            {
                _contentFade = Math.Min(1.0f, _contentFade + dt * 3.8f);
                moved = true;
            }

            if (_dragModulePid.HasValue)
            {
                float nextDragY = Approach(_dragModuleCurY, _dragModuleTargetY, dt, 18.0f);
                if (MathF.Abs(nextDragY - _dragModuleTargetY) > 0.2f) moved = true;
                else nextDragY = _dragModuleTargetY;
                _dragModuleCurY = nextDragY;
            }

            float scroll = Approach(_scrollShown, _scrollTarget, dt, 13.0f);
            if (MathF.Abs(scroll - _scrollTarget) > 0.15f) moved = true; else scroll = _scrollTarget;
            _scrollShown = scroll;

            float barFadeTarget = _maxScroll > 1.0f && _scrollShown > 0.5f ? 1.0f : 0.35f;
            _scrollBarFade = Approach(_scrollBarFade, barFadeTarget, dt, 9.0f);

            moved |= EaseMap(_toggleValue, _toggleTarget, dt, 11.5f);
            moved |= EaseMap(_segValue, _segTarget, dt, 12.5f);
            moved |= EaseMap(_hoverValue, _hoverTarget, dt, 12.0f);

            // Browser-style caret blink (~530ms cycle) without excessive repaints
            if (_searchFocused && now - _lastSearchPaintMs >= 260)
            {
                _lastSearchPaintMs = now;
                moved = true;
            }

            if (_state.ActiveSettingsCat == SettingsCategory.Appearance)
            {
                float openTarget = _previewResting ? 0.0f : 1.0f;
                float nextOpen = Approach(_previewOpenAnim, openTarget, dt, _state.Settings.ReduceMotion ? 40.0f : 14.0f);
                if (MathF.Abs(nextOpen - openTarget) > 0.004f) moved = true; else nextOpen = openTarget;
                _previewOpenAnim = nextOpen;

                if (!_state.Settings.ReduceMotion)
                {
                    _previewTimeSec += dt;
                    if (_previewPlaying && !_state.Media.HasSession)
                    {
                        _previewProgress += dt * 0.018f;
                        if (_previewProgress > 1.0f) _previewProgress = 0.0f;
                    }
                    // The preview only earns frames while it is moving and being looked
                    // at: 30 fps, not 50, and none at all while the pointer is away.
                    bool previewMoving = (_state.Media.HasSession && _state.Media.IsPlaying) ||
                                         (_previewPlaying && !_state.Media.HasSession);
                    bool pointerOverWindow = _mouseX > -1.0f && _mouseY > -1.0f &&
                                             _mouseX <= LogicalWidth && _mouseY <= LogicalHeight;
                    if (previewMoving && pointerOverWindow && now - _lastHoverPaintMs >= 33)
                    {
                        _lastHoverPaintMs = now;
                        moved = true;
                    }
                }
            }

            // The About pane shows live download progress and the release list.
            bool aboutLive = _state.ActiveSettingsCat == SettingsCategory.About &&
                (AutoUpdater.IsBusy || !AutoUpdater.HasReleaseList ||
                 AutoUpdater.ReleasesRevision != _aboutReleasesRevision);
            if (aboutLive && now - _lastAboutPaintMs >= 250)
            {
                _lastAboutPaintMs = now;
                moved = true;
            }

            // A focused Configs field blinks its caret, so it needs frames.
            if (_cfgFocus != 0 && _state.ActiveSettingsCat == SettingsCategory.Configs && now - _lastSearchPaintMs >= 260)
            {
                _lastSearchPaintMs = now;
                moved = true;
            }

            if (moved) RenderNow();
            else if (_state.ActiveSettingsCat != SettingsCategory.Appearance && !_searchFocused && _cfgFocus == 0)
                _animTimer.Stop();
        }

        private float GetToggle(string key, bool value)
        {
            float target = value ? 1.0f : 0.0f;
            if (!_toggleTarget.ContainsKey(key)) { _toggleTarget[key] = target; _toggleValue[key] = target; }
            return _toggleValue.TryGetValue(key, out float v) ? v : target;
        }

        private float GetSeg(string key, int index)
        {
            if (!_segTarget.ContainsKey(key)) { _segTarget[key] = index; _segValue[key] = index; }
            return _segValue.TryGetValue(key, out float v) ? v : index;
        }

        private float GetHover(string key, bool hovered)
        {
            _hoverTarget[key] = hovered ? 1.0f : 0.0f;
            if (!_hoverValue.ContainsKey(key)) _hoverValue[key] = 0.0f;
            return _hoverValue[key];
        }

        private static Color Mix(Color a, Color b, float t)
        {
            t = Math.Clamp(t, 0.0f, 1.0f);
            return Color.FromArgb(
                (int)(a.A + (b.A - a.A) * t),
                (int)(a.R + (b.R - a.R) * t),
                (int)(a.G + (b.G - a.G) * t),
                (int)(a.B + (b.B - a.B) * t));
        }

        private static ThemeSpec FadedSurface(ThemeSpec theme, float alpha)
        {
            if (alpha >= 0.999f) return theme;
            var bg = new ThemeSpec
            {
                Name = theme.Name,
                Fill = theme.Fill,
                Edge = theme.Fill,
                Accent = theme.Fill,
                TextPrimary = theme.Fill,
                TextMuted = theme.Fill,
                TextFaint = theme.Fill,
                DefaultBar = theme.DefaultBar,
                IsGlass = theme.IsGlass,
                IsLight = theme.IsLight
            };
            return ThemeSpec.Lerp(bg, theme, alpha);
        }

        private static ThemeSpec SettingsSurfaceTheme(ThemeSpec theme)
        {
            if (!theme.IsGlass) return theme;
            return new ThemeSpec
            {
                Name = theme.Name,
                Fill = Color.FromArgb(242, theme.Fill.R, theme.Fill.G, theme.Fill.B),
                Edge = theme.Edge,
                Accent = theme.Accent,
                TextPrimary = theme.TextPrimary,
                TextMuted = theme.TextMuted,
                TextFaint = theme.TextFaint,
                DefaultBar = theme.DefaultBar,
                IsGlass = theme.IsGlass,
                IsLight = theme.IsLight
            };
        }

        // --------------------------------------------------------------------
        // Frame
        // --------------------------------------------------------------------
        private void RenderFrame()
        {
            lock (_state.SyncRoot)
            {
                if (!_renderer.BeginLayeredFrame(Width, Height, _uiScale)) return;
                _renderer.ClearHitRegions();

                float LW = LogicalWidth;
                float LH = LogicalHeight;
                var s = _state.Settings;
                ThemeSpec islandTheme = _state.CurrentTheme;
                ThemeSpec theme = SettingsSurfaceTheme(islandTheme);

                Color cardBg = theme.IsLight ? Color.FromArgb(14, 12, 12, 14) : Color.FromArgb(17, 255, 255, 255);
                Color cardBg2 = theme.IsLight ? Color.FromArgb(9, 12, 12, 14) : Color.FromArgb(10, 255, 255, 255);
                Color hairline = theme.IsLight ? Color.FromArgb(26, 12, 12, 14) : Color.FromArgb(24, 255, 255, 255);

                _scrollShown = Math.Clamp(_scrollShown, 0.0f, Math.Max(0.0f, _maxScroll));

                // Window frame adopting the active global theme (Pure black, Pure white, Candy glass tint, Rosé/Lavender/Peach/Sakura, etc.)
                var frame = new RectangleF(0.5f, 0.5f, LW - 1.0f, LH - 1.0f);
                Color winFill = s.Theme switch
                {
                    SurfaceTheme.PureBlack => Color.FromArgb(255, 0, 0, 0),
                    SurfaceTheme.PureWhite => Color.FromArgb(255, 246, 246, 244),
                    SurfaceTheme.Graphite => Color.FromArgb(255, 24, 24, 26),
                    SurfaceTheme.CandyGlass => Color.FromArgb(255, 28, 13, 25),
                    SurfaceTheme.Rose => Color.FromArgb(255, 28, 15, 20),
                    SurfaceTheme.Lavender => Color.FromArgb(255, 20, 17, 30),
                    SurfaceTheme.Peach => Color.FromArgb(255, 30, 19, 14),
                    SurfaceTheme.Sakura => Color.FromArgb(255, 31, 16, 23),
                    _ => Color.FromArgb(255, 11, 11, 12)
                };
                Color railDivider = theme.IsLight ? Color.FromArgb(255, 224, 224, 226) : Color.FromArgb(32, 255, 255, 255);
                Color outerEdge = s.Theme == SurfaceTheme.CandyGlass
                    ? Color.FromArgb(145, 255, 158, 207)
                    : (theme.IsLight ? Color.FromArgb(255, 210, 210, 214) : Color.FromArgb(255, 34, 34, 38));
                bool animatingWindow = _swallowing || _windowReveal < 0.99f || _dragModulePid.HasValue;
                // The glass belongs on the very first frame. Waiting for the reveal
                // animation to end is what made it appear late, on its own.
                bool useBlurBg = s.Theme == SurfaceTheme.LiquidGlass || s.Theme == SurfaceTheme.CandyGlass || s.Theme == SurfaceTheme.Acrylic;
                bool activelyScrolling = MathF.Abs(_scrollShown - _scrollTarget) > 0.4f || _draggingTitlebar || _draggingWheel || _draggingValBar || animatingWindow;
                float effectiveBlur = MathF.Max(16.0f, s.GlassBlurRadius);
                long bgNow = Environment.TickCount64;
                bool bgCacheValid = _bgCacheBitmap != null &&
                                    _bgCacheBitmap.Width == Width &&
                                    _bgCacheBitmap.Height == Height &&
                                    (_bgCacheBounds == Bounds) &&
                                    _bgCacheTheme == s.Theme &&
                                    MathF.Abs(_bgCacheBlur - effectiveBlur) < 0.25f &&
                                    MathF.Abs(_bgCacheScale - _uiScale) < 0.001f &&
                                    (!useBlurBg || activelyScrolling || (bgNow - _bgCacheMs < 1800));

                bool glassThisFrame = false;
                if (bgCacheValid)
                {
                    glassThisFrame = true;
                    var prevState = _renderer.G.Save();
                    _renderer.G.ResetTransform();
                    _renderer.G.CompositingMode = CompositingMode.SourceCopy;
                    _renderer.G.DrawImage(_bgCacheBitmap,
                        new Rectangle(0, 0, Width, Height),
                        new Rectangle(0, 0, _bgCacheBitmap.Width, _bgCacheBitmap.Height),
                        GraphicsUnit.Pixel);
                    _renderer.G.Restore(prevState);
                }
                else
                {
                    bool drewSettingsBlur = false;
                    if (useBlurBg)
                    {
                        using var gp = CreateRoundedPath(frame, 12);
                        var blurClipState = _renderer.G.Save();
                        _renderer.G.SetClip(gp, CombineMode.Replace);
                        Color blurTint = s.Theme == SurfaceTheme.CandyGlass
                            ? Color.FromArgb(165, 36, 12, 32)
                            : (s.Theme == SurfaceTheme.Acrylic ? Color.FromArgb(185, 16, 16, 20) : Color.FromArgb(178, 12, 12, 15));
                        drewSettingsBlur = _renderer.RenderBlurBackdrop(
                            Bounds, 0, 0, LW, LH,
                            effectiveBlur, blurTint);
                        glassThisFrame = drewSettingsBlur;
                        if (PerfMeasuring) PerfFrameTop = Bounds.Top;
                        _renderer.G.Restore(blurClipState);
                    }
                    if (!drewSettingsBlur)
                    {
                        _renderer.FillRoundedRect(frame, 12, winFill);
                        if (s.Theme == SurfaceTheme.CandyGlass)
                        {
                            using var candyGlow = new LinearGradientBrush(frame,
                                Color.FromArgb(46, 225, 85, 165), Color.FromArgb(16, 120, 45, 155), LinearGradientMode.ForwardDiagonal);
                            using var gp = CreateRoundedPath(frame, 12);
                            _renderer.G.FillPath(candyGlow, gp);
                        }
                    }
                    if (drewSettingsBlur)
                    {
                        _renderer.DrawRoundedRect(
                            new RectangleF(frame.X + 1, frame.Y + 1, frame.Width - 2, frame.Height - 2), 11,
                            Color.FromArgb(24, 255, 255, 255), 1.0f);
                    }
                    _renderer.DrawRoundedRect(frame, 12, outerEdge, 1.0f);

                    // A drag changes the bounds every move, so the cache can never be
                    // reused there; copying 3 MB of pixels each move only costs time.
                    if (!_swallowing && !_draggingTitlebar && Width > 4 && Height > 4)
                    {
                        if (_bgCacheBitmap == null || _bgCacheBitmap.Width != Width || _bgCacheBitmap.Height != Height)
                        {
                            _bgCacheBitmap?.Dispose();
                            _bgCacheBitmap = new Bitmap(Width, Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                        }
                        if (_renderer.CopySurfaceTo(_bgCacheBitmap))
                        {
                            _bgCacheBounds = Bounds;
                            _bgCacheTheme = s.Theme;
                            _bgCacheBlur = effectiveBlur;
                            _bgCacheScale = _uiScale;
                            _bgCacheMs = bgNow;
                        }
                    }
                }

                if (PerfMeasuring)
                {
                    ++PerfFramesWithGlass;
                    if (glassThisFrame && PerfFramesWithGlass == 1) PerfFirstFrameGlass = true;
                }

                // Top chrome bar: brand mark badge + bold OpenPixel + mono version + close X
                DrawTopBarBadge(new RectangleF(18, 12, 22, 22));
                _renderer.DrawTextStr("OpenPixel", new RectangleF(48, 10, 96, 26), 13.0f, true, Color.FromArgb(255, 245, 245, 247));
                _renderer.DrawTextStr(AppVersionString, new RectangleF(134, 12, 92, 24), 9.0f, false, Color.FromArgb(255, 120, 120, 126), mono: true);

                // Window buttons: maximize/restore sits beside close so the borderless window is still obvious to resize.
                var maxBtn = new RectangleF(LW - 68, 10, 26, 26);
                float maxHover = GetHover("btn-maximize", _renderer.IsHovered(maxBtn, _mouseX, _mouseY));
                if (maxHover > 0.01f)
                    _renderer.FillRoundedRect(maxBtn, 7, Color.FromArgb((int)(34 * maxHover), 255, 255, 255));
                DrawMaximizeGlyph(maxBtn, Mix(Color.FromArgb(255, 158, 158, 164), Color.White, maxHover), _maximized);
                _renderer.AddHitRegion("settings-maximize", maxBtn, ToggleMaximize);

                var closeBtn = new RectangleF(LW - 38, 10, 26, 26);
                float closeHover = GetHover("btn-close", _renderer.IsHovered(closeBtn, _mouseX, _mouseY));
                if (closeHover > 0.01f)
                    _renderer.FillRoundedRect(closeBtn, 7, Color.FromArgb((int)(34 * closeHover), 255, 255, 255));
                DrawCloseGlyph(closeBtn, Mix(Color.FromArgb(255, 158, 158, 164), Color.White, closeHover));
                _renderer.AddHitRegion("settings-close", closeBtn, DismissWithSwallow);

                // Rounded pill search field at the top of the left rail (clean standard caret, no pulsing cursor animation)
                RectangleF searchBox = SearchFieldRect;
                bool searchHover = _renderer.IsHovered(searchBox, _mouseX, _mouseY);
                bool hasQuery = !string.IsNullOrEmpty(_state.SettingsSearchQuery);
                _renderer.FillRoundedRect(searchBox, 16, _searchFocused
                    ? Color.FromArgb(255, 22, 22, 26)
                    : Color.FromArgb(255, 16, 16, 18));
                _renderer.DrawRoundedRect(searchBox, 16,
                    _searchFocused ? theme.Accent : (searchHover ? Color.FromArgb(255, 68, 68, 74) : Color.FromArgb(255, 42, 42, 46)),
                    _searchFocused ? 1.2f : 1.0f);
                _renderer.DrawLucideIcon("search", searchBox.X + 16, searchBox.Y + 16, 11.0f,
                    _searchFocused ? theme.TextPrimary : Color.FromArgb(255, 130, 130, 136), 1.4f);
                string dispSearch = hasQuery ? _state.SettingsSearchQuery : "Search settings";
                var searchTextRect = new RectangleF(searchBox.X + 30, searchBox.Y, searchBox.Width - 38, searchBox.Height);
                _renderer.DrawTextStr(dispSearch,
                    searchTextRect,
                    10.2f, false, hasQuery
                        ? Color.FromArgb(255, 240, 240, 242)
                        : Color.FromArgb(255, 130, 130, 136));
                if (_searchFocused)
                {
                    long sinceKey = Environment.TickCount64 - _lastSearchKeystrokeMs;
                    bool caretVisible = sinceKey < 450 || (((sinceKey - 450) / 530) % 2 == 0);
                    if (caretVisible)
                    {
                        float caretX = hasQuery
                            ? Math.Min(searchBox.Right - 9.0f, _renderer.MeasureTextEndX(_state.SettingsSearchQuery, searchTextRect, 10.2f, false, false) + 1.0f)
                            : searchBox.X + 30.5f;
                        _renderer.FillRoundedRect(
                            new RectangleF(caretX, searchBox.Y + 8.5f, 1.3f, 15.0f), 0.65f,
                            Color.FromArgb(235, theme.TextPrimary));
                    }
                }
                _renderer.AddHitRegion("settings-search-focus", searchBox, () =>
                {
                    _searchFocused = true;
                    _lastSearchKeystrokeMs = Environment.TickCount64;
                    _lastSearchPaintMs = 0;
                    if (!_animTimer.Enabled) _animTimer.Start();
                    RequestRender();
                });
                if (hasQuery)
                {
                    var clrRect = new RectangleF(searchBox.Right - 24, searchBox.Y + 4, 20, 24);
                    bool clrHov = _renderer.IsHovered(clrRect, _mouseX, _mouseY);
                    _renderer.DrawTextStr("\u2715", clrRect, 8.8f, true, clrHov ? theme.TextPrimary : Color.FromArgb(255, 145, 145, 152), hAlign: StringAlignment.Center);
                    _renderer.AddHitRegion("settings-search-clear", clrRect, () =>
                    {
                        _state.SettingsSearchQuery = "";
                        _searchFocused = false;
                        _scrollTarget = 0.0f;
                        _scrollShown = 0.0f;
                        RequestRender();
                    });
                }

                // Filter the rail live across tab names AND setting keywords
                _visibleCats.Clear();
                string query = (_state.SettingsSearchQuery ?? "").Trim();
                foreach (var entry in Categories)
                {
                    if (query.Length == 0 ||
                        entry.Label.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                        SearchKeywordsFor(entry.Cat).IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        _visibleCats.Add(entry);
                    }
                }

                float navTop = 94.0f;
                float navStep = Math.Clamp((LH - navTop - 56.0f) / Math.Max(1, _visibleCats.Count), 22.0f, 32.0f);
                float navH = navStep - 3.0f;

                // Slide the highlight pill to the active row
                int activeIndex = _visibleCats.FindIndex(c => c.Cat == _state.ActiveSettingsCat);
                if (activeIndex >= 0) _navTargetY = navTop + activeIndex * navStep;
                if (_navY <= 0.0f && activeIndex >= 0) _navY = _navTargetY;

                if (activeIndex >= 0)
                {
                    var pill = new RectangleF(12, _navY, RailWidth - 24, navH);
                    Color activePillFill = theme.IsLight ? Color.FromArgb(22, 12, 12, 14) : Color.FromArgb(26, 255, 255, 255);
                    _renderer.FillRoundedRect(pill, 8, activePillFill);
                    // Small 4x4 square dot on the right edge of the active item (themed accent on soft/candy themes)
                    Color dotCol = s.Theme == SurfaceTheme.CandyGlass ? Color.FromArgb(255, 255, 128, 184) : theme.TextPrimary;
                    using var dotBrush = new SolidBrush(dotCol);
                    _renderer.G.FillRectangle(dotBrush, pill.Right - 14.0f, pill.Y + (navH - 4.0f) * 0.5f, 4.0f, 4.0f);
                }

                for (int i = 0; i < _visibleCats.Count; ++i)
                {
                    var (cat, label, icon) = _visibleCats[i];
                    float rowY = navTop + i * navStep;
                    var row = new RectangleF(12, rowY, RailWidth - 24, navH);
                    bool hov = _renderer.IsHovered(row, _mouseX, _mouseY);
                    float hoverT = GetHover($"cat-{cat}", hov && cat != _state.ActiveSettingsCat);
                    if (hoverT > 0.01f) _renderer.FillRoundedRect(row, 8, Color.FromArgb((int)(16 * hoverT), 255, 255, 255));

                    bool active = cat == _state.ActiveSettingsCat;
                    float lift = active ? 0.0f : hoverT;
                    Color rowText = active
                        ? Color.FromArgb(255, 245, 245, 247)
                        : Mix(Color.FromArgb(255, 168, 168, 174), Color.FromArgb(255, 240, 240, 242), lift);
                    DrawSidebarIcon(icon, row.X + 18, row.Y + navH * 0.5f, 12.5f, rowText);
                    _renderer.DrawTextStr(label, new RectangleF(row.X + 36, row.Y, row.Width - 52, navH), 11.0f, active, rowText);

                    var capCat = cat;
                    bool catActive = active;
                    _renderer.AddHitRegion($"cat-{i}", row, () =>
                    {
                        _langDropdownOpen = false;
                        _versionDropdownOpen = false;
                        if (_state.ActiveSettingsCat == capCat) return;
                        _state.ActiveSettingsCat = capCat;
                        _scrollTarget = 0.0f;
                        _scrollShown = 0.0f;
                        _contentFade = _state.Settings.ReduceMotion ? 1.0f : 0.0f;
                        _lastAnimMs = Environment.TickCount64;
                        _animTimer.Start();
                        RenderNow();
                    }, accessibleName: label, accessibleRole: AccessibleRole.PageTab, toggleState: catActive);
                }

                if (_visibleCats.Count == 0)
                {
                    _renderer.DrawTextStr("No matches", new RectangleF(20, navTop, RailWidth - 32, 24), 10.5f, false, Color.FromArgb(255, 120, 120, 126));
                }

                // Bottom-left Discord "Join" pill button (cleanly spaced below About)
                {
                    float pillW = 92.0f;
                    float pillH = 26.0f;
                    var joinPill = new RectangleF((RailWidth - pillW) * 0.5f, LH - pillH - 10.0f, pillW, pillH);
                    float jHov = GetHover("set-join-discord", _renderer.IsHovered(joinPill, _mouseX, _mouseY));
                    Color dcBg = Color.FromArgb(Math.Clamp((int)(225 + 30 * jHov), 0, 255), 88, 101, 242);
                    _renderer.FillRoundedRect(joinPill, pillH * 0.5f, dcBg);
                    _renderer.DrawRoundedRect(joinPill, pillH * 0.5f, Color.FromArgb(Math.Clamp((int)(70 + 80 * jHov), 0, 255), 255, 255, 255), 1.0f);
                    _renderer.DrawLucideIcon("discord", joinPill.X + 24.0f, joinPill.Y + pillH * 0.5f, 13.5f, Color.White, 1.6f);
                    _renderer.DrawTextStr("Join", new RectangleF(joinPill.X + 35.0f, joinPill.Y, pillW - 44.0f, pillH),
                        10.6f, true, Color.White, hAlign: StringAlignment.Center);
                    _renderer.AddHitRegion("set-join-discord", joinPill, () =>
                    {
                        long nowMs = Environment.TickCount64;
                        if (nowMs - _lastDiscordJoinMs < 1200) return;
                        _lastDiscordJoinMs = nowMs;
                        _draggingTitlebar = false;
                        _draggingWheel = false;
                        _draggingValBar = false;
                        _renderer.ClearActiveDrag();
                        if (Capture) Capture = false;
                        // Offload ShellExecuteEx off the WinForms STA UI thread so opening the
                        // browser/Discord never blocks, re-enters message loops, or freezes Settings.
                        System.Threading.Tasks.Task.Run(() =>
                        {
                            try
                            {
                                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://discord.gg/wtTcA6WaaK")
                                {
                                    UseShellExecute = true
                                });
                            }
                            catch { }
                        });
                    });
                }

                // Subtle vertical border between left rail and content
                _renderer.DrawLine(RailWidth, TopBarHeight + 2, RailWidth, LH - 2, railDivider, 1.0f);

                // ---- Content -------------------------------------------------
                float paneX = ContentLeft;
                float paneW = LW - paneX - 32.0f;
                if (paneW < 120.0f) paneW = 120.0f;

                var contentTheme = FadedSurface(theme, _contentFade);
                float fadeOffset = (1.0f - _contentFade) * 6.0f;

                bool searchActive = !string.IsNullOrWhiteSpace(query);
                bool appearancePage = !searchActive && _state.ActiveSettingsCat == SettingsCategory.Appearance;
                if (appearancePage)
                    RenderAppearancePreview(paneX, Math.Max(160.0f, paneW - 48.0f), 54.0f, islandTheme, s);

                var (_, titleLabel, _) = Array.Find(Categories, c => c.Cat == _state.ActiveSettingsCat);
                float titleTop = appearancePage ? 206.0f : 54.0f;
                float viewTop = appearancePage ? 272.0f : ViewTop;
                _renderer.DrawTextStr(searchActive ? "SEARCH RESULTS" : "SETTINGS", new RectangleF(paneX, titleTop - fadeOffset, 240, 14), 8.2f, false, Color.FromArgb(255, 116, 116, 122), mono: true);
                _renderer.DrawTextStr(searchActive ? $"\"{query}\"" : (titleLabel ?? "Settings"), new RectangleF(paneX, titleTop + 16 - fadeOffset, 420, 36), 22.0f, true, Color.FromArgb(255, 245, 245, 247));

                float viewBottom = LH - ViewBottomPad;
                float viewH = Math.Max(40.0f, viewBottom - viewTop);

                var clipState = _renderer.G.Save();
                _renderer.G.SetClip(new RectangleF(paneX - 8, viewTop, paneW + 26, viewH), CombineMode.Intersect);

                float py = viewTop - _scrollShown + fadeOffset;
                _viewTop = viewTop;
                _viewBottom = viewBottom;
                _langAnchorRect = RectangleF.Empty;
                _wheelRect = RectangleF.Empty;
                _valBarRect = RectangleF.Empty;

                if (searchActive)
                {
                    string[] terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    int matchCount = 0;
                    foreach (var item in SearchCatalog)
                    {
                        bool allMatch = true;
                        string catLbl = CategoryLabelFor(item.Cat);
                        foreach (string t in terms)
                        {
                            if (item.Title.IndexOf(t, StringComparison.OrdinalIgnoreCase) < 0 &&
                                item.Description.IndexOf(t, StringComparison.OrdinalIgnoreCase) < 0 &&
                                item.Keywords.IndexOf(t, StringComparison.OrdinalIgnoreCase) < 0 &&
                                catLbl.IndexOf(t, StringComparison.OrdinalIgnoreCase) < 0)
                            {
                                allMatch = false;
                                break;
                            }
                        }
                        if (!allMatch) continue;
                        matchCount++;
                        float rowH = 62.0f;
                        var rowRect = new RectangleF(paneX, py, paneW, rowH);
                        bool hov = _renderer.IsHovered(rowRect, _mouseX, _mouseY);
                        _renderer.FillRoundedRect(rowRect, 12.0f, hov ? Color.FromArgb(255, 28, 28, 34) : cardBg);
                        _renderer.DrawRoundedRect(rowRect, 12.0f, hov ? theme.Accent : hairline, 1.0f);

                        var badgeRect = new RectangleF(rowRect.Right - 118, py + 18, 104, 24);
                        _renderer.FillRoundedRect(badgeRect, 12.0f, Color.FromArgb(32, theme.Accent.R, theme.Accent.G, theme.Accent.B));
                        _renderer.DrawTextStr(catLbl, badgeRect, 8.6f, true, theme.Accent, hAlign: StringAlignment.Center);

                        _renderer.DrawTextStr(item.Title, new RectangleF(paneX + 14, py + 11, paneW - 144, 20), 11.2f, true, contentTheme.TextPrimary);
                        _renderer.DrawTextStr(item.Description, new RectangleF(paneX + 14, py + 32, paneW - 144, 20), 9.4f, false, contentTheme.TextMuted);

                        if (ControlVisible(rowRect))
                        {
                            SettingsCategory destCat = item.Cat;
                            _renderer.AddHitRegion($"sres-{matchCount}", rowRect, () =>
                            {
                                _state.SettingsSearchQuery = "";
                                _searchFocused = false;
                                _state.ActiveSettingsCat = destCat;
                                _scrollTarget = 0.0f;
                                _scrollShown = 0.0f;
                                _contentFade = 0.0f;
                                if (!_animTimer.Enabled) _animTimer.Start();
                                RequestRender();
                            });
                        }
                        py += rowH + 8.0f;
                    }
                    if (matchCount == 0)
                    {
                        _renderer.DrawTextStr("No settings matched your search. Try \"video\", \"clock\", \"blur\", \"taskbar\", \"ios\", or \"shortcuts\".",
                            new RectangleF(paneX, py + 8, paneW, 44), 10.2f, false, contentTheme.TextMuted, noWrap: false);
                        py += 56.0f;
                    }
                }
                else
                switch (_state.ActiveSettingsCat)
                {
                    case SettingsCategory.Appearance:
                    {
                        Section("APPEARANCE", paneX, ref py, contentTheme);
                        // The card has to measure every row it actually draws.
                        float surfaceH = CardHeight(
                            SegH, SliderH, SliderH, SliderH, SliderH, SliderH, SliderH, SegH, HairH,   // shape, sizes, idle length, idle width, font, top icon size, motion
                            22.0f, 46.0f, 82.0f,                           // Surface title, copy, theme pills
                            SliderH, SliderH, SegH,                        // glass blur, glass clarity, accent palette
                            24.0f, 38.0f, 78.0f,                           // Font title, copy, font pills
                            SegH, HairH, SliderH);                         // card background, corners
                        Card(py, surfaceH, paneX, paneW, cardBg, hairline);
                        float cy = py + 14.0f;
                        Segmented("Shape", "Floating island or notch joined to the screen edge", paneX + 16, ref cy, paneW - 32,
                            new[] { "Island", "Notch" }, (int)s.Shape, "shape", contentTheme, idx =>
                            {
                                s.Shape = (IslandShape)idx;
                                _state.NotchSpring.SetTarget(s.Shape == IslandShape.Notch ? 100.0f : 0.0f, s.ReduceMotion);
                                NotifyChanged();
                            });
                        Slider("Size", $"{(int)s.PillSizePercent}%", paneX + 16, ref cy, paneW - 32,
                            (s.PillSizePercent - 70.0f) / 70.0f, "pillsize", contentTheme,
                            n => { s.PillSizePercent = Math.Clamp(70.0f + n * 70.0f, 70.0f, 140.0f); _state.SnapNextGeometryFrame = true; NotifyChanged(); });
                        Slider("Open size", $"{(int)s.OpenSizePercent}%", paneX + 16, ref cy, paneW - 32,
                            (s.OpenSizePercent - 70.0f) / 80.0f, "opensize", contentTheme,
                            n => { s.OpenSizePercent = Math.Clamp(70.0f + n * 80.0f, 70.0f, 150.0f); _state.SnapNextGeometryFrame = true; NotifyChanged(); });
                        string idleLenLabel = s.IdleNotchLengthPercent <= 0.5f ? "Hidden" : $"{(int)Math.Round(s.IdleNotchLengthPercent)}%";
                        Slider("Idle length", idleLenLabel, paneX + 16, ref cy, paneW - 32,
                            Math.Clamp(s.IdleNotchLengthPercent / 150.0f, 0.0f, 1.0f), "idlelen", contentTheme,
                            n => { float v = n * 150.0f; s.IdleNotchLengthPercent = v < 4.0f ? 0.0f : Math.Clamp(v, 0.0f, 150.0f); _state.SnapNextGeometryFrame = true; NotifyChanged(); });
                        string idleWidthLabel = s.IdleNotchWidthPercent <= 0.5f ? "Hidden" : $"{(int)Math.Round(s.IdleNotchWidthPercent)}%";
                        Slider("Idle width", idleWidthLabel, paneX + 16, ref cy, paneW - 32,
                            Math.Clamp(s.IdleNotchWidthPercent / 250.0f, 0.0f, 1.0f), "idlewidth", contentTheme,
                            n => { float v = n * 250.0f; s.IdleNotchWidthPercent = v < 4.0f ? 0.0f : Math.Clamp(v, 0.0f, 250.0f); _state.SnapNextGeometryFrame = true; NotifyChanged(); });
                        Slider("Font size", $"{(int)Math.Round(s.TextScale * 100.0f)}%", paneX + 16, ref cy, paneW - 32,
                            (s.TextScale - 0.80f) / 0.60f, "textsize", contentTheme,
                            n => { s.TextScale = Math.Clamp(0.80f + n * 0.60f, 0.80f, 1.40f); NotifyChanged(); });
                        Slider("Top icon size", $"{(int)Math.Round(s.TabIconSizePercent)}%", paneX + 16, ref cy, paneW - 32,
                            (s.TabIconSizePercent - 70.0f) / 90.0f, "tabiconsize", contentTheme,
                            n => { s.TabIconSizePercent = Math.Clamp(70.0f + n * 90.0f, 70.0f, 160.0f); NotifyChanged(); });
                        int motionIndex = s.MotionSpeed switch
                        {
                            MotionSpeed.Quick => 0,
                            MotionSpeed.Normal => 1,
                            _ => 2
                        };
                        Segmented("Motion", "Fluid, balanced or lower-power movement", paneX + 16, ref cy, paneW - 32,
                            new[] { "Fluid", "Balanced", "Battery saver" }, motionIndex, "motionfeel", contentTheme,
                            idx =>
                            {
                                s.MotionSpeed = idx switch
                                {
                                    0 => MotionSpeed.Quick,
                                    1 => MotionSpeed.Normal,
                                    _ => MotionSpeed.Calm
                                };
                                NotifyChanged();
                            });
                        Hairline(paneX + 16, cy, paneW - 32, hairline, contentTheme); cy += HairH;

                        // Exact 11 Surface Theme pills in 2 rows matching image_8
                        _renderer.DrawTextStr("Surface", new RectangleF(paneX + 16, cy, paneW - 32, 20), 11.4f, true, contentTheme.TextPrimary);
                        cy += 22.0f;
                        _renderer.DrawTextStr(
                            "Glass bends and softly blurs what's behind the island; Graphite is a lighter black; Acrylic lets the desktop show through; Pure black is true OLED black. Ros\u00E9, Lavender, Peach, Sakura and Candy glass are soft themes.",
                            new RectangleF(paneX + 16, cy, paneW - 32, 42), 9.4f, false, contentTheme.TextMuted, noWrap: false);
                        cy += 46.0f;

                        (string Label, SurfaceTheme Theme)[] row1Themes =
                        {
                            ("Black", SurfaceTheme.Black),
                            ("Pure black", SurfaceTheme.PureBlack),
                            ("Pure white", SurfaceTheme.PureWhite),
                            ("Graphite", SurfaceTheme.Graphite),
                            ("Glass", SurfaceTheme.LiquidGlass),
                            ("Acrylic", SurfaceTheme.Acrylic)
                        };
                        (string Label, SurfaceTheme Theme)[] row2Themes =
                        {
                            ("Ros\u00E9", SurfaceTheme.Rose),
                            ("Lavender", SurfaceTheme.Lavender),
                            ("Peach", SurfaceTheme.Peach),
                            ("Sakura", SurfaceTheme.Sakura),
                            ("Candy glass", SurfaceTheme.CandyGlass)
                        };

                        var themeBox = new RectangleF(paneX + 16, cy, paneW - 32, 72.0f);
                        _renderer.FillRoundedRect(themeBox, 12, Color.FromArgb(20, 255, 255, 255));
                        _renderer.DrawRoundedRect(themeBox, 12, hairline, 1.0f);
                        DrawThemePillRow(row1Themes, themeBox.X + 6, themeBox.Y + 6, themeBox.Width - 12, s.Theme, contentTheme, chosen =>
                        {
                            _state.QueueTheme(chosen);
                            _state.CommitPendingParametersOnRenderTick();
                            AuxiliaryWindows.UpdateBottomTaskbar(_state);
                            NotifyChanged();
                        });
                        DrawThemePillRow(row2Themes, themeBox.X + 6, themeBox.Y + 38, themeBox.Width - 12, s.Theme, contentTheme, chosen =>
                        {
                            _state.QueueTheme(chosen);
                            _state.CommitPendingParametersOnRenderTick();
                            AuxiliaryWindows.UpdateBottomTaskbar(_state);
                            NotifyChanged();
                        });
                        cy += 82.0f;

                        // Glass blur slider (0%-100%, default 50%)
                        int blurPct = Math.Clamp((int)MathF.Round((s.GlassBlurRadius / 40.0f) * 100.0f), 0, 100);
                        Slider("Glass blur", $"{blurPct}%", paneX + 16, ref cy, paneW - 32, blurPct / 100.0f, "blur", contentTheme, n =>
                        {
                            _state.QueueBlurRadius(n * 40.0f);
                            _state.CommitPendingParametersOnRenderTick();
                            AuxiliaryWindows.UpdateBottomTaskbar(_state);
                            NotifyChanged();
                        });

                        // Glass clarity: soft glass on the left, clear glass on the right.
                        Slider("Glass clarity", $"{Math.Clamp(s.GlassClarity, 0, 100)}%", paneX + 16, ref cy, paneW - 32, Math.Clamp(s.GlassClarity, 0, 100) / 100.0f, "clarity", contentTheme, n =>
                        {
                            s.GlassClarity = Math.Clamp((int)MathF.Round(n * 100.0f), 0, 100);
                            OpenPixel.Rendering.SkiaLiquidGlass.GlassClarity = s.GlassClarity;
                            OpenPixel.Rendering.SkiaLiquidGlass.InvalidateBackdrop();
                            NotifyChanged();
                        });

                        // Accent color picker
                        AccentPalette(paneX + 16, ref cy, paneW - 32, contentTheme, s.AccentColorArgb, argb =>
                        {
                            s.AccentColorArgb = argb;
                            AuxiliaryWindows.UpdateBottomTaskbar(_state);
                            NotifyChanged();
                        });

                        // Font selector (6 fonts: Geist default, Inter, Roboto, Noto Sans, Manrope, Nunito)
                        _renderer.DrawTextStr("Font", new RectangleF(paneX + 16, cy + 4, paneW - 32, 20), 11.4f, true, contentTheme.TextPrimary);
                        cy += 24.0f;
                        _renderer.DrawTextStr(
                            "The letters the island, the taskbar and this window write in. Every one writes all of OpenPixel's languages; numbers keep their own even-width font.",
                            new RectangleF(paneX + 16, cy, paneW - 32, 34), 9.4f, false, contentTheme.TextMuted, noWrap: false);
                        cy += 38.0f;
                        var fontBox = new RectangleF(paneX + 16, cy, Math.Min(paneW - 32, 360.0f), 68.0f);
                        _renderer.FillRoundedRect(fontBox, 12, Color.FromArgb(20, 255, 255, 255));
                        _renderer.DrawRoundedRect(fontBox, 12, hairline, 1.0f);
                        DrawFontPillRow(new[] { (0, "Geist"), (1, "Inter"), (2, "Roboto"), (3, "Noto Sans") },
                            fontBox.X + 6, fontBox.Y + 6, s.FontIndex, contentTheme, idx =>
                            {
                                s.FontIndex = idx;
                                UiFonts.EnsureFontAvailable(idx, () =>
                                {
                                    try { if (!IsDisposed && IsHandleCreated) BeginInvoke(new Action(() => { RenderNow(); _onSettingsChanged?.Invoke(); })); } catch { }
                                });
                                AuxiliaryWindows.UpdateBottomTaskbar(_state);
                                NotifyChanged();
                            });
                        DrawFontPillRow(new[] { (4, "Manrope"), (5, "Nunito") },
                            fontBox.X + 6, fontBox.Y + 36, s.FontIndex, contentTheme, idx =>
                            {
                                s.FontIndex = idx;
                                UiFonts.EnsureFontAvailable(idx, () =>
                                {
                                    try { if (!IsDisposed && IsHandleCreated) BeginInvoke(new Action(() => { RenderNow(); _onSettingsChanged?.Invoke(); })); } catch { }
                                });
                                AuxiliaryWindows.UpdateBottomTaskbar(_state);
                                NotifyChanged();
                            });
                        cy += 78.0f;

                        Segmented("Card background", "Use album colors or a plain surface", paneX + 16, ref cy, paneW - 32,
                            new[] { "Album art", "Plain" }, (int)s.CardBackground, "cardbackground", contentTheme,
                            idx => { s.CardBackground = (CardBackgroundMode)idx; NotifyChanged(); });
                        Hairline(paneX + 16, cy, paneW - 32, hairline, contentTheme); cy += HairH;
                        Slider("Corners", $"{(int)(s.CornerRadiusScale * 100)}%", paneX + 16, ref cy, paneW - 32, (s.CornerRadiusScale - 0.15f) / 0.85f, "corners", contentTheme, n =>
                        {
                            _state.QueueCornerRadiusScale(0.15f + n * 0.85f);
                            _state.CommitPendingParametersOnRenderTick();
                            NotifyChanged();
                        });
                        py += surfaceH + 20.0f;

                        ToggleCard("Sync UI colors to playing audio", "Tints buttons, accents, and sub-colors to match your current song", paneX, ref py, paneW,
                            s.SyncThemeToAudioColor, "syncaudiocol", cardBg, hairline, contentTheme,
                            () => { s.SyncThemeToAudioColor = !s.SyncThemeToAudioColor; NotifyChanged(); });

                        Section("MUSIC VISUALS", paneX, ref py, contentTheme);
                        float visualsH = CardHeight(SegH, SegH);
                        Card(py, visualsH, paneX, paneW, cardBg, hairline);
                        cy = py + 14.0f;
                        Segmented("Progress bar", "Scrub bar animation", paneX + 16, ref cy, paneW - 32,
                            new[] { "Wave", "Pixels", "Comet", "Shape", "Simple", "Hearts" }, (int)s.ProgressBar, "bar", contentTheme,
                            idx => { s.ProgressBar = (OpenPixel.Core.ProgressBarStyle)idx; NotifyChanged(); });
                        Segmented("Visualizer", "Closed pill equaliser style", paneX + 16, ref cy, paneW - 32,
                            new[] { "Pixels", "Bars" }, (int)s.Visualizer, "viz", contentTheme,
                            idx => { s.Visualizer = (VisualizerStyle)idx; NotifyChanged(); });
                        py += visualsH + 20.0f;
                        break;
                    }

                    case SettingsCategory.Island:
                    {
                        Section("BEHAVIOR", paneX, ref py, contentTheme);
                        ToggleCard("Auto-hide notch", "Stays in normal pill mode on your desktop and collapses to the slim idle line over maximized/fullscreen apps.", paneX, ref py, paneW,
                            s.NotchAutoHide, "notch_autohide", cardBg, hairline, contentTheme, () =>
                            {
                                s.NotchAutoHide = !s.NotchAutoHide;
                                s.SlimStripUnderMaximized = s.NotchAutoHide;
                                NotifyChanged();
                            });
                        ToggleCard("Reopen onto last-viewed tab", "On restores the tab you were last viewing; off always opens onto Music.", paneX, ref py, paneW,
                            s.ReopenOnLastTab, "lasttab", cardBg, hairline, contentTheme, () =>
                            {
                                s.ReopenOnLastTab = !s.ReopenOnLastTab;
                                NotifyChanged();
                            });

                        Section("PLACEMENT & IDLE DISPLAY", paneX, ref py, contentTheme);
                        float placementH = CardHeight(SegH, SegH, ToggleRowH, SliderH, SliderH, ToggleRowH, ToggleRowH, ToggleRowH);
                        Card(py, placementH, paneX, paneW, cardBg, hairline);
                        float cy = py + 14.0f;
                        Segmented("Edge", "Top centre or a side edge", paneX + 16, ref cy, paneW - 32,
                            new[] { "Top centre", "Left edge", "Right edge" }, (int)s.Edge, "edge", contentTheme,
                            idx => { s.Edge = (EdgePlacement)idx; NotifyChanged(); });
                        Screen[] allDisplays = Screen.AllScreens;
                        int dispCount = Math.Max(1, allDisplays.Length);
                        string[] dispLabels = new string[dispCount];
                        for (int di = 0; di < dispCount; ++di) dispLabels[di] = di == 0 ? "Primary" : $"Display {di + 1}";
                        Segmented("Monitor", string.Format(Localization.T("Display that hosts the island ({0} detected)"), dispCount), paneX + 16, ref cy, paneW - 32,
                            dispLabels, Math.Clamp(s.MonitorIndex, 0, dispCount - 1), "monitor", contentTheme,
                            idx => { s.MonitorIndex = idx; NotifyChanged(); });
                        ToggleRow("Follow cursor across monitors", "Automatically moves the notch to whichever display your mouse is on", paneX + 16, ref cy, paneW - 32,
                            s.FollowActiveMonitor, "followmon", contentTheme, () => { s.FollowActiveMonitor = !s.FollowActiveMonitor; NotifyChanged(); });
                        Slider("Hover open delay", $"{s.HoverOpenDelaySec:F2}s", paneX + 16, ref cy, paneW - 32,
                            s.HoverOpenDelaySec / 1.5f, "hoverdelay", contentTheme,
                            n => { s.HoverOpenDelaySec = Math.Clamp(MathF.Round(n * 15.0f) / 10.0f, 0.0f, 1.5f); NotifyChanged(); });
                        Slider("Tab scroll speed", $"{s.TabScrollSpeed:F2}x", paneX + 16, ref cy, paneW - 32,
                            Math.Clamp((s.TabScrollSpeed - 0.25f) / 1.75f, 0.0f, 1.0f), "tabscrollspeed", contentTheme,
                            n => { s.TabScrollSpeed = Math.Clamp(MathF.Round((0.25f + n * 1.75f) * 20.0f) / 20.0f, 0.25f, 2.0f); NotifyChanged(); });
                        ToggleRow("Show clock when idle", "Display the live time in the resting notch", paneX + 16, ref cy, paneW - 32,
                            s.ShowIdleClock, "idleclock", contentTheme,
                            () => { s.ShowIdleClock = !s.ShowIdleClock; NotifyChanged(); });
                        ToggleRow("Show song title in the closed island", "Track name between cover and bars", paneX + 16, ref cy, paneW - 32,
                            s.ShowSongTitleInClosedPill, "songtitle", contentTheme,
                            () => { s.ShowSongTitleInClosedPill = !s.ShowSongTitleInClosedPill; NotifyChanged(); });
                        ToggleRow("Show live lyrics on resting notch", "Always-On required · rises up smoothly with synced Spotify lyrics", paneX + 16, ref cy, paneW - 32,
                            s.ShowLyricsOnRestingNotch, "restinglyrics", contentTheme,
                            () =>
                            {
                                s.ShowLyricsOnRestingNotch = !s.ShowLyricsOnRestingNotch;
                                if (s.ShowLyricsOnRestingNotch)
                                {
                                    // Always-On resting notch must be enabled for live resting lyrics
                                    s.NotchAutoHide = false;
                                }
                                NotifyChanged();
                            });
                        py += placementH + 20.0f;

                        Section("SCREENSHOT & PRIVACY", paneX, ref py, contentTheme);
                        ToggleCard("Lock notch open (Screenshot mode · Ctrl+Alt+L)", "Keeps the notch open without going to idling until turned off. Everything stays visible in screenshots, OBS, and Discord with Liquid Glass active.", paneX, ref py, paneW,
                            s.ScreenshotModeBypass, "shotbypass", cardBg, hairline, contentTheme, () =>
                            {
                                s.ScreenshotModeBypass = !s.ScreenshotModeBypass;
                                WindowsSystemHooks.ApplyCaptureAffinityToOwnedWindows(_state);
                                NotifyChanged();
                            });
                        ToggleCard("Mockup music (green visualizer for screenshots)", "Shows Static Bloom with live animated visualizer & green glow, no audio", paneX, ref py, paneW,
                            s.DemoMusicMockup, "demomusic", cardBg, hairline, contentTheme, () =>
                            {
                                s.DemoMusicMockup = !s.DemoMusicMockup;
                                WindowsSystemHooks.ApplyDemoMusicMockup(_state);
                                NotifyChanged();
                            });
                        ToggleCard("Hide from screenshots and recordings", "Optional privacy mode: hides OpenPixel windows from screenshots, OBS, and screen shares when enabled (off by default).", paneX, ref py, paneW,
                            s.HideFromScreenshots, "hideshots", cardBg, hairline, contentTheme, () =>
                            {
                                s.HideFromScreenshots = !s.HideFromScreenshots;
                                WindowsSystemHooks.ApplyCaptureAffinityToOwnedWindows(_state);
                                NotifyChanged();
                            });

                        py += 8.0f;
                        Section("NOTCH MODULES (REORDER & TOGGLE)", paneX, ref py, contentTheme);
                        var modLookup = new Dictionary<PanelId, (string Name, string Sub)>
                        {
                            [PanelId.Music]         = ("Music",         "Now playing controls, album art & synced lyrics"),
                            [PanelId.Web]           = ("Web",           "Quick web search & shortcuts"),
                            [PanelId.Notifications] = ("Notifications", "Windows notifications & coding agent alerts"),
                            [PanelId.Chat]          = ("Chat",          "Live stream chat feed"),
                            [PanelId.Shelf]         = ("Shelf",         "Drag-and-drop file tray & recent captures"),
                            [PanelId.Clipboard]     = ("Clipboard",     "Clipboard history & pinned snippets"),
                            [PanelId.Widgets]       = ("Widgets",       "Clock, calendar, weather, timer & stats"),
                            [PanelId.Controls]      = ("Controls",      "Audio, brightness & system toggles"),
                            [PanelId.Launcher]      = ("Launcher",      "Pinned apps & quick launch grid"),
                            [PanelId.PhoneDeck]     = ("Phone Deck",    "QR pairing & phone companion"),
                            [PanelId.Calls]         = ("Mic",           "Microphone mute, level meter & calls"),
                            [PanelId.Memory]        = ("RAM Optimizer", "Live memory usage, per-app trim & deep RAM cleaner"),
                            [PanelId.Terminal]      = ("Terminal",      "Expanded inline command shell (off by default)"),
                            [PanelId.GitHub]        = ("GitHub",        "Full-year contribution graph & year switcher (off by default)"),
                            [PanelId.AiChat]        = ("AI Assistant",  "Direct local AI chat (off by default)"),
                            [PanelId.AiUsage]       = ("AI Usage",      "Token & usage monitor for installed AI tools (off by default)"),
                            [PanelId.Discord]       = ("Discord",       "Discord voice & call status (off by default)"),
                            [PanelId.Wallpapers]    = ("Wallpapers",    "Quick wallpaper controls & desktop picker (off by default)")
                        };

                        // Build display order: enabled modules in their exact user order first, then disabled modules
                        s.PanelOrder ??= new List<PanelId>(AppSettings.DefaultPanelOrder);
                        var orderedPids = new List<PanelId>();
                        foreach (var pid in s.PanelOrder)
                            if (modLookup.ContainsKey(pid) && !orderedPids.Contains(pid)) orderedPids.Add(pid);
                        foreach (var pid in AppSettings.AllConfigurablePanels)
                            if (modLookup.ContainsKey(pid) && !orderedPids.Contains(pid)) orderedPids.Add(pid);

                        _moduleDragSlots.Clear();

                        for (int mi = 0; mi < orderedPids.Count; mi++)
                        {
                            PanelId capPid = orderedPids[mi];
                            var info = modLookup[capPid];
                            int orderPos = s.PanelOrder.IndexOf(capPid);
                            bool on = orderPos >= 0;
                            float rowH = 52.0f;
                            var rowRect = new RectangleF(paneX, py, paneW, rowH);
                            var gripRect = new RectangleF(paneX, py + 8.0f, 24.0f, rowH - 16.0f);

                            if (on)
                            {
                                _moduleDragSlots.Add((capPid, gripRect, rowRect, orderPos, info.Name, info.Sub));
                            }

                            if (IsRowVisible(py, rowH + 8.0f))
                            {
                                bool isBeingDragged = _dragModulePid.HasValue && _dragModulePid.Value == capPid;
                                float hover = GetHover($"ftog-mod-{capPid}", !isBeingDragged && _renderer.IsHovered(rowRect, _mouseX, _mouseY));

                                if (isBeingDragged)
                                {
                                    // Subtle drop-slot placeholder while the user drags this module smoothly
                                    _renderer.FillRoundedRect(new RectangleF(paneX, py + 2.0f, paneW, rowH - 4.0f), 10.0f,
                                        Color.FromArgb(18, theme.Accent.R, theme.Accent.G, theme.Accent.B));
                                    _renderer.DrawRoundedRect(new RectangleF(paneX, py + 2.0f, paneW, rowH - 4.0f), 10.0f,
                                        Color.FromArgb(72, theme.Accent.R, theme.Accent.G, theme.Accent.B), 1.0f);
                                }
                                else
                                {
                                    if (hover > 0.01f)
                                        _renderer.FillRoundedRect(new RectangleF(paneX - 4.0f, py + 2.0f, paneW + 8.0f, rowH - 4.0f), 9.0f,
                                            Color.FromArgb((int)(14 * hover), 255, 255, 255));

                                    // 6-dot drag grip handle (⋮⋮) for picking up & reordering enabled modules
                                    float textLeft = paneX;
                                    if (on)
                                    {
                                        bool gripHov = _renderer.IsHovered(gripRect, _mouseX, _mouseY);
                                        Color dotCol = Color.FromArgb(gripHov ? 230 : (int)(110 + 75 * hover), 255, 255, 255);
                                        float gx0 = paneX + 6.0f;
                                        float gy0 = py + rowH * 0.5f - 6.0f;
                                        for (int dr = 0; dr < 3; ++dr)
                                        {
                                            for (int dc = 0; dc < 2; ++dc)
                                            {
                                                _renderer.FillCircle(gx0 + dc * 5.2f, gy0 + dr * 5.5f, 1.35f, dotCol);
                                            }
                                        }
                                        textLeft = paneX + 24.0f;
                                    }

                                    float rightPad = (on ? 126.0f : 74.0f) + (textLeft - paneX);
                                    _renderer.DrawTextStr(info.Name, new RectangleF(textLeft, py + 6, paneW - rightPad, 20), 11.2f, true, Color.FromArgb(255, 245, 245, 247));
                                    _renderer.DrawTextStr(info.Sub, new RectangleF(textLeft, py + 28, paneW - rightPad, 18), 9.3f, false, Color.FromArgb(255, 152, 152, 158));

                                    if (on)
                                    {
                                        // Up / Down reorder buttons for enabled modules
                                        var upBtn = new RectangleF(paneX + paneW - 114.0f, py + 13.0f, 26.0f, 24.0f);
                                        var dnBtn = new RectangleF(paneX + paneW - 84.0f, py + 13.0f, 26.0f, 24.0f);
                                        bool canUp = orderPos > 0;
                                        bool canDn = orderPos < s.PanelOrder.Count - 1;
                                        _renderer.FillRoundedRect(upBtn, 6, Color.FromArgb(canUp ? 28 : 12, 255, 255, 255));
                                        _renderer.DrawTextStr("↑", upBtn, 10.5f, true, Color.FromArgb(canUp ? 235 : 80, 255, 255, 255), hAlign: StringAlignment.Center);
                                        _renderer.FillRoundedRect(dnBtn, 6, Color.FromArgb(canDn ? 28 : 12, 255, 255, 255));
                                        _renderer.DrawTextStr("↓", dnBtn, 10.5f, true, Color.FromArgb(canDn ? 235 : 80, 255, 255, 255), hAlign: StringAlignment.Center);
                                        if (ControlVisible(upBtn) && canUp)
                                        {
                                            int pos = orderPos;
                                            _renderer.AddHitRegion($"mod-up-{capPid}", upBtn, () =>
                                            {
                                                (s.PanelOrder[pos - 1], s.PanelOrder[pos]) = (s.PanelOrder[pos], s.PanelOrder[pos - 1]);
                                                NotifyChanged();
                                            });
                                        }
                                        if (ControlVisible(dnBtn) && canDn)
                                        {
                                            int pos = orderPos;
                                            _renderer.AddHitRegion($"mod-dn-{capPid}", dnBtn, () =>
                                            {
                                                (s.PanelOrder[pos + 1], s.PanelOrder[pos]) = (s.PanelOrder[pos], s.PanelOrder[pos + 1]);
                                                NotifyChanged();
                                            });
                                        }
                                    }

                                    const float swW = 46.0f, swH = 26.0f;
                                    var swRect = new RectangleF(paneX + paneW - swW, py + 12.0f, swW, swH);
                                    DrawSwitch(swRect.X, swRect.Y, swW, swH, GetToggle($"mod-{capPid}", on), hover, contentTheme, true);
                                    if (ControlVisible(swRect))
                                    {
                                        _renderer.AddHitRegion($"mod-tog-{capPid}", swRect, () =>
                                        {
                                            if (s.PanelOrder.Contains(capPid))
                                            {
                                                s.PanelOrder.RemoveAll(p => p == capPid);
                                                if (_state.ActivePanel == capPid && s.PanelOrder.Count > 0)
                                                    _state.SelectPanel(s.PanelOrder[0]);
                                            }
                                            else
                                            {
                                                s.PanelOrder.Add(capPid);
                                            }
                                            _toggleTarget[$"mod-{capPid}"] = s.PanelOrder.Contains(capPid) ? 1.0f : 0.0f;
                                            ConfigManager.SaveAtomic(_state);
                                            NotifyChanged();
                                        });
                                    }
                                }
                                _renderer.DrawLine(paneX, py + rowH, paneX + paneW, py + rowH, Color.FromArgb(255, 30, 30, 32), 1.0f);
                            }
                            py += rowH + 8.0f;
                        }

                        // Render the picked-up module floating smoothly over the list with elevated glass highlight
                        if (_dragModulePid.HasValue)
                        {
                            var floatRect = new RectangleF(paneX - 4.0f, _dragModuleCurY, paneW + 8.0f, 52.0f);
                            _renderer.FillRoundedRect(new RectangleF(floatRect.X + 2.0f, floatRect.Y + 4.0f, floatRect.Width, floatRect.Height), 11.0f,
                                Color.FromArgb(95, 0, 0, 0));
                            _renderer.FillRoundedRect(floatRect, 11.0f, Color.FromArgb(242, 26, 28, 34));
                            _renderer.DrawRoundedRect(floatRect, 11.0f, Color.FromArgb(165, theme.Accent.R, theme.Accent.G, theme.Accent.B), 1.25f);
                            float gx0 = floatRect.X + 10.0f;
                            float gy0 = floatRect.Y + 20.0f;
                            for (int dr = 0; dr < 3; ++dr)
                                for (int dc = 0; dc < 2; ++dc)
                                    _renderer.FillCircle(gx0 + dc * 5.2f, gy0 + dr * 5.5f, 1.45f, theme.Accent);
                            _renderer.DrawTextStr(_dragModuleName, new RectangleF(floatRect.X + 28.0f, floatRect.Y + 6.0f, floatRect.Width - 100.0f, 20.0f),
                                11.4f, true, Color.White);
                            _renderer.DrawTextStr(_dragModuleSub, new RectangleF(floatRect.X + 28.0f, floatRect.Y + 28.0f, floatRect.Width - 100.0f, 18.0f),
                                9.3f, false, Color.FromArgb(255, 178, 182, 192));
                        }
                        SmallButton("Reset modules to defaults", paneX, py + 4.0f, 200.0f, contentTheme, () =>
                        {
                            s.PanelOrder = new List<PanelId>(AppSettings.DefaultPanelOrder);
                            if (!s.PanelOrder.Contains(_state.ActivePanel)) _state.SelectPanel(PanelId.Music);
                            NotifyChanged();
                        });
                        py += 44.0f;
                        break;
                    }

                    case SettingsCategory.General:
                    {
                        Section("LANGUAGE", paneX, ref py, contentTheme);
                        {
                            float leftW = paneW - 220.0f;
                            _renderer.DrawTextStr("Language", new RectangleF(paneX, py + 4, leftW, 20), 11.4f, true, contentTheme.TextPrimary);
                            // Taller box: the Russian sentence needs a third line.
                            _renderer.DrawTextStr("The island, its notices and this window. Changes apply straight away.",
                                new RectangleF(paneX, py + 26, leftW, 52), 9.6f, false, contentTheme.TextMuted, noWrap: false);

                            float ddW = 204.0f;
                            var ddRect = new RectangleF(paneX + paneW - ddW, py + 12, ddW, 34);
                            _langAnchorRect = ddRect;
                            float ddHov = GetHover("gen-lang", _renderer.IsHovered(ddRect, _mouseX, _mouseY) || _langDropdownOpen);
                            _renderer.FillRoundedRect(ddRect, 8, Mix(Color.FromArgb(255, 16, 16, 18), Color.FromArgb(255, 24, 24, 28), ddHov));
                            _renderer.DrawRoundedRect(ddRect, 8, Mix(Color.FromArgb(255, 44, 44, 48), Color.FromArgb(255, 76, 76, 82), ddHov), 1.0f);
                            _renderer.DrawTextStr(GetLanguageDisplayLabel(s.Language),
                                new RectangleF(ddRect.X + 12, ddRect.Y, ddRect.Width - 34, ddRect.Height), 10.2f, false, contentTheme.TextPrimary);
                            DrawChevronDown(ddRect.Right - 16, ddRect.Y + ddRect.Height * 0.5f, Color.FromArgb(255, 164, 164, 170));
                            if (ControlVisible(ddRect))
                            {
                                _renderer.AddHitRegion("gen-lang", ddRect, () =>
                                {
                                    _langDropdownOpen = !_langDropdownOpen;
                                    RenderNow();
                                });
                            }
                            py += 88.0f;
                            _renderer.DrawLine(paneX, py, paneX + paneW, py, Color.FromArgb(255, 30, 30, 32), 1.0f);
                            py += 20.0f;
                        }

                        Section("GENERAL", paneX, ref py, contentTheme);
                        FlatToggleRow(
                            "Run at startup",
                            "Start OpenPixel when you sign in to Windows.",
                            paneX, ref py, paneW, s.LaunchAtStartup, "startup", contentTheme, 58.0f, true,
                            () =>
                            {
                                s.LaunchAtStartup = !s.LaunchAtStartup;
                                ConfigManager.ApplyLaunchAtStartup(s.LaunchAtStartup);
                                NotifyChanged();
                            });

                        FlatToggleRow(
                            "Draw with the processor",
                            "If a black box shows around the island, or it flickers, your graphics card's driver is the likely cause: the processor draws OpenPixel instead. It uses a little more of the processor. Takes effect the next time OpenPixel starts (quit it from the tray and open it again).",
                            paneX, ref py, paneW, s.DrawWithProcessor, "cpu", contentTheme, 96.0f, true,
                            () => { s.DrawWithProcessor = !s.DrawWithProcessor; NotifyChanged(); });

                        py += 8.0f;
                        Section("EASY SNAP (WINDOW ZONES)", paneX, ref py, contentTheme);
                        FlatToggleRow(
                            "Enable Easy Snap",
                            "Drag any window or pulled-out browser tab and hold your shortcut key (default: Shift) to show snap zones and drop it into place. Customize layouts independently per monitor.",
                            paneX, ref py, paneW, s.EasySnapEnabled, "easysnap-en", contentTheme, 74.0f, true,
                            () => { s.EasySnapEnabled = !s.EasySnapEnabled; NotifyChanged(); });

                        // Shortcut selector row
                        {
                            _renderer.DrawTextStr("Hold shortcut while dragging", new RectangleF(paneX, py + 4, paneW, 18), 10.6f, true, contentTheme.TextPrimary);
                            py += 26.0f;
                            EasySnapShortcut[] shortcuts = { EasySnapShortcut.Shift, EasySnapShortcut.Ctrl, EasySnapShortcut.Alt, EasySnapShortcut.RightClick, EasySnapShortcut.Always };
                            float gap = 8.0f;
                            float bw = (paneW - gap * (shortcuts.Length - 1)) / shortcuts.Length;
                            for (int i = 0; i < shortcuts.Length; ++i)
                            {
                                var br = new RectangleF(paneX + i * (bw + gap), py, bw, 30.0f);
                                bool act = s.EasySnapShortcut == shortcuts[i];
                                _renderer.FillRoundedRect(br, 15.0f, act ? Color.FromArgb(255, 237, 237, 237) : Color.FromArgb(255, 20, 20, 24));
                                _renderer.DrawRoundedRect(br, 15.0f, act ? Color.FromArgb(255, 237, 237, 237) : Color.FromArgb(255, 44, 44, 48), 1.0f);
                                _renderer.DrawTextStr(EasySnapService.ShortcutDisplayName(shortcuts[i]), br, 9.4f, act,
                                    act ? Color.FromArgb(255, 16, 16, 18) : contentTheme.TextPrimary, hAlign: StringAlignment.Center);
                                EasySnapShortcut capSc = shortcuts[i];
                                if (ControlVisible(br))
                                    _renderer.AddHitRegion($"es-sc-{i}", br, () => { s.EasySnapShortcut = capSc; NotifyChanged(); },
                                        accessibleName: EasySnapService.ShortcutDisplayName(capSc), accessibleRole: AccessibleRole.RadioButton, toggleState: act);
                            }
                            py += 44.0f;
                        }

                        // Per-monitor layout customization
                        {
                            Screen[] screens = Screen.AllScreens;
                            if (screens.Length == 0) screens = new[] { Screen.PrimaryScreen };
                            _state.EasySnapSelectedMonitorIdx = Math.Clamp(_state.EasySnapSelectedMonitorIdx, 0, screens.Length - 1);
                            Screen selScr = screens[_state.EasySnapSelectedMonitorIdx];
                            var mCfg = EasySnapService.GetOrCreateMonitorConfig(s, selScr.DeviceName);

                            _renderer.DrawTextStr("Per-monitor layout", new RectangleF(paneX, py, paneW, 18), 10.6f, true, contentTheme.TextPrimary);
                            py += 24.0f;

                            float mx = paneX;
                            for (int m = 0; m < screens.Length; ++m)
                            {
                                string mLabel = $"Monitor {m + 1} ({screens[m].Bounds.Width}×{screens[m].Bounds.Height})";
                                float mw = Math.Min(180.0f, Math.Max(120.0f, mLabel.Length * 6.4f + 20.0f));
                                var mr = new RectangleF(mx, py, mw, 28.0f);
                                bool act = m == _state.EasySnapSelectedMonitorIdx;
                                _renderer.FillRoundedRect(mr, 14.0f, act ? contentTheme.Accent : Color.FromArgb(255, 20, 20, 24));
                                _renderer.DrawTextStr(mLabel, mr, 9.0f, act, act ? ThemeSpec.AdaptiveInkForBackground(contentTheme.Accent) : contentTheme.TextPrimary, hAlign: StringAlignment.Center);
                                int capM = m;
                                if (ControlVisible(mr))
                                    _renderer.AddHitRegion($"es-mon-{m}", mr, () => { _state.EasySnapSelectedMonitorIdx = capM; EasySnapService.PreviewMonitorLayout(_state, screens[capM]); RenderNow(); },
                                        accessibleName: mLabel, accessibleRole: AccessibleRole.RadioButton, toggleState: act);
                                mx += mw + 8.0f;
                                if (mx + 120.0f > paneX + paneW) { mx = paneX; py += 34.0f; }
                            }
                            py += 38.0f;

                            FlatToggleRow(
                                $"Enable snapping on Monitor {_state.EasySnapSelectedMonitorIdx + 1}",
                                "Turn off to disable snap zones on this specific monitor only.",
                                paneX, ref py, paneW, mCfg.Enabled, "es-mon-en", contentTheme, 56.0f, true,
                                () => { mCfg.Enabled = !mCfg.Enabled; NotifyChanged(); });

                            EasySnapLayoutPreset[] presets =
                            {
                                EasySnapLayoutPreset.PriorityGrid, EasySnapLayoutPreset.Columns2,
                                EasySnapLayoutPreset.Columns3, EasySnapLayoutPreset.Grid2x2,
                                EasySnapLayoutPreset.Rows2, EasySnapLayoutPreset.LeftMainRightStack,
                                EasySnapLayoutPreset.RightMainLeftStack, EasySnapLayoutPreset.FocusCenter
                            };
                            float pGap = 8.0f;
                            float pw = (paneW - pGap * 3.0f) / 4.0f;
                            for (int i = 0; i < presets.Length; ++i)
                            {
                                int col = i % 4, row = i / 4;
                                var pr = new RectangleF(paneX + col * (pw + pGap), py + row * 38.0f, pw, 32.0f);
                                bool act = mCfg.Layout == presets[i];
                                _renderer.FillRoundedRect(pr, 10.0f, act ? Color.FromArgb(255, 237, 237, 237) : Color.FromArgb(255, 20, 20, 24));
                                _renderer.DrawRoundedRect(pr, 10.0f, act ? Color.FromArgb(255, 237, 237, 237) : Color.FromArgb(255, 44, 44, 48), 1.0f);
                                _renderer.DrawTextStr(EasySnapService.PresetDisplayName(presets[i]), pr, 9.2f, act,
                                    act ? Color.FromArgb(255, 16, 16, 18) : contentTheme.TextPrimary, hAlign: StringAlignment.Center);
                                EasySnapLayoutPreset capP = presets[i];
                                if (ControlVisible(pr))
                                    _renderer.AddHitRegion($"es-preset-{i}", pr, () =>
                                    {
                                        mCfg.Layout = capP;
                                        NotifyChanged();
                                        EasySnapService.PreviewMonitorLayout(_state, selScr);
                                    }, accessibleName: EasySnapService.PresetDisplayName(capP), accessibleRole: AccessibleRole.RadioButton, toggleState: act);
                            }
                            py += 86.0f;

                            Slider("Zone spacing", $"{mCfg.GapPx} px", paneX, ref py, paneW,
                                mCfg.GapPx / 24.0f, "es-gap", contentTheme,
                                n => { mCfg.GapPx = Math.Clamp((int)MathF.Round(n * 24.0f), 0, 24); NotifyChanged(); });
                        }
                        break;
                    }

                    case SettingsCategory.Taskbar:
                    {
                        Section("OPENPIXEL TASKBAR", paneX, ref py, contentTheme);
                        FlatToggleRow(
                            "OpenPixel taskbar",
                            "A notch along the bottom of your main screen in place of Windows' taskbar, in the island's look: Start, your pinned and open apps, the song playing and the timer, the tray, quick settings and the clock. Right-click an app to pin it. Windows' taskbar comes back as it was when you turn this off or OpenPixel closes.",
                            paneX, ref py, paneW, s.BottomTaskbarEnabled, "tb-master", contentTheme, 108.0f, true,
                            () =>
                            {
                                s.BottomTaskbarEnabled = !s.BottomTaskbarEnabled;
                                AuxiliaryWindows.UpdateBottomTaskbar(_state);
                                NotifyChanged();
                            });

                        bool tbOn = s.BottomTaskbarEnabled;
                        FlatSliderRow(
                            "Taskbar size",
                            "Resize the bottom taskbar independently from the top notch size.",
                            $"{(int)MathF.Round(s.TaskbarSizePercent)}%",
                            paneX, ref py, paneW,
                            Math.Clamp((s.TaskbarSizePercent - 70.0f) / 60.0f, 0.0f, 1.0f),
                            "tb-size", contentTheme,
                            n =>
                            {
                                s.TaskbarSizePercent = Math.Clamp(70.0f + n * 60.0f, 70.0f, 130.0f);
                                AuxiliaryWindows.UpdateBottomTaskbar(_state);
                                NotifyChanged();
                            });
                        FlatToggleRow(
                            "On every screen",
                            "A taskbar along the bottom of each screen, with Start, your apps, the song, the timer, quick settings and the clock. The tray icons stay on the main screen's.",
                            paneX, ref py, paneW, s.TaskbarMultiMonitor, "tb-every", contentTheme, 74.0f, tbOn,
                            () =>
                            {
                                s.TaskbarMultiMonitor = !s.TaskbarMultiMonitor;
                                AuxiliaryWindows.UpdateBottomTaskbar(_state);
                                NotifyChanged();
                            });

                        FlatToggleRow(
                            "Each screen's own apps",
                            "Each taskbar shows the apps open on its own screen, with your pins on all of them, and an app started from one opens on its screen. Off, every taskbar shows every app, as Windows' does.",
                            paneX, ref py, paneW, s.TaskbarPerScreenApps, "tb-perscreen", contentTheme, 82.0f, tbOn,
                            () =>
                            {
                                s.TaskbarPerScreenApps = !s.TaskbarPerScreenApps;
                                AuxiliaryWindows.UpdateBottomTaskbar(_state);
                                NotifyChanged();
                            });

                        FlatToggleRow(
                            "Hide over maximized windows",
                            "Maximized windows get the whole screen, and OpenPixel's taskbar steps aside while one is in front. Push the pointer to the bottom edge to bring it back. Off, windows stop above the taskbar.",
                            paneX, ref py, paneW, s.TaskbarAutoHideMaximized, "tb-autohide", contentTheme, 82.0f, tbOn,
                            () =>
                            {
                                s.TaskbarAutoHideMaximized = !s.TaskbarAutoHideMaximized;
                                AuxiliaryWindows.UpdateBottomTaskbar(_state);
                                NotifyChanged();
                            });

                        FlatToggleRow(
                            "Window previews",
                            "Rest the pointer on an app to see each of its windows live, with its title. Click one to bring it forward, or close it with its X. Clicking an app with several windows shows them so you can choose. Off, a label names the app and a click goes to its next window.",
                            paneX, ref py, paneW, s.TaskbarLiveHoverPreviews, "tb-previews", contentTheme, 96.0f, tbOn,
                            () =>
                            {
                                s.TaskbarLiveHoverPreviews = !s.TaskbarLiveHoverPreviews;
                                AuxiliaryWindows.UpdateBottomTaskbar(_state);
                                NotifyChanged();
                            });

                        FlatToggleRow(
                            "Windows key + number opens the taskbar's apps",
                            "Win+1 to Win+9, and Win+0, bring forward the app at that place on OpenPixel's taskbar.",
                            paneX, ref py, paneW, s.TaskbarWinNumberHotkeys, "tb-winnum", contentTheme, 68.0f, tbOn,
                            () =>
                            {
                                s.TaskbarWinNumberHotkeys = !s.TaskbarWinNumberHotkeys;
                                NotifyChanged();
                            });
                        break;
                    }

                    case SettingsCategory.Accessibility:
                    {
                        Section("CONTRAST", paneX, ref py, contentTheme);
                        float textH = CardHeight(ToggleRowH);
                        Card(py, textH, paneX, paneW, cardBg, hairline);
                        float cy = py + 14.0f;
                        ToggleRow("Higher contrast", "Stronger borders and adaptive ink (adjust Font size in Appearance)", paneX + 16, ref cy, paneW - 32,
                            s.HigherContrast, "contrast", contentTheme,
                            () => { s.HigherContrast = !s.HigherContrast; NotifyChanged(); });
                        py += textH + 20.0f;

                        Section("ANIMATION ACCESSIBILITY", paneX, ref py, contentTheme);
                        float motionH = CardHeight(ToggleRowH, SliderH);
                        Card(py, motionH, paneX, paneW, cardBg, hairline);
                        cy = py + 14.0f;
                        ToggleRow("Reduce motion", "Snap transitions without spring bounce", paneX + 16, ref cy, paneW - 32,
                            s.ReduceMotion, "reducemotion", contentTheme,
                            () => { s.ReduceMotion = !s.ReduceMotion; NotifyChanged(); });
                        Slider("Notice duration", $"{s.NoticeDurationSec:F1}s", paneX + 16, ref cy, paneW - 32,
                            (s.NoticeDurationSec - 1.0f) / 9.0f, "noticedur", contentTheme,
                            n => { s.NoticeDurationSec = Math.Clamp(1.0f + n * 9.0f, 1.0f, 10.0f); NotifyChanged(); });
                        py += motionH + 20.0f;
                        break;
                    }

                    case SettingsCategory.Panels:
                    {
                        Section("NOTIFICATIONS, VOLUME & CLIPBOARD", paneX, ref py, contentTheme);
                        ToggleCard("Notifications in the island", "New notifications appear in the island and stay in one list", paneX, ref py, paneW,
                            s.NotificationsInIsland, "notifisland", cardBg, hairline, contentTheme,
                            () => { s.NotificationsInIsland = !s.NotificationsInIsland; NotifyChanged(); });
                        ToggleCard("Clock timestamps in notifications", "Show 14:32 instead of relative time", paneX, ref py, paneW,
                            s.ClockTimestampsInNotifications, "timestamps", cardBg, hairline, contentTheme,
                            () => { s.ClockTimestampsInNotifications = !s.ClockTimestampsInNotifications; NotifyChanged(); });
                        ToggleCard("Volume in the island", "Show volume level in the island popup", paneX, ref py, paneW,
                            s.VolumeInIsland, "volisland", cardBg, hairline, contentTheme,
                            () => { s.VolumeInIsland = !s.VolumeInIsland; NotifyChanged(); });
                        ToggleCard("Clipboard history", "Remember what you copy so you can paste it again locally", paneX, ref py, paneW,
                            s.ClipboardHistoryEnabled, "cliphist", cardBg, hairline, contentTheme,
                            () => { s.ClipboardHistoryEnabled = !s.ClipboardHistoryEnabled; NotifyChanged(); });

                        py += 8.0f;
                        Section("EXCLUDED NOTIFICATION APPS", paneX, ref py, contentTheme);
                        s.ExcludedNotificationApps ??= new List<string>();
                        if (IsRowVisible(py, 44.0f))
                        {
                            _renderer.DrawTextStr("Block notifications from specific apps (e.g. Discord, Chrome, Slack)",
                                new RectangleF(paneX, py + 8, paneW - 120, 20), 9.6f, false, contentTheme.TextMuted);
                            AccentButton("+ Add app", paneX + paneW - 108, py + 2, 108, contentTheme, () =>
                            {
                                string app = TextPromptForm.Ask("Exclude notification app",
                                    "Enter the app name to mute in OpenPixel notifications (e.g. Discord, Slack, Chrome):", "");
                                if (!string.IsNullOrWhiteSpace(app))
                                {
                                    string clean = app.Trim();
                                    if (!s.ExcludedNotificationApps.Exists(x => x.Equals(clean, StringComparison.OrdinalIgnoreCase)))
                                    {
                                        s.ExcludedNotificationApps.Add(clean);
                                        NotifyChanged();
                                    }
                                }
                            });
                        }
                        py += 44.0f;
                        if (s.ExcludedNotificationApps.Count == 0)
                        {
                            if (IsRowVisible(py, 26.0f))
                                _renderer.DrawTextStr("No excluded apps yet — all notifications are shown.", new RectangleF(paneX, py + 2, paneW, 20), 9.4f, false, contentTheme.TextFaint);
                            py += 28.0f;
                        }
                        else
                        {
                            for (int ei = 0; ei < s.ExcludedNotificationApps.Count; ei++)
                            {
                                string exApp = s.ExcludedNotificationApps[ei];
                                if (IsRowVisible(py, 36.0f))
                                {
                                    _renderer.DrawTextStr(exApp, new RectangleF(paneX + 4, py + 6, paneW - 96, 20), 10.6f, true, contentTheme.TextPrimary);
                                    int capEi = ei;
                                    SmallButton("Remove", paneX + paneW - 84, py + 2, 80, contentTheme, () =>
                                    {
                                        if (capEi >= 0 && capEi < s.ExcludedNotificationApps.Count)
                                        {
                                            s.ExcludedNotificationApps.RemoveAt(capEi);
                                            NotifyChanged();
                                        }
                                    });
                                    _renderer.DrawLine(paneX, py + 34, paneX + paneW, py + 34, Color.FromArgb(18, 255, 255, 255), 1.0f);
                                }
                                py += 36.0f;
                            }
                        }
                        break;
                    }

                    case SettingsCategory.Widgets:
                    {
                        Section("WIDGETS", paneX, ref py, contentTheme);
                        s.IslandWidgets ??= new List<string> { "calendar", "focus", "weather", "stats" };
                        FlatToggleRow(
                            "Individual widget tabs in the notch",
                            "Give each widget its own full-size tab/page inside the Widgets panel instead of grouping 4 into a 2x2 grid.",
                            paneX, ref py, paneW, s.WidgetsTabbedMode, "wtabs-mode", contentTheme, 56.0f, true, () =>
                            {
                                s.WidgetsTabbedMode = !s.WidgetsTabbedMode;
                                NotifyChanged();
                            });
                        FlatToggleRow(
                            "Per-wallpaper widget layouts",
                            "Remember different widget positions and theme for each wallpaper. Turn off to keep the same layout across all wallpapers.",
                            paneX, ref py, paneW, s.PerWallpaperWidgetLayouts, "wperwall-mode", contentTheme, 56.0f, true, () =>
                            {
                                s.PerWallpaperWidgetLayouts = !s.PerWallpaperWidgetLayouts;
                                NotifyChanged();
                            });
                        float introH = Math.Max(26.0f, 22.0f * UiScale * (UiScale > 1.15f ? 1.85f : 1.15f));
                        _renderer.DrawTextStr(
                            $"{s.IslandWidgets.Count} of 4 on the island. Click a widget to add or remove it; pin any widget (including Custom date) to your desktop.",
                            new RectangleF(paneX, py, paneW, introH), 10.0f, false, contentTheme.TextMuted, noWrap: false);
                        py += introH + 6.0f;

                        RenderIslandWidgetCardsGrid(paneX, ref py, paneW, s, contentTheme);

                        py += 14.0f;
                        Section("WIDGET STYLE", paneX, ref py, contentTheme);
                        int dcScale = Math.Clamp(s.DayClockScalePercent, 50, 200);
                        FlatSliderRow("Desktop widget size", null, $"{dcScale}%", paneX, ref py, paneW, (dcScale - 50.0f) / 150.0f, "dc-size", contentTheme, n =>
                        {
                            s.DayClockScalePercent = Math.Clamp((int)MathF.Round(50.0f + n * 150.0f), 50, 200);
                            AuxiliaryWindows.ApplyDayClockSettings(_state);
                            NotifyChanged();
                        });

                        RenderDayClockColorWheelRow(paneX, ref py, paneW, s, contentTheme);
                        break;
                    }

                    case SettingsCategory.Wallpaper:
                    {
                        Section("DESKTOP WALLPAPER PICKER", paneX, ref py, contentTheme);
                        // Russian labels and buttons are wider: the buttons move under the text.
                        bool ruPicker = Localization.IsRussian;
                        if (IsRowVisible(py, ruPicker ? 104.0f : 68.0f))
                        {
                            string wpKey = string.IsNullOrWhiteSpace(s.HotkeyWallpaperPicker) ? "Ctrl+Alt+W" : s.HotkeyWallpaperPicker;
                            _renderer.DrawTextStr("Interactive home screen picker", new RectangleF(paneX, py + 4, ruPicker ? paneW : paneW - 290, 20), 11.4f, true, contentTheme.TextPrimary);
                            _renderer.DrawTextStr($"Transparent Matuwall-style floating carousel · Shortcut: {wpKey} (←/→ browse, Enter apply, Esc close)",
                                new RectangleF(paneX, py + 24, ruPicker ? paneW : paneW - 290, 32), 9.2f, false, contentTheme.TextMuted, noWrap: false);
                            float wpBtnX = ruPicker ? paneX : paneX + paneW - 282;
                            float wpBtnY = ruPicker ? py + 62.0f : py + 12.0f;
                            AccentButton("Open picker", wpBtnX, wpBtnY, ruPicker ? 124.0f : 96.0f, contentTheme, IslandMainForm.ToggleWallpaperPicker);
                            SmallButton("Hotkey", wpBtnX + (ruPicker ? 130.0f : 102.0f), wpBtnY + 1.0f, ruPicker ? 132.0f : 86.0f, contentTheme, () =>
                            {
                                string next = TextPromptForm.Ask("Wallpaper picker shortcut",
                                    "Global hotkey (e.g. Ctrl+Alt+W, Alt+W, F9):", wpKey);
                                if (!string.IsNullOrWhiteSpace(next))
                                {
                                    s.HotkeyWallpaperPicker = next.Trim();
                                    IslandMainForm.ReRegisterGlobalHotkeys();
                                    NotifyChanged();
                                }
                            });
                            SmallButton("Folder", wpBtnX + (ruPicker ? 268.0f : 194.0f), wpBtnY + 1.0f, 84, contentTheme, () => FeatureActions.PickWallpaperFolder(_state));
                        }
                        py += ruPicker ? 106.0f : 70.0f;

                        Section("LIVE WALLPAPER", paneX, ref py, contentTheme);
                        FlatToggleRow(
                            "Play a live wallpaper",
                            "A video of your own plays behind the desktop icons. It plays only while you can see the desktop, on battery too: it pauses under windows and in games, and lets its memory go when nobody has seen it for a minute.",
                            paneX, ref py, paneW, s.LiveVideoWallpaperEnabled, "wp-play", contentTheme, 92.0f, true,
                            () =>
                            {
                                s.LiveVideoWallpaperEnabled = !s.LiveVideoWallpaperEnabled;
                                AuxiliaryWindows.UpdateLiveVideoWallpaper(_state);
                                NotifyChanged();
                            });

                        // Video file picker row
                        {
                            float leftW = paneW - 256.0f;
                            _renderer.DrawTextStr("Video", new RectangleF(paneX, py + 6, leftW, 20), 11.4f, true, contentTheme.TextPrimary);
                            _renderer.DrawTextStr(
                                "MP4, MOV, MKV, WebM, WMV or AVI from your own files. It plays without sound, decoded by the graphics card. A video the size of your screen, at 30 frames a second, costs the least.",
                                new RectangleF(paneX, py + 28, leftW, 56), 9.5f, false, contentTheme.TextMuted, noWrap: false);

                            string fileLabel = string.IsNullOrWhiteSpace(s.LiveVideoWallpaperPath)
                                ? "No video chosen"
                                : Path.GetFileName(s.LiveVideoWallpaperPath);
                            var btnRect = new RectangleF(paneX + paneW - 134, py + 28, 134, 30);
                            _renderer.DrawTextStr(fileLabel, new RectangleF(btnRect.X - 118, py + 33, 110, 20), 9.6f, false, contentTheme.TextMuted, hAlign: StringAlignment.Far);

                            float btnHov = GetHover("wp-choose", _renderer.IsHovered(btnRect, _mouseX, _mouseY));
                            _renderer.FillRoundedRect(btnRect, 15, Mix(Color.FromArgb(255, 16, 16, 18), Color.FromArgb(255, 28, 28, 32), btnHov));
                            _renderer.DrawRoundedRect(btnRect, 15, Mix(Color.FromArgb(255, 48, 48, 54), Color.FromArgb(255, 84, 84, 92), btnHov), 1.0f);
                            _renderer.DrawTextStr("Choose a video...", btnRect, 9.8f, true, contentTheme.TextPrimary, hAlign: StringAlignment.Center);
                            if (ControlVisible(btnRect))
                            {
                                _renderer.AddHitRegion("wp-choose", btnRect, () =>
                                {
                                    using var dialog = new OpenFileDialog
                                    {
                                        Title = "Choose a video wallpaper",
                                        Filter = "Video files (*.mp4;*.mov;*.mkv;*.webm;*.wmv;*.avi)|*.mp4;*.mov;*.mkv;*.webm;*.wmv;*.avi|All files (*.*)|*.*",
                                        CheckFileExists = true
                                    };
                                    if (dialog.ShowDialog() == DialogResult.OK)
                                    {
                                        s.MonitorVideoWallpapers?.Clear();
                                        s.LiveVideoWallpaperPath = dialog.FileName;
                                        s.LiveVideoWallpaperEnabled = true;
                                        AuxiliaryWindows.UpdateLiveVideoWallpaper(_state);
                                        NotifyChanged();
                                        RenderNow();
                                    }
                                });
                            }

                            py += 92.0f;
                            _renderer.DrawLine(paneX, py, paneX + paneW, py, Color.FromArgb(255, 30, 30, 32), 1.0f);
                            py += 12.0f;

                            string status = !s.LiveVideoWallpaperEnabled
                                ? "Off."
                                : string.IsNullOrWhiteSpace(s.LiveVideoWallpaperPath)
                                    ? "Ready — choose a video to start."
                                    : $"Playing {Path.GetFileName(s.LiveVideoWallpaperPath)}.";
                            _renderer.DrawTextStr(status, new RectangleF(paneX, py, paneW, 20), 9.6f, false, contentTheme.TextMuted);
                            py += 30.0f;
                        }

                        FlatToggleRow(
                            "Pause wallpaper under maximized windows",
                            "Automatically pauses live video decoding when a game or maximized app covers that display.",
                            paneX, ref py, paneW, s.PauseVideoWallpaperWhenCovered, "wpcovered", contentTheme, 66.0f, true,
                            () =>
                            {
                                s.PauseVideoWallpaperWhenCovered = !s.PauseVideoWallpaperWhenCovered;
                                NotifyChanged();
                            });

                        Section("COLORS", paneX, ref py, contentTheme);
                        float hueDeg = Math.Clamp(s.WallpaperHue, -180.0f, 180.0f);
                        FlatSliderRow(
                            "Hue",
                            "Turns every color of the video around the color wheel: 180 makes blue orange.",
                            $"{(int)MathF.Round(hueDeg)}\u00B0",
                            paneX, ref py, paneW, (hueDeg + 180.0f) / 360.0f, "wp-hue", contentTheme, n =>
                            {
                                s.WallpaperHue = MathF.Round(-180.0f + n * 360.0f);
                                AuxiliaryWindows.UpdateLiveVideoWallpaper(_state);
                                NotifyChanged();
                            });

                        float satPct = Math.Clamp(s.WallpaperSaturation, 0.0f, 200.0f);
                        FlatSliderRow(
                            "Saturation",
                            "Less color to the left, more to the right. 100 is the video as it was made.",
                            $"{(int)MathF.Round(satPct)}%",
                            paneX, ref py, paneW, satPct / 200.0f, "wp-sat", contentTheme, n =>
                            {
                                s.WallpaperSaturation = MathF.Round(n * 200.0f);
                                AuxiliaryWindows.UpdateLiveVideoWallpaper(_state);
                                NotifyChanged();
                            });

                        float brightOffset = Math.Clamp(s.WallpaperBrightness - 100.0f, -100.0f, 100.0f);
                        FlatSliderRow(
                            "Brightness",
                            "Darker below 0, lighter above it.",
                            $"{(int)MathF.Round(brightOffset)}",
                            paneX, ref py, paneW, (brightOffset + 100.0f) / 200.0f, "wp-bright", contentTheme, n =>
                            {
                                s.WallpaperBrightness = Math.Clamp(MathF.Round(n * 200.0f), 0.0f, 200.0f);
                                AuxiliaryWindows.UpdateLiveVideoWallpaper(_state);
                                NotifyChanged();
                            });

                        float contrastPct = Math.Clamp(s.WallpaperContrast, 0.0f, 200.0f);
                        FlatSliderRow(
                            "Contrast",
                            "Lower softens highlights and shadows; 100 is original contrast.",
                            $"{(int)MathF.Round(contrastPct)}%",
                            paneX, ref py, paneW, contrastPct / 200.0f, "wp-contrast", contentTheme, n =>
                            {
                                s.WallpaperContrast = MathF.Round(n * 200.0f);
                                AuxiliaryWindows.UpdateLiveVideoWallpaper(_state);
                                NotifyChanged();
                            });
                        break;
                    }

                    case SettingsCategory.Calls:
                    {
                        Section("MICROPHONE", paneX, ref py, contentTheme);
                        ToggleCard("Global Ctrl+Alt+M mute notice", "Red microphone banner in the top notch", paneX, ref py, paneW,
                            s.ShowGlobalMuteNotice, "micnotice", cardBg, hairline, contentTheme,
                            () => { s.ShowGlobalMuteNotice = !s.ShowGlobalMuteNotice; NotifyChanged(); });
                        ToggleCard("Top voice waveform bar", "Show live microphone animation on the resting notch (click X on the pill to dismiss)", paneX, ref py, paneW,
                            s.ShowVoiceWaveBar, "voicewavebar", cardBg, hairline, contentTheme,
                            () => { s.ShowVoiceWaveBar = !s.ShowVoiceWaveBar; NotifyChanged(); });
                        ToggleCard("USB device popups", "Show a brief toast when a physical USB device is plugged in or removed", paneX, ref py, paneW,
                            s.ShowUsbPopups, "usbpopups", cardBg, hairline, contentTheme,
                            () => { s.ShowUsbPopups = !s.ShowUsbPopups; NotifyChanged(); });
                        ToggleCard("Replace Windows desktop notifications", "Show desktop toasts in the top notch and hide the native Windows banner", paneX, ref py, paneW,
                            s.ReplaceWindowsToasts, "replacewintoasts", cardBg, hairline, contentTheme,
                            () => { s.ReplaceWindowsToasts = !s.ReplaceWindowsToasts; NotifyChanged(); });
                        break;
                    }

                    case SettingsCategory.Streaming:
                    {
                        Section("CHAT & CAPTURE", paneX, ref py, contentTheme);
                        ToggleCard("Movable stream chat drawer", "Live Twitch and YouTube chat overlay", paneX, ref py, paneW,
                            s.StreamChatEnabled, "streamchat", cardBg, hairline, contentTheme, () =>
                            {
                                s.StreamChatEnabled = !s.StreamChatEnabled;
                                _state.ChatDrawerVisible = s.StreamChatEnabled;
                                AuxiliaryWindows.UpdateDrawers(_state);
                                ConfigManager.SaveAtomic(_state);
                                NotifyChanged();
                            });
                        ToggleCard("OBS recording pill", "Live recording timer while OBS records", paneX, ref py, paneW,
                            s.ShowObsRecPill, "obspill", cardBg, hairline, contentTheme,
                            () => { s.ShowObsRecPill = !s.ShowObsRecPill; NotifyChanged(); });
                        break;
                    }

                    case SettingsCategory.Gaming:
                    {
                        Section("FULLSCREEN GAME OVERLAY", paneX, ref py, contentTheme);
                        ToggleCard("Enable game overlay", "Off hides OpenPixel completely in fullscreen games", paneX, ref py, paneW,
                            s.GameOverlayMasterEnabled, "overlay", cardBg, hairline, contentTheme, () =>
                            {
                                s.GameOverlayMasterEnabled = !s.GameOverlayMasterEnabled;
                                if (!s.GameOverlayMasterEnabled) s.GameOverlayMode = GameOverlayMode.OffHideCompletely;
                                else if (s.GameOverlayMode == GameOverlayMode.OffHideCompletely) s.GameOverlayMode = GameOverlayMode.SlimStrip;
                                NotifyChanged();
                            });

                        float modeH = CardHeight(SegH, HairH, ToggleRowH);
                        Card(py, modeH, paneX, paneW, cardBg, hairline);
                        float cy = py + 14.0f;
                        Segmented("Mode", "Hide, slim telemetry strip, or normal", paneX + 16, ref cy, paneW - 32,
                            new[] { "Off / Hide", "Slim strip", "Normal" }, (int)s.GameOverlayMode, "overlaymode", contentTheme, idx =>
                            {
                                s.GameOverlayMode = (GameOverlayMode)idx;
                                s.GameOverlayMasterEnabled = s.GameOverlayMode != GameOverlayMode.OffHideCompletely;
                                NotifyChanged();
                            });
                        Hairline(paneX + 16, cy, paneW - 32, hairline, contentTheme); cy += HairH;
                        ToggleRow("Strip background", "Disable for lightweight numbers only", paneX + 16, ref cy, paneW - 32,
                            s.GameStripShowBackground, "stripbg", contentTheme,
                            () => { s.GameStripShowBackground = !s.GameStripShowBackground; NotifyChanged(); });
                        py += modeH + 20.0f;

                        Section("GAME DETECTION", paneX, ref py, contentTheme);
                        ActionPill("Mark the app in front as not a game",
                            "A browser, Explorer, a chat app or Office is never a game. Mark the app in front to remember it.",
                            "Mark", paneX, ref py, paneW, "notgame", contentTheme, () =>
                            {
                                string exe = WindowsSystemHooks.GetForegroundExeName();
                                if (string.IsNullOrWhiteSpace(exe)) return;
                                s.GameRulesBlockList ??= new List<string>();
                                bool known = false;
                                foreach (string rule in s.GameRulesBlockList)
                                {
                                    if (string.Equals(System.IO.Path.GetFileName(rule), exe, StringComparison.OrdinalIgnoreCase))
                                    {
                                        known = true;
                                        break;
                                    }
                                }
                                if (!known) s.GameRulesBlockList.Add(exe);
                                SkiaLiquidGlass.InvalidateBackdrop();
                                NotifyChanged();
                            });
                        py += 8.0f;
                        break;
                    }

                    case SettingsCategory.AiAgents:
                    {
                        Section("CODING AGENT MONITOR", paneX, ref py, contentTheme);
                        float agentH = CardHeight(26.0f, 50.0f, 42.0f);
                        Card(py, agentH, paneX, paneW, cardBg, hairline);
                        float cy = py + 14.0f;
                        _renderer.DrawTextStr("Claude Code, Codex, Antigravity, Hermes, OpenClaw & Free Buff", new RectangleF(paneX + 16, cy, paneW - 32, 22), 11.5f, true, contentTheme.TextPrimary);
                        cy += 26.0f;
                        _renderer.DrawTextStr("Connected via NotchAI \u00B7 Monitors local CLI agents and the loopback API.\nNotifies you when an agent finishes or needs input.",
                            new RectangleF(paneX + 16, cy, paneW - 32, 42), 10.5f, false, contentTheme.TextMuted, noWrap: false);
                        cy += 50.0f;
                        AccentButton("Simulate AI alert", paneX + 16, cy, 180, contentTheme, () =>
                        {
                            WindowsSystemHooks.UpsertAgentSession(_state, "NotchAI", "Task ready for review", "Needs input", 94, true, true);
                            long nowMs = ConfigManager.GetTickMs();
                            lock (_state.SyncRoot)
                            {
                                _state.ToastPopupType = TopPopupType.AgentNudge;
                                _state.ToastAppName = "NotchAI";
                                _state.ToastTitle = "NotchAI finished";
                                _state.ToastSubtitle = "Task ready for review";
                                _state.ToastAccent = Color.FromArgb(255, 48, 209, 88);
                                _state.ToastIsReminder = false;
                                _state.ToastStartMs = nowMs;
                                _state.ToastExpireMs = nowMs + 3800;
                                _state.ToastActive = true;
                                _state.Notifications.Insert(0, new NotificationItem
                                {
                                    Id = nowMs,
                                    AppName = "NotchAI",
                                    Title = "NotchAI finished",
                                    Body = "Task ready for review",
                                    TimeStr = DateTime.Now.ToString(_state.Settings.Use24HourClock ? "HH:mm" : "h:mm tt"),
                                    RelativeStr = "now",
                                    AccentColor = Color.FromArgb(255, 48, 209, 88),
                                    ProcessId = 0,
                                    TargetUrl = ""
                                });
                                if (_state.Notifications.Count > 24) _state.Notifications.RemoveAt(_state.Notifications.Count - 1);
                            }
                            WindowsSystemHooks.RequestUiWake();
                            NotifyChanged();
                        });
                        py += agentH + 16.0f;
                        break;
                    }

                    case SettingsCategory.Tools:
                    {
                        Section("PC DECK & PHONE APP", paneX, ref py, contentTheme);
                        string deckDesc = _state.IsNetworkPrivate
                            ? $"Private Wi-Fi \u00B7 {_state.LocalPrivateIp}:{s.PcDeckTlsPort} \u00B7 code {_state.ActivePairingCode}"
                            : "Switch the Windows Wi-Fi profile to Private to enable PC Deck";
                        ToggleCard("PC Deck (local Wi-Fi remote)", deckDesc, paneX, ref py, paneW,
                            s.PcDeckEnabled, "pcdeck", cardBg, hairline, contentTheme, () =>
                            {
                                if (LocalNetworkServers.DetectPrivateNetworkAndLocalIp(_state))
                                {
                                    s.PcDeckEnabled = !s.PcDeckEnabled;
                                    if (s.PcDeckEnabled) LocalNetworkServers.GenerateTwoMinutePairingCode(_state);
                                    LocalNetworkServers.ApplyDeckEnabled(_state);
                                }
                                NotifyChanged();
                            });

                        if (s.PcDeckEnabled && _state.IsNetworkPrivate)
                        {
                            Card(py, 264.0f, paneX, paneW, cardBg, hairline);
                            string qrPayload = LocalNetworkServers.BuildDeckPairingQrPayload(_state);
                            _renderer.DrawQrCode(qrPayload, paneX + 16, py + 16, 232, Color.FromArgb(255, 12, 12, 14), Color.FromArgb(255, 239, 237, 232));
                            float deckTextX = paneX + 264;
                            float deckTextW = paneW - 280;
                            _renderer.DrawTextStr($"Pairing code \u00B7 2 min", new RectangleF(deckTextX, py + 16, deckTextW, 16), 9.0f, true, contentTheme.TextFaint, mono: true);
                            _renderer.DrawTextStr(_state.ActivePairingCode, new RectangleF(deckTextX, py + 32, deckTextW, 30), 19.0f, true, contentTheme.Accent, mono: true);
                            _renderer.DrawTextStr("Scan with the iPhone camera, then type the code", new RectangleF(deckTextX, py + 64, deckTextW, 18), 10.0f, false, contentTheme.TextMuted);
                            _renderer.DrawTextStr($"TLS pinned \u00B7 {_state.PairedDeckDevices.Count} phone(s)", new RectangleF(deckTextX, py + 82, deckTextW, 18), 9.5f, false, contentTheme.TextFaint);

                            SmallButton("New code", deckTextX, py + 106, 96, contentTheme, () =>
                            {
                                LocalNetworkServers.GenerateTwoMinutePairingCode(_state);
                                RenderNow();
                            });
                            SmallButton("Revoke all", deckTextX, py + 140, 96, contentTheme, () =>
                            {
                                _state.PairedDeckDevices.Clear();
                                RenderNow();
                            });
                            py += 272.0f;
                        }

                        ToggleCard("Second screen (phone as an extra display)",
                            s.SecondScreenEnabled
                                ? $"ON \u00B7 Mirrors one PC display with tap, drag, scroll and typing over Wi-Fi"
                                : "OFF \u00B7 Turn on PC Deck above, then open Second Screen on the phone",
                            paneX, ref py, paneW, s.SecondScreenEnabled, "secondscreen", cardBg, hairline, contentTheme, () =>
                            {
                                s.SecondScreenEnabled = !s.SecondScreenEnabled;
                                if (!s.SecondScreenEnabled) SecondScreenService.ReleaseBuffers();
                                NotifyChanged();
                            });

                        // Stream Deck App (.exe) & Custom PNG Icon Manager (synced live to Android Deck)
                        Section("STREAM DECK KEYS (PHONE APPS)", paneX, ref py, contentTheme);
                        for (int slotIdx = 0; slotIdx < 6; ++slotIdx)
                        {
                            int capSlot = slotIdx;
                            var slot = _state.LauncherSlots[slotIdx];
                            string slotLabel = !string.IsNullOrEmpty(slot.TargetPath) ? slot.Label : string.Format(Localization.T("Slot {0} (Empty)"), slotIdx + 1);
                            string slotSub = !string.IsNullOrEmpty(slot.IconPath)
                                ? $"{Path.GetFileName(slot.TargetPath)} \u00B7 Icon: {Path.GetFileName(slot.IconPath)}"
                                : (!string.IsNullOrEmpty(slot.TargetPath) ? Path.GetFileName(slot.TargetPath) : "Pick an .exe and optional .png icon");

                            _renderer.DrawTextStr(slotLabel, new RectangleF(paneX + 4, py + 4, paneW - 236, 18), 11.0f, true, contentTheme.TextPrimary);
                            _renderer.DrawTextStr(slotSub, new RectangleF(paneX + 4, py + 22, paneW - 236, 15), 9.0f, false, contentTheme.TextMuted);

                            SmallButton("Pick .exe", paneX + paneW - 224, py + 7, 74, contentTheme, () =>
                            {
                                using var dlg = new OpenFileDialog
                                {
                                    Title = $"Choose app for Deck Slot {capSlot + 1}",
                                    Filter = "Apps (*.exe;*.lnk;*.bat;*.cmd)|*.exe;*.lnk;*.bat;*.cmd|All files (*.*)|*.*",
                                    CheckFileExists = true
                                };
                                if (dlg.ShowDialog() == DialogResult.OK)
                                {
                                    _state.LauncherSlots[capSlot].TargetPath = dlg.FileName;
                                    _state.LauncherSlots[capSlot].Label = Path.GetFileNameWithoutExtension(dlg.FileName);
                                    ConfigManager.SyncLauncherSlotsToSettings(_state);
                                    NotifyChanged();
                                }
                            });
                            SmallButton("Pick .png", paneX + paneW - 144, py + 7, 74, contentTheme, () =>
                            {
                                using var dlg = new OpenFileDialog
                                {
                                    Title = $"Choose PNG icon for Deck Slot {capSlot + 1}",
                                    Filter = "PNG / Image (*.png;*.jpg;*.ico)|*.png;*.jpg;*.jpeg;*.ico|All files (*.*)|*.*",
                                    CheckFileExists = true
                                };
                                if (dlg.ShowDialog() == DialogResult.OK)
                                {
                                    _state.LauncherSlots[capSlot].IconPath = dlg.FileName;
                                    ConfigManager.SyncLauncherSlotsToSettings(_state);
                                    NotifyChanged();
                                }
                            });
                            SmallButton("Clear", paneX + paneW - 64, py + 7, 60, contentTheme, () =>
                            {
                                _state.LauncherSlots[capSlot].TargetPath = "";
                                _state.LauncherSlots[capSlot].IconPath = "";
                                _state.LauncherSlots[capSlot].Label = "+ Add";
                                ConfigManager.SyncLauncherSlotsToSettings(_state);
                                NotifyChanged();
                            });
                            _renderer.DrawLine(paneX, py + 44, paneX + paneW, py + 44, Color.FromArgb(18, 255, 255, 255), 1.0f);
                            py += 46.0f;
                        }
                        py += 8.0f;

                        Section("RADIAL FILE CONVERTER", paneX, ref py, contentTheme);
                        FlatToggleRow(
                            "Enable radial file converter",
                            "Select a file in Windows File Explorer and hold your shortcut to open the GTA-style conversion wheel.",
                            paneX, ref py, paneW, s.RadialConverterEnabled, "radial-conv", contentTheme, 56.0f, true, () =>
                            {
                                s.RadialConverterEnabled = !s.RadialConverterEnabled;
                                NotifyChanged();
                            });
                        string radialKey = string.IsNullOrWhiteSpace(s.HotkeyRadialConverter) ? "Fn" : s.HotkeyRadialConverter;
                        if (IsRowVisible(py, 58.0f))
                        {
                            _renderer.DrawTextStr("Hold shortcut key", new RectangleF(paneX, py + 4, paneW - 220, 20), 11.2f, true, contentTheme.TextPrimary);
                            _renderer.DrawTextStr($"Current: {radialKey} (Fn also accepts Alt+Q on laptops where Fn is hardware-locked)",
                                new RectangleF(paneX, py + 24, paneW - 220, 28), 9.2f, false, contentTheme.TextMuted, noWrap: false);
                            SmallButton("Change key", paneX + paneW - 210, py + 10, 98, contentTheme, () =>
                            {
                                string next = TextPromptForm.Ask("Radial converter shortcut",
                                    "Hold key or shortcut (e.g. Fn, Alt+Q, F8, Ctrl+Alt+C):", radialKey);
                                if (!string.IsNullOrWhiteSpace(next))
                                {
                                    s.HotkeyRadialConverter = next.Trim();
                                    NotifyChanged();
                                }
                            });
                            SmallButton("Test wheel", paneX + paneW - 104, py + 10, 100, contentTheme, () =>
                            {
                                IslandMainForm.ShowRadialConverterDemo();
                            });
                        }
                        py += 60.0f;
                        FlatSliderRow("Image output quality", "Used for JPG, JPEG, and WEBP conversions.",
                            $"{s.FileConversionQuality}%", paneX, ref py, paneW,
                            (Math.Clamp(s.FileConversionQuality, 40, 100) - 40.0f) / 60.0f, "conv-qual", contentTheme,
                            n => { s.FileConversionQuality = Math.Clamp((int)MathF.Round(40 + n * 60), 40, 100); NotifyChanged(); });
                        if (IsRowVisible(py, 44.0f))
                        {
                            string outDir = string.IsNullOrWhiteSpace(s.FileConversionOutputFolder) ? "Same folder as source file" : s.FileConversionOutputFolder;
                            string ffmpegStatus = string.IsNullOrEmpty(FileConversionService.FindFfmpeg()) ? "FFmpeg: not found (video needs winget install Gyan.FFmpeg)" : "FFmpeg: ready for video conversions";
                            _renderer.DrawTextStr("Output: " + outDir, new RectangleF(paneX, py + 2, paneW - 190, 18), 9.4f, false, contentTheme.TextPrimary);
                            _renderer.DrawTextStr(ffmpegStatus, new RectangleF(paneX, py + 21, paneW - 190, 16), 8.6f, false, contentTheme.TextMuted);
                            SmallButton("Folder", paneX + paneW - 178, py + 5, 84, contentTheme, () => FeatureActions.PickConversionOutput(_state));
                            SmallButton("Reset", paneX + paneW - 88, py + 5, 84, contentTheme, () =>
                            {
                                s.FileConversionOutputFolder = "";
                                NotifyChanged();
                            });
                        }
                        py += 48.0f;
                        break;
                    }

                    case SettingsCategory.Keys:
                    {
                        Section("QUICK START (RAYCAST-STYLE LAUNCHER)", paneX, ref py, contentTheme);
                        FlatToggleRow(
                            "Enable Quick Start",
                            "Rust-accelerated instant app launcher, calculator, unit converter, clipboard search, and window commands following your OpenPixel theme. Default shortcut: Alt + Space.",
                            paneX, ref py, paneW, s.QuickStartEnabled, "qs-enable", contentTheme, 74.0f, true,
                            () =>
                            {
                                s.QuickStartEnabled = !s.QuickStartEnabled;
                                NotifyChanged();
                                IslandMainForm.ReRegisterGlobalHotkeys();
                            });

                        Section("GLOBAL SHORTCUTS (CLICK ANY ROW TO EDIT)", paneX, ref py, contentTheme);
                        string[] labels =
                        {
                            "Open / close island",
                            "Play / pause media",
                            "Mute microphone",
                            "Hide / show island",
                            "Screenshot",
                            "Screen color picker",
                            "Quick Start launcher"
                        };
                        float keysH = CardHeight(20.0f, labels.Length * 42.0f + 38.0f);
                        Card(py, keysH, paneX, paneW, cardBg2, hairline);
                        float ky = py + 10.0f;
                        for (int i = 0; i < labels.Length; ++i)
                        {
                            int cap = i;
                            if (i > 0) Hairline(paneX + 16, ky, paneW - 32, hairline, contentTheme);
                            var rowRect = new RectangleF(paneX + 12, ky + 3, paneW - 24, 36);
                            bool rec = _recordingShortcutIdx == i;
                            float hov = GetHover($"hk-{i}", _renderer.IsHovered(rowRect, _mouseX, _mouseY));
                            if (rec || hov > 0.01f)
                                _renderer.FillRoundedRect(rowRect, 8, rec ? Color.FromArgb(46, contentTheme.Accent.R, contentTheme.Accent.G, contentTheme.Accent.B) : Color.FromArgb((int)(16 * hov), 255, 255, 255));
                            _renderer.DrawTextStr(labels[i], new RectangleF(paneX + 20, ky + 9, paneW - 200, 24), 11.5f, false, contentTheme.TextPrimary);
                            string val = rec ? "Press keys\u2026 (Esc cancels)" : GetShortcutValue(i).Replace("+", " + ");
                            var pill = new RectangleF(paneX + paneW - 184, ky + 7, 164, 26);
                            _renderer.FillRoundedRect(pill, 8, Color.FromArgb(24, 255, 255, 255));
                            _renderer.DrawTextStr(val, pill, 10.0f, true, rec ? Color.White : contentTheme.Accent, mono: true, hAlign: StringAlignment.Center);
                            if (ControlVisible(rowRect))
                                _renderer.AddHitRegion($"hk-{i}", rowRect, () => { _recordingShortcutIdx = cap; RequestRender(); },
                                    accessibleName: labels[i] + " shortcut", accessibleDescription: GetShortcutValue(i));
                            ky += 42.0f;
                        }
                        Hairline(paneX + 16, ky, paneW - 32, hairline, contentTheme);
                        _renderer.DrawTextStr("Quick launcher 1\u20136", new RectangleF(paneX + 20, ky + 8, paneW - 200, 24), 11.5f, false, contentTheme.TextMuted);
                        _renderer.DrawTextStr("Ctrl + Alt + 1..6", new RectangleF(paneX + paneW - 184, ky + 8, 164, 24), 10.0f, true, contentTheme.TextFaint, mono: true, hAlign: StringAlignment.Center);
                        py += keysH + 20.0f;
                        break;
                    }

                    case SettingsCategory.About:
                    {
                        _versionAnchorRect = RectangleF.Empty;
                        Section($"OPENPIXEL {AutoUpdater.CurrentVersion}", paneX, ref py, contentTheme);
                        float aboutH = CardHeight(26.0f, 56.0f, 42.0f);
                        Card(py, aboutH, paneX, paneW, cardBg, hairline);
                        float cy = py + 16.0f;
                        _renderer.DrawTextStr("OpenPixel for Windows 10 & 11", new RectangleF(paneX + 16, cy, paneW - 32, 24), 13.0f, true, contentTheme.TextPrimary);
                        cy += 26.0f;
                        _renderer.DrawTextStr("Zero accounts, zero telemetry, zero ads. Inter typeface by Rasmus Andersson (OFL).\nAndroid companion: OpenPixel Deck.", new RectangleF(paneX + 16, cy, paneW - 32, 44), 10.5f, false, contentTheme.TextMuted, noWrap: false);
                        cy += 56.0f;
                        AccentButton("Save diagnostic report", paneX + 16, cy, 200, contentTheme, () =>
                        {
                            WindowsSystemHooks.SaveDiagnosticReportToDesktop(_state);
                            NotifyChanged();
                        });
                        if (_onOpenOnboarding != null)
                        {
                            SmallButton("Run welcome setup", paneX + 228, cy, 160, contentTheme, () => _onOpenOnboarding());
                        }
                        py += aboutH + 16.0f;

                        // Translator credit. Timur Korzhavin translated the app text and
                        // gave written permission to ship it.
                        if (IsRowVisible(py, 22.0f))
                        {
                            // One credit line per language. English keeps the Russian credit,
                            // so an English install reads exactly as before.
                            string credit = Localization.ActiveCode switch
                            {
                                Localization.RussianCode => "Перевод на русский язык: Timur Korzhavin.",
                                Localization.SpanishCode => "Traducción al español: automática.",
                                Localization.FrenchCode => "Traduction française : automatique.",
                                Localization.GermanCode => "Deutsche Übersetzung: automatisch.",
                                _ => "Russian translation by Timur Korzhavin."
                            };
                            _renderer.DrawTextStr(credit,
                                new RectangleF(paneX + 2, py, paneW - 4, 22), 9.6f, false, contentTheme.TextMuted, noWrap: false);
                        }
                        py += 30.0f;

                        // ---- Versions: latest, rollback, any release, and the opt-in toggle ----
                        Section("UPDATES", paneX, ref py, contentTheme);
                        AutoUpdater.EnsureReleasesLoaded();
                        _aboutReleasesRevision = AutoUpdater.ReleasesRevision;
                        bool hasReleaseList = AutoUpdater.HasReleaseList;
                        string latestTag = AutoUpdater.LatestTag;
                        string previousTag = AutoUpdater.PreviousVersionFor(_state);
                        bool hasRecordedPrevious = AutoUpdater.HasRecordedPrevious(_state);
                        bool versionsLocked = s.AutoUpdateEnabled || AutoUpdater.IsBusy;
                        if (versionsLocked) _versionDropdownOpen = false;

                        FlatToggleRow(
                            "Auto-update latest features",
                            "When off, nothing installs until you press a button below. The version menu is locked while this is on.",
                            paneX, ref py, paneW, s.AutoUpdateEnabled, "autoupdate", contentTheme, 66.0f, true,
                            () =>
                            {
                                s.AutoUpdateEnabled = !s.AutoUpdateEnabled;
                                _versionDropdownOpen = false;
                                if (s.AutoUpdateEnabled) AutoUpdater.RequestImmediateCheck();
                                NotifyChanged();
                            });

                        // Installed build and the one-click path to the newest release.
                        if (IsRowVisible(py, 38.0f))
                        {
                            _renderer.DrawTextStr("Installed v" + AutoUpdater.CurrentVersion,
                                new RectangleF(paneX, py + 11, paneW - 226, 22), 11.2f, true, contentTheme.TextPrimary);
                        }
                        string downloadLabel = AutoUpdater.IsBusy
                            ? (AutoUpdater.ProgressPercent > 0 ? $"Downloading {AutoUpdater.ProgressPercent}%" : "Preparing\u2026")
                            : "Download latest version";
                        bool hasAnyRelease = AutoUpdater.Releases.Count > 0;
                        bool canDownloadLatest = !AutoUpdater.IsBusy &&
                            (hasAnyRelease || !hasReleaseList || !string.IsNullOrEmpty(AutoUpdater.LastError));
                        AccentButton(downloadLabel, paneX + paneW - 210, py + 3, 210, contentTheme, () =>
                        {
                            _ = AutoUpdater.InstallVersionAsync("", _state);
                        }, canDownloadLatest);
                        py += 42.0f;

                        // Rollback and the full release list side by side.
                        if (IsRowVisible(py, 32.0f))
                        {
                            string rollLabel = string.IsNullOrEmpty(previousTag)
                                ? "Roll back"
                                : (hasRecordedPrevious ? "Roll back to " : "Install ") + previousTag.TrimStart('v', 'V');
                            SmallButton(rollLabel, paneX, py + 2, 196, contentTheme, () =>
                            {
                                _ = AutoUpdater.InstallVersionAsync(previousTag, _state);
                            }, !versionsLocked && !string.IsNullOrEmpty(previousTag));

                            float ddW = 196.0f;
                            var vdRect = new RectangleF(paneX + paneW - ddW, py, ddW, 32);
                            _versionAnchorRect = vdRect;
                            bool vdOn = _versionDropdownOpen && !versionsLocked;
                            float vdHov = versionsLocked ? 0.0f : GetHover("about-ver", _renderer.IsHovered(vdRect, _mouseX, _mouseY) || vdOn);
                            _renderer.FillRoundedRect(vdRect, 8, Mix(Color.FromArgb(255, 16, 16, 18), Color.FromArgb(255, 24, 24, 28), vdHov));
                            _renderer.DrawRoundedRect(vdRect, 8, Mix(Color.FromArgb(255, 44, 44, 48), Color.FromArgb(255, 76, 76, 82), vdHov), 1.0f);
                            _renderer.DrawTextStr(versionsLocked ? "Versions locked" : "Other versions",
                                new RectangleF(vdRect.X + 12, vdRect.Y, vdRect.Width - 34, vdRect.Height), 10.0f, false,
                                versionsLocked ? contentTheme.TextFaint : contentTheme.TextPrimary);
                            DrawChevronDown(vdRect.Right - 16, vdRect.Y + vdRect.Height * 0.5f,
                                versionsLocked ? contentTheme.TextFaint : Color.FromArgb(255, 164, 164, 170));
                            if (!versionsLocked && ControlVisible(vdRect))
                            {
                                _renderer.AddHitRegion("about-ver", vdRect, () =>
                                {
                                    AutoUpdater.EnsureReleasesLoaded();
                                    _versionDropdownOpen = !_versionDropdownOpen;
                                    _versionDropdownStart = 0;
                                    RenderNow();
                                });
                            }
                        }
                        py += 40.0f;

                        if (IsRowVisible(py, 26.0f))
                        {
                            string statusLine = AutoUpdater.StatusText;
                            if (string.IsNullOrWhiteSpace(statusLine))
                            {
                                if (AutoUpdater.IsBusy) statusLine = "Working\u2026";
                                else if (!string.IsNullOrEmpty(AutoUpdater.LastError)) statusLine = AutoUpdater.LastError;
                                else if (!hasReleaseList) statusLine = "Reading releases\u2026";
                                else if (string.IsNullOrEmpty(latestTag)) statusLine = "No releases have been published yet.";
                                else if (AutoUpdater.IsNewerVersion(latestTag, AutoUpdater.CurrentVersion)) statusLine = latestTag + " is available to download.";
                                else if (s.AutoUpdateEnabled) statusLine = "You are on the newest release. Auto-update is on.";
                                else statusLine = "You are on the newest release. Nothing installs by itself.";
                            }
                            _renderer.DrawTextStr(statusLine, new RectangleF(paneX, py, paneW, 26), 9.2f, false, contentTheme.TextMuted, noWrap: false);
                        }
                        if (AutoUpdater.IsBusy && AutoUpdater.ProgressPercent > 0)
                        {
                            float barW = Math.Max(4.0f, paneW * Math.Clamp(AutoUpdater.ProgressPercent, 0, 100) / 100.0f);
                            _renderer.FillRoundedRect(new RectangleF(paneX, py + 22, paneW, 3.0f), 1.5f, Color.FromArgb(255, 44, 44, 48));
                            _renderer.FillRoundedRect(new RectangleF(paneX, py + 22, barW, 3.0f), 1.5f, contentTheme.Accent);
                        }
                        py += 30.0f;

                        Section("SUPPORT OPENPIXEL", paneX, ref py, contentTheme);
                        float supportH = CardHeight(40.0f, 40.0f);
                        Card(py, supportH, paneX, paneW, cardBg2, hairline);
                        float supportY = py + 16.0f;
                        _renderer.DrawTextStr(
                            "OpenPixel is free and local-first. A GitHub star is optional — it never locks or unlocks features.",
                            new RectangleF(paneX + 16, supportY, paneW - 32, 34), 10.2f, false, contentTheme.TextMuted, noWrap: false);
                        AccentButton("Star on GitHub", paneX + 16, supportY + 44.0f, 180, contentTheme, IslandMainForm.OpenGitHubPage);
                        py += supportH + 16.0f;

                        FlatToggleRow(
                            "Daily star reminder",
                            "Show one small optional reminder a day. Turn it off anytime; nothing is locked either way.",
                            paneX, ref py, paneW, s.DailyStarReminder, "starreminder", contentTheme, 64.0f, true,
                            () =>
                            {
                                s.DailyStarReminder = !s.DailyStarReminder;
                                NotifyChanged();
                            });
                        break;
                    }

                    case SettingsCategory.Configs:
                    {
                        _cfgNameRect = RectangleF.Empty;
                        _cfgPasteRect = RectangleF.Empty;
                        _cfgProfileRects.Clear();

                        // ---- The look as one line of text ------------------------
                        Section("YOUR LOOK", paneX, ref py, contentTheme);
                        string lookText = Configs.Export(s);
                        float lookH = CardHeight(24.0f, 176.0f, 40.0f);
                        Card(py, lookH, paneX, paneW, cardBg, hairline);
                        float cy = py + 14.0f;
                        if (IsRowVisible(cy, 24.0f))
                        {
                            string activeName = string.IsNullOrEmpty(s.ActiveProfile) ? "Built-in look" : s.ActiveProfile;
                            _renderer.DrawTextStr(activeName, new RectangleF(paneX + 16, cy, paneW - 32, 20), 11.5f, true, contentTheme.TextPrimary);
                        }
                        cy += 24.0f;
                        // Tall enough that the whole line of text is visible, not cut off.
                        var textBox = new RectangleF(paneX + 16, cy, paneW - 32, 170.0f);
                        if (IsRowVisible(textBox.Y, textBox.Height))
                        {
                            _renderer.FillRoundedRect(textBox, 10, Color.FromArgb(255, 15, 15, 17));
                            _renderer.DrawRoundedRect(textBox, 10, hairline, 1.0f);
                            _renderer.DrawTextStr(lookText,
                                new RectangleF(textBox.X + 10, textBox.Y + 8, textBox.Width - 20, textBox.Height - 14),
                                7.2f, false, Color.FromArgb(255, 216, 216, 222), mono: true, noWrap: false);
                        }
                        cy += 178.0f;
                        AccentButton("Copy config", paneX + 16, cy, 150, contentTheme, CopyConfigToClipboard);
                        DrawConfigMessage(0, paneX + 176, cy + 7, paneW - 200, contentTheme);
                        py += lookH + 16.0f;

                        // ---- Add a profile from a pasted text --------------------
                        Section("ADD A PROFILE", paneX, ref py, contentTheme);
                        float addH = CardHeight(26.0f, 38.0f, 84.0f, 42.0f);
                        Card(py, addH, paneX, paneW, cardBg, hairline);
                        float ay = py + 12.0f;
                        if (IsRowVisible(ay, 22.0f))
                            _renderer.DrawTextStr("Profile name", new RectangleF(paneX + 16, ay, paneW - 32, 20), 10.2f, false, contentTheme.TextMuted);
                        ay += 22.0f;
                        var nameRect = new RectangleF(paneX + 16, ay, Math.Min(320.0f, paneW - 32), 34.0f);
                        _cfgNameRect = nameRect;
                        DrawConfigField(nameRect, _cfgName, "For example: Sunset notch", _cfgFocus == 1, contentTheme);
                        if (ControlVisible(nameRect))
                            _renderer.AddHitRegion("cfg-name", nameRect, () => { _cfgFocus = 1; RequestRender(); });
                        ay += 40.0f;
                        var pasteRect = new RectangleF(paneX + 16, ay, paneW - 32, 76.0f);
                        _cfgPasteRect = pasteRect;
                        DrawConfigField(pasteRect, _cfgPaste, "Paste a config here", _cfgFocus == 2, contentTheme, multiLine: true);
                        if (ControlVisible(pasteRect))
                            _renderer.AddHitRegion("cfg-paste", pasteRect, () => { _cfgFocus = 2; RequestRender(); });
                        ay += 84.0f;
                        SmallButton("Paste", paneX + 16, ay, 84, contentTheme, PasteConfigFromClipboard);
                        AccentButton("Add profile", paneX + 108, ay, 140, contentTheme, AddProfileFromFields);
                        DrawConfigMessage(1, paneX + 258, ay + 7, paneW - 282, contentTheme);
                        py += addH + 16.0f;

                        // ---- Profiles --------------------------------------------
                        Section("PROFILES", paneX, ref py, contentTheme);
                        if (s.Profiles == null || s.Profiles.Count == 0)
                        {
                            if (IsRowVisible(py, 24.0f))
                                _renderer.DrawTextStr("No profiles yet. Paste a config above.",
                                    new RectangleF(paneX + 2, py, paneW - 4, 24), 10.2f, false, contentTheme.TextMuted, noWrap: false);
                            py += 30.0f;
                        }
                        else
                        {
                            for (int i = 0; i < s.Profiles.Count; ++i)
                            {
                                ConfigProfile profile = s.Profiles[i];
                                // Two lines: the name on top, the four actions under it. The pane
                                // is too narrow for a name and four buttons on one line.
                                float rowH = 78.0f + (Localization.IsRussian ? 6.0f : 0.0f);
                                var row = new RectangleF(paneX, py, paneW, rowH);
                                _cfgProfileRects.Add(row);
                                if (!IsRowVisible(row.Y, row.Height)) { py += rowH + 4.0f; continue; }

                                bool active = string.Equals(s.ActiveProfile, profile.Name, StringComparison.OrdinalIgnoreCase);
                                float rowHover = GetHover($"cfgrow-{i}", _renderer.IsHovered(row, _mouseX, _mouseY));
                                if (rowHover > 0.01f || active)
                                    _renderer.FillRoundedRect(new RectangleF(row.X - 6, row.Y, row.Width + 12, row.Height - 2), 9,
                                        Color.FromArgb(active ? 26 : (int)(14 * rowHover), 255, 255, 255));

                                // Each button is wide enough for the longest translation.
                                float useW = 68.0f;
                                float copyW = 92.0f;
                                float renameW = 102.0f;
                                float deleteW = 86.0f;
                                float btnGap = 6.0f;
                                float btnY = row.Y + 42.0f;
                                float deleteX = row.Right - deleteW;
                                float renameX = deleteX - renameW - btnGap;
                                float copyX = renameX - copyW - btnGap;
                                float useX = copyX - useW - btnGap;

                                bool renaming = _cfgFocus == 3 && _cfgRenameIdx == i;
                                if (renaming)
                                {
                                    var renameRect = new RectangleF(row.X + 4, row.Y + 6, row.Width - 16.0f, 30.0f);
                                    DrawConfigField(renameRect, _cfgRenameText, "Profile name", true, contentTheme);
                                    if (ControlVisible(renameRect))
                                        _renderer.AddHitRegion("cfg-rename-field", renameRect, () => { _cfgFocus = 3; RequestRender(); });
                                }
                                else
                                {
                                    float chipW = active ? 76.0f : 0.0f;
                                    _renderer.DrawTextStr(profile.Name,
                                        new RectangleF(row.X + 8, row.Y + 10, Math.Max(40.0f, row.Width - 24.0f - chipW), 20),
                                        11.5f, true, contentTheme.TextPrimary);
                                    if (active)
                                    {
                                        var chip = new RectangleF(row.Right - chipW, row.Y + 11, chipW - 8.0f, 15.0f);
                                        _renderer.FillRoundedRect(chip, 7.5f, Color.FromArgb(40, contentTheme.Accent.R, contentTheme.Accent.G, contentTheme.Accent.B));
                                        _renderer.DrawTextStr("In use", chip, 8.0f, true, contentTheme.Accent, hAlign: StringAlignment.Center);
                                    }
                                }

                                int capIdx = i;
                                string capName = profile.Name;
                                SmallButton("Use", useX, btnY, useW, contentTheme, () => UseProfileByName(capName), !active,
                                    accessibleName: "Use profile " + capName);
                                SmallButton("Copy", copyX, btnY, copyW, contentTheme, () => CopyProfileToClipboard(capName),
                                    accessibleName: "Copy profile " + capName + " to clipboard");
                                if (renaming)
                                {
                                    AccentButton("Save", renameX, btnY, renameW, contentTheme, CommitRename,
                                        accessibleName: "Save profile name");
                                }
                                else
                                {
                                    SmallButton("Rename", renameX, btnY, renameW, contentTheme, () =>
                                    {
                                        _cfgRenameIdx = capIdx;
                                        _cfgRenameText = capName;
                                        _cfgFocus = 3;
                                        RequestRender();
                                    }, accessibleName: "Rename profile " + capName);
                                }
                                SmallButton("Delete", deleteX, btnY, deleteW, contentTheme, () => DeleteProfileByName(capName), true,
                                    accessibleName: "Delete profile " + capName);
                                py += rowH + 4.0f;
                            }
                        }
                        break;
                    }
                }

                float totalContentBottom = py + _scrollShown - fadeOffset;
                _maxScroll = Math.Max(0.0f, totalContentBottom - (viewBottom - 28.0f));
                if (_scrollTarget > _maxScroll) _scrollTarget = _maxScroll;
                _renderer.G.Restore(clipState);

                // Slim scroll indicator — also a real draggable scrollbar on a wider invisible hit strip
                if (_maxScroll > 1.0f)
                {
                    float trackTop = viewTop + 2.0f;
                    float trackH = viewH - 4.0f;
                    float thumbH = Math.Max(36.0f, trackH * (viewH / (viewH + _maxScroll)));
                    float thumbY = trackTop + (trackH - thumbH) * (_maxScroll <= 0.0f ? 0.0f : Math.Clamp(_scrollShown / _maxScroll, 0.0f, 1.0f));
                    int thumbAlpha = (int)(110 + 130 * Math.Clamp((_scrollBarFade - 0.35f) / 0.65f, 0.0f, 1.0f));
                    _renderer.FillRoundedRect(new RectangleF(LW - 13, thumbY, 4.0f, thumbH), 2.0f,
                        Color.FromArgb(thumbAlpha, 255, 255, 255));
                    var scrollHit = new RectangleF(LW - 22, trackTop, 20.0f, trackH);
                    _renderer.AddHitRegion("settings-scrollbar", scrollHit, null, norm =>
                    {
                        _scrollTarget = Math.Clamp(norm * _maxScroll, 0.0f, _maxScroll);
                        _scrollShown = _scrollTarget;
                        _lastAnimMs = Environment.TickCount64;
                        if (!_animTimer.Enabled) _animTimer.Start();
                        RequestRender();
                    }, verticalDrag: true);
                }

                // Floating language dropdown menu (rendered above clip)
                if (_langDropdownOpen && _state.ActiveSettingsCat == SettingsCategory.General && !_langAnchorRect.IsEmpty)
                {
                    RenderLanguageDropdownPopup(_langAnchorRect);
                }
                if (_versionDropdownOpen && _state.ActiveSettingsCat == SettingsCategory.About && !_versionAnchorRect.IsEmpty)
                {
                    RenderVersionDropdownPopup(_versionAnchorRect);
                }

                // Focus ring uses the same hit regions as the pointer. It is painted
                // last so it sits over the control without touching hit testing.
                if (_focusId.Length > 0)
                {
                    HitRegion focused = _renderer.FindRegion(_focusId);
                    if (!KeyboardFocus.IsFocusable(focused))
                    {
                        _focusId = "";
                        _focusVisible = false;
                    }
                    else if (_focusVisible)
                    {
                        bool inScrollingContent = focused.Rect.X >= ContentLeft - 12.0f && focused.Rect.Bottom > viewTop;
                        if (inScrollingContent)
                        {
                            var ringClip = _renderer.G.Save();
                            _renderer.G.SetClip(new RectangleF(paneX - 8.0f, viewTop, paneW + 26.0f, viewH), CombineMode.Intersect);
                            _renderer.DrawFocusRing(focused.Rect, theme.Accent);
                            _renderer.G.Restore(ringClip);
                        }
                        else
                        {
                            _renderer.DrawFocusRing(focused.Rect, theme.Accent);
                        }
                    }
                }

                _renderer.EndLayeredFrame(Handle, Location, (byte)Math.Clamp((int)MathF.Round(254.0f * _windowReveal), 0, 254));
            }
        }



        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                FlushPendingSave();
                _saveTimer.Dispose();
                _animTimer.Dispose();
                _wheelBitmap?.Dispose();
                _bgCacheBitmap?.Dispose();
                try { _widgetPreviewForm?.Dispose(); } catch { }
                _widgetPreviewForm = null;
                _wheelBitmap = null;
                _bgCacheBitmap = null;
                _renderer.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
