using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using RustPixel.Accessibility;
using RustPixel.Core;
using RustPixel.Rendering;

namespace RustPixel.UI
{
    /// <summary>
    /// Shared Liquid Glass surface for the remaining modal dialogs (GitHub/AI text
    /// prompts, Discord setup wizard, Stocks). Paints the themed rounded shell and
    /// buttons with LiquidGlassRenderer, hosts native TextBox children for real text
    /// editing, and exposes painted controls through hit regions, keyboard focus and
    /// the GlassFormAccessibleObject tree.
    /// </summary>
    public abstract class GlassDialogForm : Form
    {
        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateRoundRectRgn(int l, int t, int r, int b, int w, int h);
        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        protected const float HeaderHeight = 78.0f;
        protected const float CornerRadius = 22.0f;

        protected readonly GlobalAppState State;
        protected readonly LiquidGlassRenderer Renderer = new();
        protected ThemeSpec Theme { get; private set; } = ThemeSpec.Get(SurfaceTheme.LiquidGlass);

        private readonly string _title;
        private readonly string _subtitle;
        private readonly List<TextBox> _inputs = new();
        private readonly List<RectangleF> _inputWells = new();
        private Bitmap _frame;
        private int _hoverX = -999;
        private int _hoverY = -999;
        private string _hoverId = "";
        private bool _dragging;
        private Point _dragStartScreen;
        private Point _dragStartForm;
        private string _focusId = "";
        private bool _focusVisible;

        internal string FocusedHitId => _focusId;

        protected GlassDialogForm(GlobalAppState state, string title, string subtitle, int width, int height)
        {
            State = state ?? GlobalAppState.Instance;
            _title = title ?? "";
            _subtitle = subtitle ?? "";

            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = true;
            TopMost = true;
            MaximizeBox = false;
            MinimizeBox = false;
            KeyPreview = true;
            AutoScaleMode = AutoScaleMode.None;
            Icon = BrandLogo.WindowIcon();
            Text = Localization.T(_title);
            AccessibleName = Text;
            BackColor = ResolveSurfaceColor(ThemeSpec.Get(State.Settings.Theme));
            ClientSize = new Size(width, height);

            Screen scr = Screen.FromPoint(Cursor.Position);
            Rectangle wa = scr?.WorkingArea ?? Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Left + (wa.Width - width) / 2, wa.Top + (wa.Height - height) / 2);
        }

        // ---- Painted shell -------------------------------------------------

        private static Color ResolveSurfaceColor(ThemeSpec theme)
        {
            if (theme.IsLight) return Color.FromArgb(255, 246, 246, 249);
            if (theme.IsGlass)
            {
                return theme.Name.StartsWith("Candy", StringComparison.OrdinalIgnoreCase)
                    ? Color.FromArgb(255, 38, 20, 40)
                    : Color.FromArgb(255, 16, 17, 22);
            }
            return Color.FromArgb(255, theme.Fill.R, theme.Fill.G, theme.Fill.B);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            Keys key = keyData & Keys.KeyCode;
            bool ctrl = (keyData & Keys.Control) == Keys.Control;
            bool alt = (keyData & Keys.Alt) == Keys.Alt;
            bool shift = (keyData & Keys.Shift) == Keys.Shift;
            if (key == Keys.Tab && !ctrl && !alt)
            {
                MoveFocus(!shift);
                return true;
            }
            if (key == Keys.Escape && !ctrl && !alt)
            {
                OnCancelAction();
                return true;
            }
            if (key == Keys.Enter && !alt)
            {
                bool multiline = ActiveControl is TextBox tb && tb.Multiline;
                if (!multiline || ctrl)
                {
                    OnPrimaryAction();
                    return true;
                }
                return false;
            }
            if (key == Keys.Space && !ctrl && !alt && _focusId.Length > 0 && !_focusId.StartsWith("input:", StringComparison.Ordinal))
            {
                HitRegion focused = Renderer.FindRegion(_focusId);
                if (focused != null && focused.OnClick != null)
                {
                    focused.OnClick();
                    return true;
                }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            Keys key = e.KeyCode;
            if (key == Keys.Escape && !e.Control && !e.Alt)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                OnCancelAction();
                return;
            }
            if (key == Keys.Tab && !e.Control && !e.Alt)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                MoveFocus(!e.Shift);
                return;
            }
            if (key == Keys.Enter && !e.Alt)
            {
                bool multiline = ActiveControl is TextBox tb && tb.Multiline;
                if (!multiline || e.Control)
                {
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                    OnPrimaryAction();
                    return;
                }
            }
            base.OnKeyDown(e);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                IntPtr hrgn = CreateRoundRectRgn(0, 0, Width + 1, Height + 1,
                    (int)MathF.Round(CornerRadius * 2.0f), (int)MathF.Round(CornerRadius * 2.0f));
                if (hrgn != IntPtr.Zero)
                {
                    Region = Region.FromHrgn(hrgn);
                    DeleteObject(hrgn);
                }
            }
            catch { }
            RenderNow();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            try { Win32Layered.SetForegroundWindow(Handle); } catch { }
            BringToFront();
            Activate();
            RenderNow();
            FocusFirstStop();
        }

        protected override AccessibleObject CreateAccessibilityInstance() =>
            new GlassFormAccessibleObject(this, Text, () => Renderer.HitRegions, () => _focusId, () => 1.0f, RequestKeyboardFocusFromAccessibility);

        private void RequestKeyboardFocusFromAccessibility(string id)
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action(() => RequestKeyboardFocusFromAccessibility(id))); } catch { }
                return;
            }
            HitRegion region = Renderer.FindRegion(id);
            _focusId = KeyboardFocus.IsFocusable(region) ? region.Id : "";
            _focusVisible = _focusId.Length > 0;
            RenderNow();
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            // The painted frame covers the whole rounded window; no theme flicker.
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            if (_frame != null && _frame.Width == Width && _frame.Height == Height)
                e.Graphics.DrawImage(_frame, new Rectangle(0, 0, Width, Height), new Rectangle(0, 0, Width, Height), GraphicsUnit.Pixel);
        }

        public void RenderNow()
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (!Renderer.BeginLayeredFrame(Width, Height, 1.0f)) return;
            Renderer.ClearHitRegions();
            Theme = ThemeSpec.Get(State.Settings.Theme);
            BackColor = ResolveSurfaceColor(Theme);
            StyleInputs();

            DrawShell();
            PaintBody();
            DrawFocusRing();

            if (_frame == null || _frame.Width != Width || _frame.Height != Height)
            {
                _frame?.Dispose();
                _frame = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
                _frame.SetResolution(96.0f, 96.0f);
            }
            Renderer.CopySurfaceTo(_frame);
            Invalidate();
        }

        private void DrawShell()
        {
            var fill = new RectangleF(0, 0, Width, Height);
            Renderer.FillRoundedRect(fill, CornerRadius, BackColor);
            var edge = new RectangleF(0.5f, 0.5f, Width - 1.0f, Height - 1.0f);
            Color borderCol = Theme.IsLight
                ? Color.FromArgb(42, 18, 18, 22)
                : Color.FromArgb(54, 255, 255, 255);
            Renderer.DrawRoundedRect(edge, CornerRadius, borderCol, 1.2f);

            BrandLogo.Draw(Renderer.G, new RectangleF(24, 22, 30, 30));
            Renderer.DrawTextStr(_title, new RectangleF(64, 17, Width - 64 - 56, 25), 15.0f, true, Theme.TextPrimary);
            if (!string.IsNullOrWhiteSpace(_subtitle))
                Renderer.DrawTextStr(_subtitle, new RectangleF(64, 41, Width - 64 - 56, 19), 9.6f, false, Theme.TextMuted);

            var closeRect = new RectangleF(Width - 46, 20, 28, 28);
            bool closeHov = closeRect.Contains(_hoverX, _hoverY);
            Renderer.FillRoundedRect(closeRect, 14.0f,
                Color.FromArgb(closeHov ? 44 : 20, Theme.TextPrimary.R, Theme.TextPrimary.G, Theme.TextPrimary.B));
            Renderer.DrawLucideIcon("x", closeRect.X + 14, closeRect.Y + 14, 13.0f, Theme.TextPrimary, 1.8f);
            Renderer.AddHitRegion("dlg-close", closeRect, OnCancelAction, accessibleName: Localization.T("Close"),
                accessibleRole: AccessibleRole.PushButton);

            Renderer.DrawLine(20, HeaderHeight, Width - 20, HeaderHeight, borderCol, 1.0f);
        }

        private void DrawFocusRing()
        {
            if (!_focusVisible || _focusId.Length == 0) return;
            HitRegion focused = Renderer.FindRegion(_focusId);
            if (focused != null && KeyboardFocus.IsFocusable(focused))
                Renderer.DrawFocusRing(focused.Rect, Theme.Accent, Theme.IsLight);
        }

        protected virtual void PaintBody() { }

        protected void DrawButton(string id, RectangleF rect, string text, bool primary, Action onClick, string accessibleName = null)
        {
            bool hov = rect.Contains(_hoverX, _hoverY);
            float radius = Math.Min(12.0f, rect.Height * 0.5f);
            Color accent = Theme.Accent;
            if (primary)
            {
                Renderer.FillRoundedRect(rect, radius, Color.FromArgb(hov ? 255 : 232, accent.R, accent.G, accent.B));
                Renderer.DrawTextStr(text, rect, 10.8f, true, ThemeSpec.AdaptiveInkForBackground(accent), hAlign: StringAlignment.Center);
            }
            else
            {
                Renderer.FillRoundedRect(rect, radius, Theme.IsLight
                    ? Color.FromArgb(hov ? 30 : 14, 18, 18, 22)
                    : Color.FromArgb(hov ? 36 : 16, 255, 255, 255));
                Renderer.DrawRoundedRect(rect, radius, Theme.IsLight
                    ? Color.FromArgb(42, 18, 18, 22)
                    : Color.FromArgb(42, 255, 255, 255), 1.0f);
                Renderer.DrawTextStr(text, rect, 10.8f, true, Theme.TextPrimary, hAlign: StringAlignment.Center);
            }
            Renderer.AddHitRegion(id, rect, onClick, accessibleName: Localization.T(accessibleName ?? text),
                accessibleRole: AccessibleRole.PushButton);
        }

        // ---- Native text inputs -------------------------------------------

        protected TextBox AddInput(RectangleF well, string initial = "", bool secret = false, bool multiline = false,
            string placeholder = null, bool mono = false)
        {
            int index = _inputs.Count;
            float textScale = Math.Clamp(State.Settings.TextScale, 0.85f, 1.5f);
            var tb = new TextBox
            {
                BorderStyle = BorderStyle.None,
                Font = UiFonts.Get((mono ? 10.5f : 11.0f) * textScale, false, mono),
                Multiline = multiline,
                WordWrap = multiline,
                AcceptsReturn = multiline,
                ScrollBars = multiline ? ScrollBars.Vertical : ScrollBars.None,
                TabStop = true,
                ShortcutsEnabled = true,
                UseSystemPasswordChar = secret,
                PlaceholderText = placeholder ?? "",
                Text = initial ?? ""
            };

            if (multiline)
            {
                tb.Bounds = new Rectangle(
                    (int)MathF.Round(well.X) + 12,
                    (int)MathF.Round(well.Y) + 10,
                    Math.Max(20, (int)MathF.Round(well.Width) - 24),
                    Math.Max(20, (int)MathF.Round(well.Height) - 20));
            }
            else
            {
                tb.Height = tb.PreferredHeight;
                int x = (int)MathF.Round(well.X) + 12;
                int w = Math.Max(20, (int)MathF.Round(well.Width) - 24);
                int y = (int)MathF.Round(well.Y + (well.Height - tb.Height) / 2.0f);
                tb.Bounds = new Rectangle(x, y, w, tb.Height);
            }

            tb.GotFocus += (_, _) =>
            {
                _focusId = "input:" + index;
                _focusVisible = false;
                RenderNow();
            };
            tb.LostFocus += (_, _) => RenderNow();

            _inputs.Add(tb);
            _inputWells.Add(well);
            Controls.Add(tb);
            StyleInputs();
            return tb;
        }

        private void StyleInputs()
        {
            Color wellBg = Theme.IsLight ? Color.FromArgb(255, 255, 255, 255) : Color.FromArgb(255, 22, 24, 31);
            Color fg = Theme.IsLight ? Color.FromArgb(255, 20, 20, 24) : Color.FromArgb(255, 240, 239, 235);
            foreach (TextBox tb in _inputs)
            {
                tb.BackColor = wellBg;
                tb.ForeColor = fg;
            }
        }

        protected void DrawInputWell(RectangleF well, bool focused)
        {
            float radius = 10.0f;
            Color bg = Theme.IsLight ? Color.FromArgb(255, 255, 255, 255) : Color.FromArgb(255, 22, 24, 31);
            Color border = focused
                ? Theme.Accent
                : (Theme.IsLight ? Color.FromArgb(50, 18, 18, 22) : Color.FromArgb(50, 255, 255, 255));
            Renderer.FillRoundedRect(well, radius, bg);
            Renderer.DrawRoundedRect(well, radius, border, focused ? 2.0f : 1.0f);
        }

        protected void DrawFieldLabel(string text, RectangleF rect)
        {
            Renderer.DrawTextStr(text, rect, 9.6f, true, Theme.TextMuted, vAlign: StringAlignment.Near);
        }

        // ---- Actions / focus ----------------------------------------------

        protected virtual void OnPrimaryAction() { }

        protected virtual void OnCancelAction()
        {
            if (IsDisposed) return;
            DialogResult = DialogResult.Cancel;
            Close();
        }

        private List<string> FocusStops()
        {
            var stops = new List<string>();
            for (int i = 0; i < _inputs.Count; ++i) stops.Add("input:" + i);
            foreach (HitRegion region in Renderer.HitRegions)
            {
                if (region == null || !KeyboardFocus.IsFocusable(region)) continue;
                if (region.Id == "dlg-close" || stops.Contains(region.Id)) continue;
                stops.Add(region.Id);
            }
            return stops;
        }

        private void MoveFocus(bool forward)
        {
            List<string> stops = FocusStops();
            if (stops.Count == 0) return;
            int idx = stops.IndexOf(_focusId);
            int next = idx < 0
                ? (forward ? 0 : stops.Count - 1)
                : (idx + (forward ? 1 : -1) + stops.Count) % stops.Count;
            FocusStop(stops[next]);
        }

        private void FocusFirstStop()
        {
            List<string> stops = FocusStops();
            if (stops.Count > 0) FocusStop(stops[0]);
        }

        private void FocusStop(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            if (id.StartsWith("input:", StringComparison.Ordinal))
            {
                if (!int.TryParse(id.Substring(6), out int index) || index < 0 || index >= _inputs.Count) return;
                _focusId = id;
                _focusVisible = false;
                _inputs[index].Focus();
                _inputs[index].SelectAll();
            }
            else
            {
                _focusId = id;
                _focusVisible = true;
                ActiveControl = null;
                if (!Focused) Focus();
            }
            RenderNow();
        }

        // ---- Mouse --------------------------------------------------------

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || IsDisposed) return;

            for (int i = 0; i < _inputs.Count; ++i)
            {
                if (_inputWells[i].Contains(e.X, e.Y))
                {
                    _focusId = "input:" + i;
                    _focusVisible = false;
                    _inputs[i].Focus();
                    RenderNow();
                    return;
                }
            }

            HitRegion hit = Renderer.FindRegion(Renderer.HoverId(e.X, e.Y));
            bool paintedFocusable = hit != null && KeyboardFocus.IsFocusable(hit);
            _focusId = paintedFocusable ? hit.Id : "";
            _focusVisible = false;
            if (paintedFocusable)
            {
                ActiveControl = null;
                if (!Focused) Focus();
            }
            if (Renderer.DispatchClick(e.X, e.Y))
            {
                if (!IsDisposed) RenderNow();
                return;
            }
            if (e.Y <= HeaderHeight)
            {
                _dragging = true;
                _dragStartScreen = Cursor.Position;
                _dragStartForm = Location;
                Capture = true;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (IsDisposed) return;
            _hoverX = e.X;
            _hoverY = e.Y;
            string hoverId = Renderer.HoverId(e.X, e.Y);
            if (_dragging && (Control.MouseButtons & MouseButtons.Left) != 0)
            {
                Point cur = Cursor.Position;
                Location = new Point(_dragStartForm.X + (cur.X - _dragStartScreen.X), _dragStartForm.Y + (cur.Y - _dragStartScreen.Y));
            }
            if (hoverId != _hoverId || _dragging)
            {
                _hoverId = hoverId;
                RenderNow();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_dragging)
            {
                _dragging = false;
                Capture = false;
                if (!IsDisposed) RenderNow();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (IsDisposed) return;
            _hoverX = -999;
            _hoverY = -999;
            if (_hoverId.Length > 0)
            {
                _hoverId = "";
                RenderNow();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Renderer.Dispose();
                _frame?.Dispose();
                _frame = null;
            }
            base.Dispose(disposing);
        }
    }
}
