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
        protected override void WndProc(ref Message m)
        {
            const int WM_NCHITTEST = 0x0084;
            const int WM_DEVICECHANGE = 0x0219;
            const int WM_DROPFILES = 0x0233;
            const int WM_HOTKEY = 0x0312;
            const int WM_CLIPBOARDUPDATE = 0x031D;
            const int HTTRANSPARENT = -1;
            const int HTCLIENT = 1;

            if (m.Msg == WM_DEVICECHANGE)
            {
                int ev = m.WParam.ToInt32();
                if ((ev == 0x8000 || ev == 0x8004) && _state.Settings.ShowUsbPopups && m.LParam != IntPtr.Zero)
                {
                    long nowMs = ConfigManager.GetTickMs();
                    if (nowMs >= _usbStartupIgnoreUntilMs && nowMs - _lastUsbToastMs > 5000)
                    {
                        try
                        {
                            // Inspect DEV_BROADCAST_HDR: only show for genuine USB device interfaces (5) or mounted volumes (2)
                            int dbchSize = Marshal.ReadInt32(m.LParam, 0);
                            int dbchType = Marshal.ReadInt32(m.LParam, 4);
                            string devKey = "";
                            if (dbchType == 5 && dbchSize > 28) // DBT_DEVTYP_DEVICEINTERFACE
                            {
                                devKey = Marshal.PtrToStringUni(IntPtr.Add(m.LParam, 28)) ?? "";
                                // Ignore noisy internal/virtual HID, composite hubs, and Bluetooth LE re-enumerations
                                if (string.IsNullOrWhiteSpace(devKey) ||
                                    devKey.Contains("ROOT_HUB", StringComparison.OrdinalIgnoreCase) ||
                                    devKey.Contains("VIRTUAL", StringComparison.OrdinalIgnoreCase) ||
                                    devKey.Contains("BTHLE", StringComparison.OrdinalIgnoreCase))
                                {
                                    devKey = "";
                                }
                            }
                            else if (dbchType == 2 && dbchSize >= 16) // DBT_DEVTYP_VOLUME
                            {
                                int unitMask = Marshal.ReadInt32(m.LParam, 12);
                                if (unitMask != 0) devKey = "VOL:" + unitMask;
                            }

                            if (!string.IsNullOrEmpty(devKey))
                            {
                                // Suppress flaky USB controllers/dongles that power-cycle the same device repeatedly
                                string evKey = (ev == 0x8000 ? "IN:" : "OUT:") + devKey;
                                bool onCooldown = _usbDeviceCooldownMs.TryGetValue(evKey, out long lastDevMs) && (nowMs - lastDevMs) < 20_000;
                                if (!onCooldown)
                                {
                                    _usbDeviceCooldownMs[evKey] = nowMs;
                                    _lastUsbToastMs = nowMs;
                                    bool connected = ev == 0x8000;
                                    lock (_state.SyncRoot)
                                    {
                                        _state.ToastPopupType = TopPopupType.Usb;
                                        _state.ToastTitle = connected ? "USB Connected" : "USB Disconnected";
                                        _state.ToastSubtitle = connected ? "Device ready" : "Safely removed";
                                        _state.ToastAccent = connected
                                            ? Color.FromArgb(255, 56, 214, 255)
                                            : Color.FromArgb(255, 160, 165, 178);
                                        _state.ToastProgress01 = connected ? 1.0f : 0.0f;
                                        _state.ToastIsReminder = false;
                                        _state.ToastStartMs = nowMs;
                                        _state.ToastExpireMs = nowMs + 3200;
                                        _state.ToastActive = true;
                                    }
                                    if (!_state.IslandHidden && !Visible) Show();
                                    StartAnimTimer();
                                    RenderIslandNow();
                                }
                            }
                        }
                        catch { }
                    }
                }
                base.WndProc(ref m);
                return;
            }

            if (m.Msg == WM_NCHITTEST)
            {
                int lp = m.LParam.ToInt32();
                Point ptPx = PointToClient(new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF)));
                var pt = new PointF(ptPx.X / K, ptPx.Y / K);
                IslandTabsRenderer.ComputeCurrentIslandGeometry(_state, Width / K, out float left, out float top, out float w, out float h, out _);
                float hitPadY = h <= 10.0f ? 10.0f : 4.0f;
                if (w > 1 && h > 1 && pt.X >= left - 4 && pt.X <= left + w + 4 && pt.Y >= top && pt.Y <= top + h + hitPadY)
                {
                    m.Result = new IntPtr(HTCLIENT);
                }
                else
                {
                    m.Result = new IntPtr(HTTRANSPARENT);
                }
                return;
            }

            if (m.Msg == WM_DROPFILES)
            {
                try
                {
                    IntPtr hDrop = m.WParam;
                    uint count = DragQueryFileW(hDrop, 0xFFFFFFFFu, null, 0);
                    var dropped = new List<string>((int)count);
                    var pathBuf = new StringBuilder(1024);
                    for (uint i = 0; i < count; ++i)
                    {
                        pathBuf.Clear();
                        if (DragQueryFileW(hDrop, i, pathBuf, pathBuf.Capacity) > 0)
                            dropped.Add(pathBuf.ToString());
                    }
                    DragFinish(hDrop);
                    if (dropped.Count > 0)
                    {
                        WindowsSystemHooks.AddFilesToShelf(_state, dropped);
                        lock (_state.SyncRoot) _state.ActivePanel = PanelId.Shelf;
                        OpenIslandNowPosted();
                    }
                }
                catch { }
                return;
            }

            if (m.Msg == WM_HOTKEY)
            {
                NoteUserInput();
                int id = m.WParam.ToInt32();
                if (id == HK_OPEN_ISLAND)
                {
                    if (_state.IslandOpen) CollapseIslandNow();
                    else
                    {
                        OpenIslandNow();
                        // The hotkey is how a keyboard user gets into the island;
                        // take foreground focus so Tab reaches the painted controls.
                        EnsureKeyboardInteractive();
                    }
                }
                else if (id == HK_PLAY_PAUSE) WindowsSystemHooks.MediaTogglePlayPause(_state);
                else if (id == HK_MUTE_MIC) { WindowsSystemHooks.ToggleGlobalMicMute(_state); RenderIslandNow(); }
                else if (id == HK_HIDE_ISLAND)
                {
                    _state.IslandHidden = !_state.IslandHidden;
                    if (_state.IslandHidden) Hide();
                    else { Show(); RenderIslandNow(); }
                }
                else if (id == HK_SCREENSHOT) { WindowsSystemHooks.CaptureFullScreenshot(_state); RenderIslandNow(); }
                else if (id == HK_COLOR_PICKER) { WindowsSystemHooks.PickScreenColorUnderCursor(_state); RenderIslandNow(); }
                else if (id == HK_PHOTO_MODE)
                {
                    bool nowOn;
                    lock (_state.SyncRoot)
                    {
                        _state.Settings.ScreenshotModeBypass = !_state.Settings.ScreenshotModeBypass;
                        nowOn = _state.Settings.ScreenshotModeBypass;
                        _state.ToastPopupType = TopPopupType.Notice;
                        _state.ToastTitle = nowOn ? "Notch locked open" : "Notch unlocked";
                        _state.ToastSubtitle = nowOn ? "Stays expanded for screenshots · Liquid Glass active" : "Auto-hide & idling resumed";
                        _state.ToastAccent = Color.FromArgb(255, 43, 228, 234);
                        _state.ToastIsReminder = false;
                        _state.ToastActive = true;
                        _state.ToastExpireMs = Environment.TickCount64 + 2600;
                    }
                    WindowsSystemHooks.ApplyCaptureAffinityToOwnedWindows(_state);
                    RenderIslandNow();
                }
                else if (id == HK_WALLPAPER_PK)
                {
                    _wallpaperPicker?.TogglePicker();
                }
                else if (id == HK_RADIAL_SECRET)
                {
                    if (_radialConverter != null)
                    {
                        if (_radialConverter.IsWheelActive) _radialConverter.CancelAndClose();
                        else _radialConverter.ShowForFile("sample.png", demoPreview: true);
                    }
                }
                else if (id == HK_QUICK_START)
                {
                    if (_state.Settings.QuickStartEnabled)
                        EnsureQuickStartWindow().TogglePalette();
                }
                else if (id >= HK_SLOT_BASE && id < HK_SLOT_BASE + 6)
                {
                    WindowsSystemHooks.ExecuteLauncherSlot(_state, id - HK_SLOT_BASE);
                    RenderIslandNow();
                }
                return;
            }

            if (m.Msg == WM_CLIPBOARDUPDATE)
            {
                // Reading the clipboard can wait on the app that owns it. Post the
                // work so this callback never waits, and ignore updates that belong
                // to a drag of ours: they are not content the user copied.
                if (WindowsSystemHooks.IsShelfDragActive) return;
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        if (IsDisposed || WindowsSystemHooks.IsShelfDragActive) return;
                        WindowsSystemHooks.OnClipboardUpdated(_state);
                        RenderIslandNow();
                    }));
                }
                catch { }
                return;
            }

            base.WndProc(ref m);
        }

        protected override void OnDragEnter(DragEventArgs drgevent)
        {
            base.OnDragEnter(drgevent);
            if (drgevent?.Data != null && drgevent.Data.GetDataPresent(DataFormats.FileDrop))
            {
                drgevent.Effect = DragDropEffects.Copy;
                lock (_state.SyncRoot) _state.ActivePanel = PanelId.Shelf;
                if (!_state.IslandOpen) OpenIslandNowPosted();
            }
            else if (drgevent != null)
            {
                drgevent.Effect = DragDropEffects.None;
            }
        }

        protected override void OnDragDrop(DragEventArgs drgevent)
        {
            base.OnDragDrop(drgevent);
            try
            {
                if (drgevent?.Data?.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
                {
                    if (_state.ActivePanel == PanelId.Files)
                    {
                        FeatureActions.SetConversionSource(_state, files[0]);
                        OpenIslandNow();
                        return;
                    }
                    WindowsSystemHooks.AddFilesToShelf(_state, files);
                    lock (_state.SyncRoot) _state.ActivePanel = PanelId.Shelf;
                    OpenIslandNowPosted();
                }
            }
            catch { }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            NoteUserInput();
            MouseMoveMsgs++;
            _inPointerHandler = true;
            try { HandlePointerMove(e); }
            finally { EndPointerHandler(false); }
        }

        private void HandlePointerMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _state.PointerDipX = e.X / K;
            _state.PointerDipY = e.Y / K;

            // /support Section 7: Moving mouse while aiming in a game NEVER opens the island or Web Drawer
            // unless the user brings up the game cursor (Esc/menu) or presses Ctrl+Alt+N!
            if (_state.IsFullscreenGameActive && !_state.IsGameCursorShowing && !_state.IslandOpen)
            {
                return;
            }

            if (!_state.PointerInsideIsland)
            {
                _state.PointerInsideIsland = true;
                _hoverCloseTimer.Stop();
                if (!_state.IslandOpen)
                {
                    int delayMs = (int)(Math.Clamp(_state.Settings.HoverOpenDelaySec, 0.0f, 1.5f) * 1000.0f);
                    if (delayMs <= 15) OpenIslandNow();
                    else { _hoverOpenTimer.Interval = delayMs; _hoverOpenTimer.Start(); }
                }
            }
            if ((e.Button & MouseButtons.Left) != 0)
            {
                if (_shelfCandidateDrag && (Math.Abs(e.X - _mouseDownPt.X) > 6 || Math.Abs(e.Y - _mouseDownPt.Y) > 6))
                {
                    _shelfCandidateDrag = false;
                    StartShelfDragOutPosted();
                    return;
                }
                if (_state.IslandOpen && _state.ActivePanel == PanelId.Widgets && !_state.ShowRemindersInWidgets &&
                    (Math.Abs(e.X - _mouseDownPt.X) > 8 || Math.Abs(e.Y - _mouseDownPt.Y) > 8))
                {
                    IslandTabsRenderer.ComputeCurrentIslandGeometry(_state, Width / K, out float il, out float it, out float iw, out float ih, out _);
                    RectangleF[] wSlots = IslandTabsRenderer.GetIslandWidgetSlotRects(il + 18.0f, it + 32.0f, iw - 36.0f, ih);
                    if (_state.DraggingWidgetSlot < 0)
                    {
                        for (int si = 0; si < wSlots.Length; ++si)
                        {
                            if (wSlots[si].Contains(_mouseDownPt.X / K, _mouseDownPt.Y / K))
                            {
                                _state.DraggingWidgetSlot = si;
                                break;
                            }
                        }
                    }
                    if (_state.DraggingWidgetSlot >= 0)
                    {
                        int hoverSlot = -1;
                        for (int si = 0; si < wSlots.Length; ++si)
                        {
                            if (wSlots[si].Contains((e.X / K), (e.Y / K))) { hoverSlot = si; break; }
                        }
                        _state.HoverDropWidgetSlot = hoverSlot;
                        RenderIslandNow();
                        return;
                    }
                }
                if (_renderer.DispatchDrag((e.X / K), (e.Y / K)) && _state.ActivePanel == PanelId.Music &&
                    string.Equals(_renderer.ActiveDragId, "music-scrub", StringComparison.Ordinal))
                {
                    _pendingMusicSeek = true;
                }
            }
            // The settled timer runs at a few frames a second, so one pointer move
            // asks for the fast pace for the next tick. Without this, a hover would
            // wait up to 250 ms for its first animated frame.
            if (_animTimer.Enabled && _animTimer.Interval > 16) _animTimer.Interval = 16;
            // While the animation clock is running it paints the next frame anyway;
            // an extra synchronous paint here is what made motion look glitchy.
            if (!_animTimer.Enabled)
            {
                StartAnimTimer();
                RenderIslandNow();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_testPinOpen)
            {
                _hoverOpenTimer.Stop();
                return;
            }
            _state.PointerInsideIsland = false;
            _state.PointerDipX = -1000;
            _state.PointerDipY = -1000;
            _hoverOpenTimer.Stop();
            if (_state.IslandOpen) _hoverCloseTimer.Start();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            NoteUserInput();
            _suppressSpaceKeyPress = false;
            if (_state.IslandOpen && _state.ReminderComposerOpen)
            {
                if (keyData == Keys.Escape)
                {
                    _state.ReminderComposerOpen = false;
                    _state.ReminderDraftTitle = "";
                    RenderIslandNow();
                    return true;
                }
                if (keyData == Keys.Enter)
                {
                    string title = (_state.ReminderDraftTitle ?? "").Trim();
                    if (!string.IsNullOrWhiteSpace(title))
                    {
                        _state.Reminders.Add(new ReminderItem
                        {
                            Id = ConfigManager.GetTickMs(),
                            Title = title,
                            DueTimestampMs = DateTimeOffset.UtcNow.AddMinutes(Math.Max(1, _state.ReminderDraftMinutes)).ToUnixTimeMilliseconds()
                        });
                        if (!Dbg.Off("configsave")) ConfigManager.FlushPersistentCollectionsIfChanged(_state);
                    }
                    _state.ReminderDraftTitle = "";
                    _state.ReminderComposerOpen = false;
                    RenderIslandNow();
                    return true;
                }
                if (keyData == Keys.Back)
                {
                    if (!string.IsNullOrEmpty(_state.ReminderDraftTitle))
                        _state.ReminderDraftTitle = _state.ReminderDraftTitle[..^1];
                    RenderIslandNow();
                    return true;
                }
            }
            if (_state.IslandOpen && _state.InlineInputActive)
            {
                if (keyData == Keys.Escape)
                {
                    _state.InlineInputActive = false;
                    _state.InlineInputText = "";
                    _state.InlineInputKind = NotchInputKind.None;
                    RenderIslandNow();
                    return true;
                }
                if (keyData == Keys.Back || keyData == Keys.Delete)
                {
                    if (_state.InlineInputText.Length > 0)
                        _state.InlineInputText = _state.InlineInputText.Substring(0, _state.InlineInputText.Length - 1);
                    _state.InlineInputFocusMs = ConfigManager.GetTickMs();
                    ScheduleInputRender();
                    return true;
                }
                if (keyData == Keys.Enter)
                {
                    FeatureActions.SubmitInlineInput(_state);
                    ScheduleInputRender();
                    return true;
                }
                if (keyData == (Keys.Control | Keys.V))
                {
                    try
                    {
                        if (Clipboard.ContainsText())
                        {
                            string paste = Clipboard.GetText();
                            int limit = _state.InlineInputKind == NotchInputKind.AiChat ? 4000 : 800;
                            if (paste.Length > limit) paste = paste.Substring(0, limit);
                            _state.InlineInputText = (_state.InlineInputText + paste).Substring(0, Math.Min(limit, _state.InlineInputText.Length + paste.Length));
                            _state.InlineInputFocusMs = ConfigManager.GetTickMs();
                            ScheduleInputRender();
                        }
                    }
                    catch { }
                    return true;
                }
            }
            // Keyboard access to the custom-drawn island: Tab and Shift+Tab move the
            // visible focus ring, Enter/Space invoke, arrows adjust sliders (and move
            // between controls otherwise), Esc clears focus. Text inputs above keep
            // every key they own.
            if (_state.IslandOpen && !_state.ReminderComposerOpen && !_state.InlineInputActive)
            {
                bool shift = (keyData & Keys.Shift) == Keys.Shift;
                Keys key = keyData & Keys.KeyCode;
                if (key == Keys.Tab)
                {
                    string next = KeyboardFocus.Move(_focusId, _renderer.HitRegions, !shift);
                    if (next.Length > 0)
                    {
                        _focusId = next;
                        _focusVisible = true;
                        EnsureKeyboardInteractive();
                        RenderIslandNow();
                        return true;
                    }
                }
                else if (key == Keys.Enter || key == Keys.Space)
                {
                    if (_focusId.Length > 0 && _renderer.InvokeRegion(_focusId))
                    {
                        _focusVisible = true;
                        if (key == Keys.Space) _suppressSpaceKeyPress = true;
                        EnsureKeyboardInteractive();
                        ScheduleIslandFrame();
                        return true;
                    }
                }
                else if (key == Keys.Escape && _focusId.Length > 0)
                {
                    _focusId = "";
                    _focusVisible = false;
                    RenderIslandNow();
                    return true;
                }
                else if (_focusId.Length > 0 &&
                         (key == Keys.Left || key == Keys.Right || key == Keys.Up || key == Keys.Down))
                {
                    HitRegion focused = _renderer.FindRegion(_focusId);
                    if (focused?.OnDrag != null)
                    {
                        bool horizontal = key == Keys.Left || key == Keys.Right;
                        bool vertical = key == Keys.Up || key == Keys.Down;
                        if (horizontal || (vertical && focused.VerticalDrag))
                        {
                            float step = (keyData & Keys.Control) == Keys.Control ? 0.10f : 0.05f;
                            int dir = (key == Keys.Right || key == Keys.Down) ? 1 : -1;
                            if (_renderer.AdjustRegionSlider(_focusId, dir, step))
                            {
                                _focusVisible = true;
                                EnsureKeyboardInteractive();
                                ScheduleIslandFrame();
                                return true;
                            }
                        }
                    }
                    else
                    {
                        int dx = key == Keys.Left ? -1 : key == Keys.Right ? 1 : 0;
                        int dy = key == Keys.Up ? -1 : key == Keys.Down ? 1 : 0;
                        string next = KeyboardFocus.Directional(_focusId, _renderer.HitRegions, dx, dy);
                        if (next.Length > 0)
                        {
                            _focusId = next;
                            _focusVisible = true;
                            RenderIslandNow();
                            return true;
                        }
                    }
                }
            }
            if (keyData == (Keys.Control | Keys.C) && _state.IslandOpen && _state.ActivePanel == PanelId.Shelf && _state.ShelfFiles.Count > 0)
            {
                if (WindowsSystemHooks.CopyShelfSelectionToClipboard(_state))
                {
                    lock (_state.SyncRoot)
                    {
                        _state.ToastPopupType = TopPopupType.Notice;
                        _state.ToastTitle = "Copied shelf files";
                        _state.ToastSubtitle = "Ready to paste (Ctrl+V)";
                        _state.ToastAccent = Color.FromArgb(255, 48, 209, 88);
                        _state.ToastIsReminder = false;
                        _state.ToastActive = true;
                        _state.ToastExpireMs = ConfigManager.GetTickMs() + 2400;
                    }
                    RenderIslandNow();
                    return true;
                }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private bool _inputRenderScheduled;

        private void ScheduleInputRender()
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (_inputRenderScheduled) return;
            _inputRenderScheduled = true;
            try
            {
                BeginInvoke(new Action(() =>
                {
                    _inputRenderScheduled = false;
                    if (!IsDisposed) RenderIslandNow();
                }));
            }
            catch { _inputRenderScheduled = false; }
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            base.OnKeyPress(e);
            NoteUserInput();
            if (_suppressSpaceKeyPress)
            {
                _suppressSpaceKeyPress = false;
                e.Handled = true;
                return;
            }
            if (_state.IslandOpen && _state.InlineInputActive && !char.IsControl(e.KeyChar))
            {
                int limit = _state.InlineInputKind == NotchInputKind.AiChat ? 4000 : 800;
                if (_state.InlineInputText.Length < limit)
                {
                    _state.InlineInputText += e.KeyChar;
                    _state.InlineInputFocusMs = ConfigManager.GetTickMs();
                    ScheduleInputRender();
                }
                e.Handled = true;
                return;
            }
            if (_state.IslandOpen && _state.ReminderComposerOpen && !char.IsControl(e.KeyChar))
            {
                if ((_state.ReminderDraftTitle?.Length ?? 0) < 64)
                {
                    _state.ReminderDraftTitle = (_state.ReminderDraftTitle ?? "") + e.KeyChar;
                    ScheduleInputRender();
                }
                e.Handled = true;
            }
        }

        // ---- --perf-test counters -------------------------------------------
        // Every island click that arrives, and every one that reached a control,
        // so the fast-click benchmark reports a measured count.
        public static int PerfClickDowns;
        public static int PerfClickHits;
        public static int PerfClickOpens;

        // Hit regions of the last presented island frame (--perf-test only).
        internal IReadOnlyList<HitRegion> TestHitRegions => _renderer.HitRegions;
        internal LiquidGlassRenderer TestRenderer => _renderer;
        internal Size TestClientSize => ClientSize;
        internal float TestDipScale => K;

        // Frames the island failed to present. A shelf frame that throws leaves the
        // previous surface on screen, which reads as a frozen or black island.
        public static long RenderFails;
        public static string LastRenderError = "";

        // Frames that took longer than a quarter second, which the user sees as a
        // freeze. A drag in flight must never land here.
        public static long SlowFrames;

        internal void TestShelfDragBegin() => WindowsSystemHooks.TestShelfDragBegin();
        internal void TestShelfDragEnd() => WindowsSystemHooks.TestShelfDragEnd();

        // Harness hooks (`--shelf-test`): the exact body of the drop handlers, so a
        // scripted run can add real files to the shelf and prove the island answers.
        internal void TestShelfDrop(string[] paths)
        {
            WindowsSystemHooks.AddFilesToShelf(_state, paths);
            lock (_state.SyncRoot) _state.ActivePanel = PanelId.Shelf;
            OpenIslandNowPosted();
        }

        internal void TestRenderNow() { _forceFrame = true; RenderIslandNow(); }

        // Harness (`--idle-test open`): hold the island open with no mouse, so the run
        // measures a still, open island. The hover-close timer would otherwise collapse
        // it as soon as the real pointer is not over it.
        // Models the tester's case: the island is open and the pointer rests on it,
        // without moving the real mouse. Hover targets, hover fades and the close-on-leave
        // rule all run exactly as they do in the real app.
        internal void TestHoverRestingOnIsland()
        {
            float dpi = Math.Max(1.0f, DeviceDpi / 96.0f);
            float dipW = ClientSize.Width / dpi;
            _state.PointerInsideIsland = true;
            _state.PointerDipX = dipW * 0.5f;
            _state.PointerDipY = 90.0f;
        }

        // Harness (`--idle-freeze`): hold the island in one known still state.
        // Nothing may change between two runs except the clock.
        internal void TestFreezeState()
        {
            TestHoldOpen();
            // Open from the first call, so the still gate is on before the first
            // backdrop request and nothing can start a capture.
            _state.IslandOpen = true;
            _state.OpenSpring.Snap(100.0f);
            _state.SlimIdleSpring.Snap(100.0f);
            _state.Media.IsPlaying = false;
            _state.Media.HasSession = false;
            _state.Sensors.MicActive = false;
            _state.ToastActive = false;
            _state.PointerInsideIsland = false;
            _hoverCloseTimer.Stop();
        }

        internal void TestHoldOpen()
        {
            _testPinOpen = true;
            _hoverCloseTimer.Stop();
            _hoverOpenTimer.Stop();
            if (!_state.IslandOpen) OpenIslandNow();
            else _state.OpenSpring.SetTarget(100.0f, _state.Settings.ReduceMotion);
        }

        protected override void OnMouseDown(MouseEventArgs e)
{
    NoteUserInput();
            MouseDownMsgs++;
            _inPointerHandler = true;
            try { HandlePointerDown(e); }
            finally { EndPointerHandler(true); }
        }

        private void HandlePointerDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            ++PerfClickDowns;
            _state.PointerDipX = e.X / K;
            _state.PointerDipY = e.Y / K;
            _mouseDownPt = e.Location;
            _shelfCandidateDrag = false;

            if (TryHandleShelfOrLauncherInteraction(e)) return;

            if (e.Button == MouseButtons.Right)
            {
                if (_state.IslandOpen)
                {
                    // 1. Right-click a pinned widget icon in the top bar -> unpin it
                    string hId = _renderer.HoverId((e.X / K), (e.Y / K));
                    if (!string.IsNullOrEmpty(hId) && hId.StartsWith("pinw-", StringComparison.Ordinal))
                    {
                        string wid = hId.Substring(5);
                        lock (_state.SyncRoot)
                        {
                            _state.TogglePinnedNotchWidget(wid);
                        }
                        RenderIslandNow();
                        _ = System.Threading.Tasks.Task.Run(() => ConfigManager.SaveAtomic(_state));
                        return;
                    }

                    // 2. Right-click any widget in the Widgets panel -> pin/unpin it to the top of the notch
                    if (_state.ActivePanel == PanelId.Widgets && !_state.ShowRemindersInWidgets)
                    { try { IslandMainForm.JobThreads[WindowsSystemHooks.CurrentOsThreadId()] = "save-config"; } catch { }
                        string targetWid = "";
                        if (!string.IsNullOrEmpty(_state.ActivePinnedWidgetId))
                        {
                            targetWid = _state.ActivePinnedWidgetId;
                        }
                        else
                        {
                            var chosen = (_state.Settings.IslandWidgets != null && _state.Settings.IslandWidgets.Count > 0)
                                ? _state.Settings.IslandWidgets
                                : new List<string> { "calendar", "focus", "weather", "stats" };
                            if (_state.Settings.WidgetsTabbedMode)
                            {
                                int idx = Math.Clamp(_state.Settings.ActiveWidgetTabIndex, 0, chosen.Count - 1);
                                targetWid = chosen[idx];
                            }
                            else
                            {
                                IslandTabsRenderer.ComputeCurrentIslandGeometry(_state, Width / K, out float il, out float it, out float iw, out float ih, out _);
                                RectangleF[] wSlots = IslandTabsRenderer.GetIslandWidgetSlotRects(il + 18.0f, it + 32.0f, iw - 36.0f, ih);
                                for (int si = 0; si < wSlots.Length && si < chosen.Count; ++si)
                                {
                                    if (wSlots[si].Contains((e.X / K), (e.Y / K)))
                                    {
                                        targetWid = chosen[si];
                                        break;
                                    }
                                }
                            }
                        }

                        if (!string.IsNullOrEmpty(targetWid))
                        {
                            bool pinned;
                            lock (_state.SyncRoot)
                            {
                                pinned = _state.TogglePinnedNotchWidget(targetWid);
                                if (pinned) _state.SelectPinnedWidget(targetWid);
                            }
                            RenderIslandNow();
                            StartAnimTimer();
                            _ = System.Threading.Tasks.Task.Run(() => ConfigManager.SaveAtomic(_state));
                            return;
                        }
                    }
                }
                // Right-click inside the notch does not open Settings
                return;
            }
            if (!_state.IslandOpen && !_state.ToastIsReminder)
            {
                // The update toast's Update button is clickable while the island is resting.
                HitRegion updateHit = _state.ToastActive && _state.ToastPopupType == TopPopupType.Update
                    ? _renderer.FindRegion("toast-update")
                    : null;
                if (updateHit?.OnClick != null && updateHit.Rect.Contains(e.X / K, e.Y / K))
                {
                    try { updateHit.OnClick(); } catch { }
                    ++PerfClickHits;
                    WindowsSystemHooks.SyncSystemTogglesIfChanged(_state);
                    StartAnimTimer();
                    StepSpringsAndRender();
                    return;
                }
                ++PerfClickOpens;
                OpenIslandNow();
            }
            else
            {
                try
                {
                    float dipX = e.X / K;
                    float dipY = e.Y / K;
                    string hitId = _renderer.HoverId(dipX, dipY);
                    HitRegion hitRegion = _renderer.FindRegion(hitId);
                    bool hitScrub = _state.ActivePanel == PanelId.Music &&
                                    string.Equals(hitId, "music-scrub", StringComparison.Ordinal);
                    bool clicked = _renderer.DispatchClick(dipX, dipY);
                    if (clicked) ++PerfClickHits;
                    if (clicked && hitScrub)
                        _pendingMusicSeek = true;
                    // Clicking a control makes it the keyboard focus target; clicking
                    // empty glass drops focus so Tab starts from the top again.
                    _focusId = KeyboardFocus.IsFocusable(hitRegion) ? hitRegion.Id : "";
                    _focusVisible = false;
                }
                catch { /* island actions must never crash the host */ }
                if (_state.ReminderComposerOpen || _state.InlineInputActive)
                {
                    try { Win32Layered.SetForegroundWindow(Handle); Activate(); Focus(); } catch { }
                }
                WindowsSystemHooks.SyncSystemTogglesIfChanged(_state);
                StartAnimTimer();
                StepSpringsAndRender();
            }
        }

        private int _tabWheelAccum;
        private long _lastTabWheelMs;
        private long _lastTabSwitchMs;

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            NoteUserInput();
            _inPointerHandler = true;
            try { HandlePointerWheel(e); }
            finally { EndPointerHandler(true); }
        }

        private void HandlePointerWheel(MouseEventArgs e)
        {
            if (_state.IslandOpen && e.Delta != 0)
            {
                float dipX = e.X / Math.Max(1.0f, _renderer.DpiScale);
                float dipY = e.Y / Math.Max(1.0f, _renderer.DpiScale);
                bool inTabBar = dipY <= (_state.Settings.TopEdgeDistanceDip + 58.0f);

                if (!inTabBar)
                {
                    if (_state.ActivePanel == PanelId.AiChat && _state.AiChatMessages.Count > 4)
                    {
                        _state.AiChatScroll = Math.Clamp(_state.AiChatScroll + (e.Delta > 0 ? 2 : -2), 0,
                            Math.Max(0, _state.AiChatMessages.Count - 1));
                        RenderIslandNow();
                        return;
                    }
                    if (_state.ActivePanel == PanelId.Terminal && _state.TerminalLines.Count > 10)
                    {
                        int maxScroll = Math.Max(0, _state.TerminalLines.Count - 10);
                        int nextScroll = Math.Clamp(_state.TerminalScroll + (e.Delta > 0 ? 3 : -3), 0, maxScroll);
                        if (nextScroll != _state.TerminalScroll)
                        {
                            _state.TerminalScroll = nextScroll;
                            RenderIslandNow();
                            return;
                        }
                    }
                    if (_state.ActivePanel == PanelId.AiUsage && _state.AiUsage.Models.Count > 4 &&
                        _state.AiUsageModelListRect.Contains(dipX, dipY))
                    {
                        int maxScroll = Math.Max(0, _state.AiUsage.Models.Count - 4);
                        int nextScroll = Math.Clamp(_state.AiUsageScroll + (e.Delta > 0 ? -1 : 1), 0, maxScroll);
                        if (nextScroll != _state.AiUsageScroll)
                        {
                            _state.AiUsageScroll = nextScroll;
                            RenderIslandNow();
                            return;
                        }
                    }
                    if (_state.ActivePanel == PanelId.Controls && _state.ShowControlsMixer && _state.AppAudioSessions.Count > 4)
                    {
                        int maxScroll = Math.Max(0, _state.AppAudioSessions.Count - 4);
                        _state.ControlsMixerScroll = Math.Clamp(_state.ControlsMixerScroll + (e.Delta > 0 ? -1 : 1), 0, maxScroll);
                        RenderIslandNow();
                        return;
                    }
                }

                // Scroll wheel over the tab bar (or any non-scrollable tab) cycles cleanly through all notch tabs + pinned widgets.
                // Standard notched wheels (|Delta| >= 120) always advance 1 tab per notch (never frozen by sub-threshold math),
                // paced smoothly by TabScrollSpeed cooldown so fast wheels & precision trackpads feel silky and wrap instantly.
                float speed = Math.Clamp(_state.Settings.TabScrollSpeed, 0.25f, 2.0f);
                long nowMs = ConfigManager.GetTickMs();
                int cooldownMs = Math.Clamp((int)MathF.Round(115.0f / speed), 40, 320);

                if (nowMs - _lastTabWheelMs > 350 || (_tabWheelAccum != 0 && Math.Sign(_tabWheelAccum) != Math.Sign(e.Delta)))
                    _tabWheelAccum = 0;
                _lastTabWheelMs = nowMs;

                if (nowMs - _lastTabSwitchMs < cooldownMs)
                {
                    _tabWheelAccum = 0;
                    return;
                }

                _tabWheelAccum += e.Delta;
                if (Math.Abs(_tabWheelAccum) < 100)
                    return;

                int step = _tabWheelAccum < 0 ? 1 : -1;
                _tabWheelAccum = 0;
                _lastTabSwitchMs = nowMs;

                var order = _state.Settings.PanelOrder;
                var pinned = _state.Settings.PinnedNotchWidgets;
                int baseCount = order?.Count ?? 0;
                int pinCount = pinned?.Count ?? 0;
                int total = baseCount + pinCount;
                if (total > 1)
                {
                    int curIdx = -1;
                    if (_state.ActivePanel == PanelId.Widgets && !string.IsNullOrEmpty(_state.ActivePinnedWidgetId) && pinned != null)
                    {
                        int pIdx = pinned.FindIndex(w => string.Equals(w, _state.ActivePinnedWidgetId, StringComparison.OrdinalIgnoreCase));
                        if (pIdx >= 0) curIdx = baseCount + pIdx;
                    }
                    if (curIdx < 0 && order != null)
                    {
                        curIdx = order.IndexOf(_state.ActivePanel);
                    }
                    if (curIdx < 0) curIdx = 0;

                    int nextIdx = (curIdx + step + total) % total;
                    lock (_state.SyncRoot)
                    {
                        if (nextIdx < baseCount && order != null)
                        {
                            _state.ShowCalendarInIsland = false;
                            _state.SelectPanel(order[nextIdx]);
                        }
                        else if (pinned != null && nextIdx - baseCount < pinned.Count)
                        {
                            _state.SelectPinnedWidget(pinned[nextIdx - baseCount]);
                        }
                    }
                    StartAnimTimer();
                    StepSpringsAndRender();
                    return;
                }
            }
            base.OnMouseWheel(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            NoteUserInput();
            _inPointerHandler = true;
            try { HandlePointerUp(e); }
            finally { EndPointerHandler(true); }
        }

        private void HandlePointerUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            _renderer.ClearActiveDrag();
            _shelfCandidateDrag = false;
            if (_state.DraggingWidgetSlot >= 0)
            {
                int from = _state.DraggingWidgetSlot;
                int to = _state.HoverDropWidgetSlot;
                _state.DraggingWidgetSlot = -1;
                _state.HoverDropWidgetSlot = -1;
                if (to >= 0 && to != from)
                {
                    lock (_state.SyncRoot)
                    {
                        var list = _state.Settings.IslandWidgets;
                        if (list != null && from < list.Count && to < list.Count)
                        {
                            (list[from], list[to]) = (list[to], list[from]);
                            ConfigManager.SaveAtomic(_state);
                        }
                    }
                }
                RenderIslandNow();
            }
            if (_state.PlayButtonPressed)
            {
                _state.PlayButtonPressed = false;
                StartAnimTimer();
                RenderIslandNow();
            }
            if (_pendingMusicSeek)
            {
                _pendingMusicSeek = false;
                WindowsSystemHooks.SeekMediaPosition(_state, _state.Media.PositionSec);
            }
        }

        private bool TryHandleShelfOrLauncherInteraction(MouseEventArgs e)
        {
            if (!_state.IslandOpen) return false;
            IslandTabsRenderer.ComputeCurrentIslandGeometry(_state, Width / K, out float left, out float top, out float width, out float height, out _);
            float bodyTop = top + 32.0f;
            float bodyLeft = left + 18.0f;
            float bodyW = width - 36.0f;

            if (_state.ActivePanel == PanelId.Shelf && !_state.SendToPhoneQrActive && _state.ShelfFiles.Count > 0)
            {
                int visCount = Math.Min(5, _state.ShelfFiles.Count);
                for (int i = 0; i < visCount; ++i)
                {
                    RectangleF cardRect = IslandTabsRenderer.GetShelfTileRect(bodyLeft, bodyTop, bodyW, i);
                    if (!cardRect.Contains((e.X / K), (e.Y / K))) continue;

                    // Let the top-right hover remove button handle its own click
                    var rmRect = new RectangleF(cardRect.X + cardRect.Width * 0.5f + 20.0f, cardRect.Y, 20.0f, 20.0f);
                    if (rmRect.Contains((e.X / K), (e.Y / K)) && e.Button == MouseButtons.Left) return false;

                    if (e.Button == MouseButtons.Right)
                    {
                        lock (_state.SyncRoot)
                        {
                            if (!_state.ShelfFiles[i].Selected)
                            {
                                foreach (var f in _state.ShelfFiles) f.Selected = false;
                                _state.ShelfFiles[i].Selected = true;
                            }
                        }
                        if (WindowsSystemHooks.CopyShelfSelectionToClipboard(_state))
                        {
                            lock (_state.SyncRoot)
                            {
                                _state.ToastPopupType = TopPopupType.Notice;
                                _state.ToastTitle = "Copied shelf files";
                                _state.ToastSubtitle = "Ready to paste (Ctrl+V)";
                                _state.ToastAccent = Color.FromArgb(255, 48, 209, 88);
                                _state.ToastIsReminder = false;
                                _state.ToastActive = true;
                                _state.ToastExpireMs = ConfigManager.GetTickMs() + 2500;
                            }
                            RenderIslandNow();
                        }
                        return true;
                    }
                    if (e.Button == MouseButtons.Left)
                    {
                        lock (_state.SyncRoot)
                        {
                            if ((ModifierKeys & Keys.Control) == 0 && !_state.ShelfFiles[i].Selected)
                            {
                                foreach (var f in _state.ShelfFiles) f.Selected = false;
                                _state.ShelfFiles[i].Selected = true;
                            }
                            else if ((ModifierKeys & Keys.Control) != 0)
                            {
                                _state.ShelfFiles[i].Selected = !_state.ShelfFiles[i].Selected;
                            }
                        }
                        _shelfCandidateDrag = true;
                        RenderIslandNow();
                        return true;
                    }
                }
            }
            else if (_state.ActivePanel == PanelId.Launcher)
            {
                float slotGap = 8.0f;
                float slotW = (bodyW - slotGap * 5.0f) / 6.0f;
                float slotY = bodyTop + 50.0f;
                for (int i = 0; i < 6; ++i)
                {
                    var sRect = new RectangleF(bodyLeft + i * (slotW + slotGap), slotY, slotW, 56.0f);
                    if (!sRect.Contains((e.X / K), (e.Y / K))) continue;
                    if (e.Button == MouseButtons.Right)
                    {
                        WindowsSystemHooks.ConfigureLauncherSlot(_state, i);
                        RenderIslandNow();
                        return true;
                    }
                    if (e.Button == MouseButtons.Left)
                    {
                        WindowsSystemHooks.ExecuteLauncherSlot(_state, i);
                        RenderIslandNow();
                        return true;
                    }
                }
            }
            return false;
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            StopAnimTimer();
            try { _stillClockTimer?.Stop(); _stillClockTimer?.Dispose(); } catch { }
            Win32Layered.RemoveClipboardFormatListener(Handle);
            Win32Layered.UnregisterHotKey(Handle, HK_OPEN_ISLAND);
            Win32Layered.UnregisterHotKey(Handle, HK_PLAY_PAUSE);
            Win32Layered.UnregisterHotKey(Handle, HK_MUTE_MIC);
            Win32Layered.UnregisterHotKey(Handle, HK_HIDE_ISLAND);
            Win32Layered.UnregisterHotKey(Handle, HK_SCREENSHOT);
            Win32Layered.UnregisterHotKey(Handle, HK_COLOR_PICKER);
            Win32Layered.UnregisterHotKey(Handle, HK_PHOTO_MODE);
            Win32Layered.UnregisterHotKey(Handle, HK_WALLPAPER_PK);
            Win32Layered.UnregisterHotKey(Handle, HK_RADIAL_SECRET);
            Win32Layered.UnregisterHotKey(Handle, HK_QUICK_START);
            for (int i = 0; i < 6; ++i) Win32Layered.UnregisterHotKey(Handle, HK_SLOT_BASE + i);
            WindowsToastInterceptor.Stop();
            if (_usbNotifyHandle != IntPtr.Zero)
            {
                try { UnregisterDeviceNotification(_usbNotifyHandle); } catch { }
                _usbNotifyHandle = IntPtr.Zero;
            }

            _quickStart?.Close();
            _quickStart?.Dispose();
            _easySnap?.Dispose();
            _quickLook?.Close();
            _quickLook?.Dispose();
            _radialHook?.Dispose();
            _radialConverter?.Close();
            _radialConverter?.Dispose();
            _wallpaperPicker?.Close();
            _wallpaperPicker?.Dispose();
            WindowsSystemHooks.Shutdown(_state);
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            AuxiliaryWindows.CloseAll(_state);
            ConfigManager.SaveAtomic(_state);
            _onboardingWindow?.Close();
            _onboardingWindow?.Dispose();
            _settingsWindow?.Close();
            _settingsWindow?.Dispose();
            _vsyncDisposed = true;
            try { _vsyncWake.Set(); _vsyncFrameDone.Set(); } catch { }
            try { _vsyncThread?.Join(60); } catch { }
            try { _vsyncWake.Dispose(); } catch { }
            try { _vsyncFrameDone.Dispose(); } catch { }
            _renderer.Dispose();
            base.OnFormClosed(e);
        }

        [DllImport("shell32.dll")]
        private static extern void DragAcceptFiles(IntPtr hWnd, bool fAccept);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern uint DragQueryFileW(IntPtr hDrop, uint iFile, StringBuilder lpszFile, int cch);

        [DllImport("shell32.dll")]
        private static extern void DragFinish(IntPtr hDrop);
    }
}
