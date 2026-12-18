using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using RustPixel.Accessibility;
using RustPixel.Core;
using RustPixel.Rendering;
using RustPixel.Services;

namespace RustPixel.UI
{
    public sealed partial class SettingsWindow : Form
    {
        protected override AccessibleObject CreateAccessibilityInstance() =>
            new GlassFormAccessibleObject(this, Text, () => _renderer.HitRegions,
                () => _focusId, () => _uiScale, RequestKeyboardFocusFromAccessibility);

        private void RequestKeyboardFocusFromAccessibility(string id)
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action(() => SetKeyboardFocus(id, true))); } catch { }
                return;
            }
            SetKeyboardFocus(id, true);
        }

        private void SetKeyboardFocus(string id, bool fromKeyboard)
        {
            HitRegion region = _renderer.FindRegion(id);
            _focusId = KeyboardFocus.IsFocusable(region) ? region.Id : "";
            _focusVisible = _focusId.Length > 0 && fromKeyboard;
            if (_focusId.Length > 0)
            {
                _searchFocused = false;
                _cfgFocus = 0;
                _cfgRenameIdx = -1;
                try { Focus(); } catch { }
            }
            if (!IsDisposed && Visible) RenderNow();
        }

        private void SetFocusFromKeyboard(string id)
        {
            _focusId = id ?? "";
            _focusVisible = _focusId.Length > 0;
            if (_focusId.Length > 0 || _searchFocused)
            {
                // Moving keyboard focus away from the search caret stops text capture
                // so Enter/Space act on the focused control instead of the query.
                if (_focusId.Length > 0) _searchFocused = false;
            }
            _lastAnimMs = Environment.TickCount64;
            if (!_animTimer.Enabled && Visible) _animTimer.Start();
            RequestRender();
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            _suppressActivationKeyPress = false;
            // A Configs text field takes the keys while it has focus.
            if (_cfgFocus != 0 && _state.ActiveSettingsCat == SettingsCategory.Configs)
            {
                if (e.Control && e.KeyCode == Keys.V)
                {
                    try
                    {
                        if (Clipboard.ContainsText())
                        {
                            string clip = Clipboard.GetText() ?? "";
                            if (_cfgFocus == 1) _cfgName = (clip.Length > 28 ? clip.Substring(0, 28) : clip).TrimStart();
                            else if (_cfgFocus == 2) _cfgPaste = clip.Length > Configs.MaxTextLength ? clip.Substring(0, Configs.MaxTextLength) : clip;
                            else if (_cfgFocus == 3) _cfgRenameText = (clip.Length > 28 ? clip.Substring(0, 28) : clip).TrimStart();
                            RequestRender();
                        }
                    }
                    catch { }
                    e.Handled = true;
                    return;
                }
                if (e.KeyCode == Keys.Back)
                {
                    if (_cfgFocus == 1 && _cfgName.Length > 0) _cfgName = _cfgName.Substring(0, _cfgName.Length - 1);
                    else if (_cfgFocus == 2 && _cfgPaste.Length > 0) _cfgPaste = _cfgPaste.Substring(0, _cfgPaste.Length - 1);
                    else if (_cfgFocus == 3 && _cfgRenameText.Length > 0) _cfgRenameText = _cfgRenameText.Substring(0, _cfgRenameText.Length - 1);
                    RequestRender();
                    e.Handled = true;
                    return;
                }
                if (e.KeyCode == Keys.Enter)
                {
                    if (_cfgFocus == 3) CommitRename();
                    else if (_cfgFocus == 2) AddProfileFromFields();
                    else { _cfgFocus = 0; RequestRender(); }
                    e.Handled = true;
                    return;
                }
                if (e.KeyCode == Keys.Escape)
                {
                    _cfgFocus = 0;
                    _cfgRenameIdx = -1;
                    RequestRender();
                    e.Handled = true;
                    return;
                }
            }
            if (_recordingShortcutIdx < 0 && _cfgFocus == 0 && !_searchFocused && _maxScroll > 1.0f)
            {
                float pageTop = _state.ActiveSettingsCat == SettingsCategory.Appearance ? 272.0f : ViewTop;
                float page = Math.Max(120.0f, LogicalHeight - ViewBottomPad - pageTop);
                bool scrolled = true;
                switch (e.KeyCode)
                {
                    case Keys.PageDown: _scrollTarget = Math.Clamp(_scrollTarget + page, 0.0f, _maxScroll); break;
                    case Keys.PageUp: _scrollTarget = Math.Clamp(_scrollTarget - page, 0.0f, _maxScroll); break;
                    case Keys.Home: _scrollTarget = 0.0f; break;
                    case Keys.End: _scrollTarget = _maxScroll; break;
                    default: scrolled = false; break;
                }
                if (scrolled)
                {
                    _lastAnimMs = Environment.TickCount64;
                    if (!_animTimer.Enabled) _animTimer.Start();
                    e.Handled = true;
                    return;
                }
            }
            if (_recordingShortcutIdx >= 0)
            {
                if (e.KeyCode == Keys.Escape)
                {
                    _recordingShortcutIdx = -1;
                    RequestRender();
                    e.Handled = true;
                    return;
                }
                if (e.KeyCode == Keys.ControlKey || e.KeyCode == Keys.Menu || e.KeyCode == Keys.ShiftKey ||
                    e.KeyCode == Keys.LControlKey || e.KeyCode == Keys.RControlKey ||
                    e.KeyCode == Keys.LShiftKey || e.KeyCode == Keys.RShiftKey ||
                    e.KeyCode == Keys.LMenu || e.KeyCode == Keys.RMenu ||
                    e.KeyCode == Keys.LWin || e.KeyCode == Keys.RWin)
                {
                    e.Handled = true;
                    return;
                }
                var parts = new List<string>();
                if (e.Control) parts.Add("Ctrl");
                if (e.Alt) parts.Add("Alt");
                if (e.Shift) parts.Add("Shift");
                parts.Add(e.KeyCode.ToString());
                string combo = string.Join("+", parts);
                int idx = _recordingShortcutIdx;
                _recordingShortcutIdx = -1;
                SetShortcutValue(idx, combo);
                RequestRender();
                e.Handled = true;
                return;
            }
            // Keyboard navigation over the painted hit regions. Typing still goes to
            // search (and text fields keep their keys); Tab moves a visible focus
            // ring, Enter/Space invoke, Left/Right adjust sliders, arrows move.
            if (_recordingShortcutIdx < 0 && _cfgFocus == 0)
            {
                if (e.KeyCode == Keys.Tab && !e.Control && !e.Alt)
                {
                    string next = KeyboardFocus.Move(_focusId, _renderer.HitRegions, !e.Shift);
                    if (next.Length > 0)
                    {
                        SetFocusFromKeyboard(next);
                        e.Handled = true;
                        e.SuppressKeyPress = true;
                        return;
                    }
                }
                if ((e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) &&
                    _focusId.Length > 0 && !_searchFocused)
                {
                    HitRegion focused = _renderer.FindRegion(_focusId);
                    if (focused != null && focused.OnClick != null)
                    {
                        _focusVisible = true;
                        if (e.KeyCode == Keys.Space) _suppressActivationKeyPress = true;
                        try { _renderer.InvokeRegion(_focusId); } catch { }
                        e.Handled = true;
                        e.SuppressKeyPress = true;
                        _lastAnimMs = Environment.TickCount64;
                        if (!_animTimer.Enabled) _animTimer.Start();
                        RequestRender();
                        return;
                    }
                }
                if ((e.KeyCode == Keys.Left || e.KeyCode == Keys.Right || e.KeyCode == Keys.Up || e.KeyCode == Keys.Down) &&
                    _focusId.Length > 0 && !_searchFocused)
                {
                    HitRegion focused = _renderer.FindRegion(_focusId);
                    bool handledArrow = false;
                    if (focused?.OnDrag != null)
                    {
                        bool horizontal = e.KeyCode == Keys.Left || e.KeyCode == Keys.Right;
                        bool vertical = e.KeyCode == Keys.Up || e.KeyCode == Keys.Down;
                        if (horizontal || (vertical && focused.VerticalDrag))
                        {
                            float step = e.Control ? 0.10f : 0.05f;
                            int dir = (e.KeyCode == Keys.Right || e.KeyCode == Keys.Down) ? 1 : -1;
                            handledArrow = _renderer.AdjustRegionSlider(_focusId, dir, step);
                            if (handledArrow) _focusVisible = true;
                        }
                    }
                    else
                    {
                        int dx = e.KeyCode == Keys.Left ? -1 : e.KeyCode == Keys.Right ? 1 : 0;
                        int dy = e.KeyCode == Keys.Up ? -1 : e.KeyCode == Keys.Down ? 1 : 0;
                        string next = KeyboardFocus.Directional(_focusId, _renderer.HitRegions, dx, dy);
                        if (next.Length > 0)
                        {
                            SetFocusFromKeyboard(next);
                            handledArrow = true;
                        }
                    }
                    if (handledArrow)
                    {
                        e.Handled = true;
                        e.SuppressKeyPress = true;
                        _lastAnimMs = Environment.TickCount64;
                        if (!_animTimer.Enabled) _animTimer.Start();
                        RequestRender();
                        return;
                    }
                }
            }
            if (e.KeyCode == Keys.Escape)
            {
                if (_focusVisible && _focusId.Length > 0 && string.IsNullOrEmpty(_state.SettingsSearchQuery))
                {
                    _focusId = "";
                    _focusVisible = false;
                    RequestRender();
                    e.Handled = true;
                    return;
                }
                if (!string.IsNullOrEmpty(_state.SettingsSearchQuery))
                {
                    _state.SettingsSearchQuery = "";
                    _searchFocused = false;
                    _lastAnimMs = Environment.TickCount64;
                    if (!_animTimer.Enabled) _animTimer.Start();
                    RequestRender();
                }
                else
                {
                    _searchFocused = false;
                    _focusId = "";
                    _focusVisible = false;
                    DismissWithSwallow();
                }
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Back && !string.IsNullOrEmpty(_state.SettingsSearchQuery))
            {
                _searchFocused = true;
                _lastSearchKeystrokeMs = Environment.TickCount64;
                _lastAnimMs = _lastSearchKeystrokeMs;
                if (!_animTimer.Enabled) _animTimer.Start();
                _state.SettingsSearchQuery = _state.SettingsSearchQuery.Substring(0, _state.SettingsSearchQuery.Length - 1);
                _scrollTarget = 0.0f;
                _scrollShown = 0.0f;
                RequestRender();
                e.Handled = true;
            }
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            base.OnKeyPress(e);
            if (_suppressActivationKeyPress)
            {
                _suppressActivationKeyPress = false;
                e.Handled = true;
                return;
            }
            if (char.IsControl(e.KeyChar)) return;
            // Space on a focused button is an activation, not the first character
            // of a search query.
            if (e.KeyChar == ' ' && _focusVisible && _focusId.Length > 0 && !_searchFocused)
            {
                e.Handled = true;
                return;
            }
            if (_cfgFocus != 0 && _state.ActiveSettingsCat == SettingsCategory.Configs)
            {
                if (_cfgFocus == 1 && _cfgName.Length < 28) _cfgName += e.KeyChar;
                else if (_cfgFocus == 2 && _cfgPaste.Length < Configs.MaxTextLength) _cfgPaste += e.KeyChar;
                else if (_cfgFocus == 3 && _cfgRenameText.Length < 28) _cfgRenameText += e.KeyChar;
                RequestRender();
                e.Handled = true;
                return;
            }
            if (_state.SettingsSearchQuery.Length >= 24) return;
            // Typing anywhere in Settings goes to search. Showing the focused pulse
            // makes that keyboard capture obvious instead of silently filtering.
            _focusId = "";
            _focusVisible = false;
            _searchFocused = true;
            _lastSearchPaintMs = 0;
            _lastSearchKeystrokeMs = Environment.TickCount64;
            _lastAnimMs = _lastSearchKeystrokeMs;
            if (!_animTimer.Enabled) _animTimer.Start();
            _state.SettingsSearchQuery += e.KeyChar;
            _scrollTarget = 0.0f;
            _scrollShown = 0.0f;
            RequestRender();
            e.Handled = true;
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (_versionDropdownOpen && _state.ActiveSettingsCat == SettingsCategory.About)
            {
                _versionDropdownStart += e.Delta > 0 ? -1 : 1;
                int maxStart = Math.Max(0, AutoUpdater.Releases.Count - 8);
                _versionDropdownStart = Math.Clamp(_versionDropdownStart, 0, maxStart);
                RequestRender();
                return;
            }
            float delta = -(e.Delta / 120.0f) * 72.0f;
            if (_state.Settings.ReverseScrolling) delta = -delta;
            _scrollTarget = Math.Clamp(_scrollTarget + delta, 0.0f, Math.Max(0.0f, _maxScroll));
            if (!_animTimer.Enabled)
            {
                _lastAnimMs = Environment.TickCount64;
                _animTimer.Start();
            }
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            float lx = e.X / _uiScale;
            float ly = e.Y / _uiScale;
            _mouseX = lx;
            _mouseY = ly;
            if (e.Button == MouseButtons.Left)
            {
                HitRegion hit = _renderer.FindRegion(_renderer.HoverId(lx, ly));
                _focusId = KeyboardFocus.IsFocusable(hit) ? hit.Id : "";
                _focusVisible = false;
            }
            // A click outside a Configs field lets the field go.
            if (_cfgFocus != 0)
            {
                bool inField = _cfgNameRect.Contains(lx, ly) || _cfgPasteRect.Contains(lx, ly);
                if (!inField)
                {
                    foreach (var rowRect in _cfgProfileRects)
                        if (rowRect.Contains(lx, ly)) { inField = _cfgFocus == 3; break; }
                }
                if (!inField)
                {
                    _cfgFocus = 0;
                    _cfgRenameIdx = -1;
                    RequestRender();
                }
            }
            if (e.Button == MouseButtons.Left && _searchFocused &&
                !SearchFieldRect.Contains(lx, ly))
            {
                _searchFocused = false;
                _lastAnimMs = Environment.TickCount64;
                if (!_animTimer.Enabled) _animTimer.Start();
                RequestRender();
            }
            if (e.Button == MouseButtons.Left && e.Clicks >= 2 &&
                ly < TopBarHeight && lx < LogicalWidth - 74)
            {
                ToggleMaximize();
                return;
            }
            bool handled = false;
            if (e.Button == MouseButtons.Right && _state.ActiveSettingsCat == SettingsCategory.Widgets)
            {
                string hId = _renderer.HoverId(lx, ly);
                if (!string.IsNullOrEmpty(hId) && hId.StartsWith("wcard-", StringComparison.Ordinal))
                {
                    string wid = hId.Substring(6);
                    _state.TogglePinnedNotchWidget(wid);
                    NotifyChanged();
                    RenderNow();
                    return;
                }
            }
            if (e.Button == MouseButtons.Left && _state.ActiveSettingsCat == SettingsCategory.Widgets)
            {
                if (!_wheelRect.IsEmpty)
                {
                    float cx = _wheelRect.X + _wheelRect.Width * 0.5f;
                    float cy = _wheelRect.Y + _wheelRect.Height * 0.5f;
                    float r = _wheelRect.Width * 0.5f + 4.0f;
                    if ((lx - cx) * (lx - cx) + (ly - cy) * (ly - cy) <= r * r)
                    {
                        _draggingWheel = true;
                        Capture = true;
                        UpdateWheelFromPoint(lx, ly);
                        RenderNow();
                        return;
                    }
                }
                if (!_valBarRect.IsEmpty && lx >= _valBarRect.X - 6 && lx <= _valBarRect.Right + 6 && ly >= _valBarRect.Y - 8 && ly <= _valBarRect.Bottom + 8)
                {
                    _draggingValBar = true;
                    Capture = true;
                    UpdateValBarFromPoint(lx);
                    RenderNow();
                    return;
                }
            }
            if (e.Button == MouseButtons.Left && _state.ActiveSettingsCat == SettingsCategory.Island)
            {
                // Pick up an enabled Notch Module by its 6-dot grip handle (or row body outside buttons)
                foreach (var slot in _moduleDragSlots)
                {
                    var dragZone = new RectangleF(slot.RowRect.X, slot.RowRect.Y, slot.RowRect.Width - 124.0f, slot.RowRect.Height);
                    if (dragZone.Contains(lx, ly))
                    {
                        _dragModulePid = slot.Pid;
                        _dragModuleOffsetY = ly - slot.RowRect.Y;
                        _dragModuleCurY = slot.RowRect.Y;
                        _dragModuleTargetY = slot.RowRect.Y;
                        _dragModuleName = slot.Name;
                        _dragModuleSub = slot.Sub;
                        Capture = true;
                        Cursor = Cursors.SizeNS;
                        _lastAnimMs = Environment.TickCount64;
                        if (!_animTimer.Enabled) _animTimer.Start();
                        RenderNow();
                        return;
                    }
                }
            }
            try { handled = _renderer.DispatchClick(lx, ly); }
            catch { /* never let a control action crash the window */ }
            if (handled)
            {
                _lastAnimMs = Environment.TickCount64;
                _animTimer.Start();
                if (Visible) RenderNow();
                return;
            }
            if (_versionDropdownOpen)
            {
                _versionDropdownOpen = false;
                RenderNow();
                return;
            }
            if (_langDropdownOpen)
            {
                _langDropdownOpen = false;
                RenderNow();
                return;
            }
            if (e.Button == MouseButtons.Left && !_maximized && ly < TopBarHeight && lx < LogicalWidth - 74)
            {
                Point pt = Cursor.Position;
                _dragOffX = pt.X - Left;
                _dragOffY = pt.Y - Top;
                _draggingTitlebar = true;
                Capture = true;
            }
        }

        private long _lastHoverPaintMs = 0;

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            float lx = e.X / _uiScale;
            float ly = e.Y / _uiScale;
            _mouseX = lx;
            _mouseY = ly;
            if (_draggingTitlebar)
            {
                if ((e.Button & MouseButtons.Left) == 0 || (Control.MouseButtons & MouseButtons.Left) == 0)
                {
                    _draggingTitlebar = false;
                    if (Capture) Capture = false;
                    _bgCacheBounds = Rectangle.Empty;
                    RequestRender();
                    return;
                }
                Point pt = Cursor.Position;
                Location = new Point(pt.X - _dragOffX, pt.Y - _dragOffY);
                OnTitleDragMoved();
                return;
            }
            long now = Environment.TickCount64;
            if (_draggingWheel)
            {
                if ((e.Button & MouseButtons.Left) == 0 || (Control.MouseButtons & MouseButtons.Left) == 0)
                {
                    _draggingWheel = false;
                    if (Capture) Capture = false;
                    return;
                }
                UpdateWheelFromPoint(lx, ly);
                if (now - _lastHoverPaintMs >= 16) { _lastHoverPaintMs = now; RenderNow(); }
                return;
            }
            if (_draggingValBar)
            {
                if ((e.Button & MouseButtons.Left) == 0 || (Control.MouseButtons & MouseButtons.Left) == 0)
                {
                    _draggingValBar = false;
                    if (Capture) Capture = false;
                    return;
                }
                UpdateValBarFromPoint(lx);
                if (now - _lastHoverPaintMs >= 16) { _lastHoverPaintMs = now; RenderNow(); }
                return;
            }
            if (_dragModulePid.HasValue)
            {
                if ((e.Button & MouseButtons.Left) == 0 || (Control.MouseButtons & MouseButtons.Left) == 0)
                {
                    _dragModulePid = null;
                    Cursor = Cursors.Default;
                    if (Capture) Capture = false;
                    NotifyChanged();
                    RenderNow();
                    return;
                }
                _dragModuleTargetY = ly - _dragModuleOffsetY;
                float dragMidY = _dragModuleTargetY + 26.0f;
                var order = _state.Settings.PanelOrder;
                int curPos = order.IndexOf(_dragModulePid.Value);
                if (curPos >= 0)
                {
                    int targetPos = curPos;
                    foreach (var slot in _moduleDragSlots)
                    {
                        float slotMid = slot.RowRect.Y + slot.RowRect.Height * 0.5f;
                        if (dragMidY < slotMid && slot.OrderPos < targetPos)
                            targetPos = slot.OrderPos;
                        else if (dragMidY > slotMid && slot.OrderPos > targetPos)
                            targetPos = slot.OrderPos;
                    }
                    if (targetPos != curPos && targetPos >= 0 && targetPos < order.Count)
                    {
                        PanelId movedPid = order[curPos];
                        order.RemoveAt(curPos);
                        order.Insert(targetPos, movedPid);
                        _onSettingsChanged?.Invoke();
                    }
                }
                if (now - _lastHoverPaintMs >= 16)
                {
                    _lastHoverPaintMs = now;
                    if (!_animTimer.Enabled) { _lastAnimMs = now; _animTimer.Start(); }
                    RenderNow();
                }
                return;
            }
            bool draggingControl = (e.Button & MouseButtons.Left) != 0;
            if (draggingControl)
            {
                try { _renderer.DispatchDrag(lx, ly); }
                catch { }
                if (now - _lastHoverPaintMs >= 16)
                {
                    _lastHoverPaintMs = now;
                    _lastAnimMs = now;
                    if (!_animTimer.Enabled) _animTimer.Start();
                    RenderNow();
                }
                return;
            }
            // Hover only: let the 60fps animation timer drive smooth hover easing
            // instead of double-rendering synchronously on every mouse move event.
            if (now - _lastHoverPaintMs >= 32)
            {
                _lastHoverPaintMs = now;
                if (!_animTimer.Enabled)
                {
                    _lastAnimMs = now;
                    _animTimer.Start();
                }
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            _renderer.ClearActiveDrag();
            bool wasDraggingTitle = _draggingTitlebar;
            bool wasDraggingMod = _dragModulePid.HasValue;
            _draggingTitlebar = false;
            _draggingWheel = false;
            _draggingValBar = false;
            _dragModulePid = null;
            Cursor = Cursors.Default;
            Capture = false;
            if (wasDraggingMod)
            {
                NotifyChanged();
                RenderNow();
            }
            if (wasDraggingTitle && !_maximized)
            {
                if (Width >= 600 && Height >= 400) _normalBounds = Bounds;
                _bgCacheBounds = Rectangle.Empty;
                RequestRender();
            }
        }
    }
}
