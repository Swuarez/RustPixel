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
        private bool _previewResting = false;
        private bool _previewPlaying = true;
        private float _previewProgress = 0.46f;
        private int _previewTrackIdx = 0;
        private static readonly (string Title, string Artist)[] _previewTracks =
        {
            ("Neon Harbor", "Kavi Rao"),
            ("Midnight Glass", "Solara"),
            ("After Rain", "Milo Vance")
        };

        private void RenderAppearancePreview(float x, float w, float y, ThemeSpec theme, AppSettings settings)
        {
            // Deep navy-to-violet wallpaper backdrop matching the Settings reference preview
            var banner = new RectangleF(x, y, w, 144.0f);
            using (var bGrad = new LinearGradientBrush(banner, Color.FromArgb(255, 24, 48, 98), Color.FromArgb(255, 86, 30, 94), 16.0f))
            {
                bGrad.InterpolationColors = new ColorBlend
                {
                    Colors = new[]
                    {
                        Color.FromArgb(255, 24, 52, 108),
                        Color.FromArgb(255, 44, 44, 96),
                        Color.FromArgb(255, 92, 32, 98)
                    },
                    Positions = new[] { 0.0f, 0.52f, 1.0f }
                };
                using var bPath = _renderer.CreateIslandOrNotchPath(banner.X, banner.Y, banner.Width, banner.Height, 14.0f, 0.0f, EdgePlacement.TopCenter);
                _renderer.G.FillPath(bGrad, bPath);
            }
            _renderer.DrawRoundedRect(banner, 14.0f, Color.FromArgb(28, 255, 255, 255), 1.0f);

            // Smooth spring-interpolated geometry between Resting pill and Open island
            float openT = Math.Clamp(_previewOpenAnim, 0.0f, 1.0f);
            float notch = settings.Shape == IslandShape.Notch ? 1.0f : 0.0f;
            float pillW = 148.0f * Math.Clamp(settings.PillSizePercent / 100.0f, 0.8f, 1.25f);
            float pillH = 28.0f;
            float openW = Math.Min(w - 28.0f, 360.0f * Math.Clamp(settings.OpenSizePercent / 100.0f, 0.85f, 1.15f));
            float openH = 104.0f;
            float hudW = pillW + (openW - pillW) * openT;
            float hudH = pillH + (openH - pillH) * openT;
            float hudX = x + (w - hudW) * 0.5f;
            float hudY = y + (settings.Shape == IslandShape.Notch ? 0.0f : 7.0f);
            float rad = Math.Min(hudH * 0.5f, (14.0f + 10.0f * openT) * Math.Clamp(settings.CornerRadiusScale, 0.25f, 1.0f));

            var hudRect = new RectangleF(hudX, hudY, hudW, hudH);
            float hudHover = GetHover("preview-hud", _renderer.IsHovered(hudRect, _mouseX, _mouseY));

            // Desktop icon silhouettes visible when resting
            if (openT < 0.75f)
            {
                int iconA = (int)((1.0f - openT) * 190);
                _renderer.FillRoundedRect(new RectangleF(x + 14, y + 20, 22, 22), 5.0f, Color.FromArgb(iconA / 2, 160, 175, 210));
                _renderer.FillRoundedRect(new RectangleF(x + 12, y + 46, 26, 3.0f), 1.5f, Color.FromArgb(iconA / 2, 220, 225, 240));
                _renderer.FillRoundedRect(new RectangleF(x + 48, y + 20, 22, 22), 5.0f, Color.FromArgb(iconA, 215, 168, 72));
                _renderer.FillRoundedRect(new RectangleF(x + 46, y + 46, 26, 3.0f), 1.5f, Color.FromArgb(iconA / 2, 220, 225, 240));
            }

            // Real-time themed & glass-blur-reactive island surface
            using GraphicsPath path = _renderer.CreateIslandOrNotchPath(hudX, hudY, hudW, hudH, rad, notch, EdgePlacement.TopCenter);
            int glassAlpha = theme.IsGlass
                ? Math.Clamp((int)(130 + (settings.GlassBlurRadius / 40.0f) * 85), 110, 225)
                : theme.Fill.A;
            Color fillCol = theme.IsGlass
                ? Color.FromArgb(glassAlpha, theme.Fill.R, theme.Fill.G, theme.Fill.B)
                : theme.Fill;
            using (var fill = new SolidBrush(fillCol)) _renderer.G.FillPath(fill, path);

            // Subtle specular glass sheen reflecting live blur/hover
            if (theme.IsGlass || settings.Theme == SurfaceTheme.Acrylic)
            {
                var sheenState = _renderer.G.Save();
                _renderer.G.SetClip(path, CombineMode.Intersect);
                using var sheen = new LinearGradientBrush(
                    new RectangleF(hudX, hudY, hudW, Math.Max(4f, hudH * 0.5f)),
                    Color.FromArgb(Math.Clamp((int)(28 + 18 * hudHover), 0, 255), 255, 255, 255),
                    Color.FromArgb(0, 255, 255, 255), 90.0f);
                _renderer.G.FillRectangle(sheen, hudX, hudY, hudW, hudH * 0.5f);
                _renderer.G.Restore(sheenState);
            }
            using (var edge = new Pen(Mix(theme.Edge, theme.Accent, hudHover * 0.35f), 1.1f)) _renderer.G.DrawPath(edge, path);

            Color activeAccent = settings.AccentColorArgb != 0 ? Color.FromArgb(settings.AccentColorArgb) : theme.Accent;
            bool isPlayingNow = _state.Media.HasSession ? _state.Media.IsPlaying : _previewPlaying;

            if (openT < 0.45f)
            {
                // Resting pill face — clicking opens the preview smoothly!
                _renderer.FillRoundedRect(new RectangleF(hudX + 10, hudY + 6, 16, 16), 4.0f, Color.FromArgb(255, 232, 92, 96));
                for (int b = 0; b < 4; ++b)
                {
                    float bh = isPlayingNow ? (4.0f + 6.0f * MathF.Abs(MathF.Sin(_previewTimeSec * 4.4f + b * 1.1f))) : 4.0f;
                    _renderer.FillRoundedRect(new RectangleF(hudX + hudW - 28 + b * 4.5f, hudY + hudH * 0.5f - bh * 0.5f, 3.0f, bh), 1.0f, activeAccent);
                }
                _renderer.AddHitRegion("preview-pill-click", hudRect, () => { _previewResting = false; RequestRender(); });
            }
            else
            {
                // Expanded interactive island card
                string[] icons = { "music", "globe", "bell", "message-circle", "folder", "clipboard", "layout-grid", "sliders-horizontal", "headphones", "settings" };
                float iconY = hudY + 14.0f;
                float iconLeft = hudX + 24.0f;
                float iconRight = hudX + hudW - 40.0f;
                float gap = (iconRight - iconLeft) / (icons.Length - 1);
                for (int i = 0; i < icons.Length; ++i)
                {
                    Color iconColor = i == 0 ? theme.TextPrimary : theme.TextFaint;
                    _renderer.DrawLucideIcon(icons[i], iconLeft + i * gap, iconY, 11.0f, iconColor, 1.4f);
                }
                _renderer.FillRoundedRect(new RectangleF(iconLeft - 2.0f, hudY + 24.0f, 4.0f, 2.5f), 1.2f, activeAccent);

                var art = new RectangleF(hudX + 18.0f, hudY + 34.0f, 46.0f, 46.0f);
                if (_state.Media.HasSession && _state.Media.AlbumArt is Bitmap albumArt)
                {
                    try { _renderer.G.DrawImage(albumArt, art); }
                    catch { _renderer.FillRoundedRect(art, 8.0f, Color.FromArgb(255, 75, 73, 102)); }
                }
                else
                {
                    using (var artGrad = new LinearGradientBrush(art, Color.FromArgb(255, 255, 106, 61), Color.FromArgb(255, 58, 15, 92), 90.0f))
                        _renderer.G.FillRectangle(artGrad, art);
                    _renderer.FillCircle(art.X + 23.0f, art.Y + 21.0f, 10.5f, Color.FromArgb(255, 255, 209, 102));
                    _renderer.FillRoundedRect(new RectangleF(art.X + 8, art.Y + 30, 30, 3), 1.5f, Color.FromArgb(255, 58, 15, 92));
                    _renderer.FillRoundedRect(new RectangleF(art.X + 11, art.Y + 36, 24, 2), 1.0f, Color.FromArgb(255, 58, 15, 92));
                }

                string title = _state.Media.HasSession && !string.IsNullOrWhiteSpace(_state.Media.Title)
                    ? _state.Media.Title : _previewTracks[_previewTrackIdx].Title;
                string artist = _state.Media.HasSession && !string.IsNullOrWhiteSpace(_state.Media.Artist)
                    ? _state.Media.Artist : _previewTracks[_previewTrackIdx].Artist;
                _renderer.DrawTextStr(title, new RectangleF(hudX + 74, hudY + 38, Math.Max(80, hudW * 0.42f), 20), 13.0f, true, theme.TextPrimary);
                _renderer.DrawTextStr(artist, new RectangleF(hudX + 74, hudY + 58, Math.Max(80, hudW * 0.42f), 17), 10.8f, false, Color.FromArgb(255, 240, 156, 174));

                float controlsX = hudX + hudW - 90.0f;
                float controlsY = hudY + 56.0f;
                var prevR = new RectangleF(controlsX - 11, controlsY - 11, 22, 22);
                var playR = new RectangleF(controlsX + 15, controlsY - 13, 26, 26);
                var nextR = new RectangleF(controlsX + 43, controlsY - 11, 22, 22);
                float pHov = GetHover("preview-play", _renderer.IsHovered(playR, _mouseX, _mouseY));
                if (pHov > 0.02f) _renderer.FillRoundedRect(playR, 8.0f, Color.FromArgb((int)(36 * pHov), 255, 255, 255));
                _renderer.DrawLucideIcon("skip-back", controlsX, controlsY, 13.5f, theme.TextMuted, 1.7f);
                _renderer.DrawLucideIcon(isPlayingNow ? "pause" : "play", controlsX + 28, controlsY, 18.0f, theme.TextPrimary, 1.9f);
                _renderer.DrawLucideIcon("skip-forward", controlsX + 54, controlsY, 13.5f, theme.TextMuted, 1.7f);
                _renderer.AddHitRegion("preview-media-previous", prevR, () =>
                {
                    if (_state.Media.HasSession) WindowsSystemHooks.MediaPreviousTrack(_state);
                    else { _previewTrackIdx = (_previewTrackIdx + _previewTracks.Length - 1) % _previewTracks.Length; _previewProgress = 0.12f; RequestRender(); }
                });
                _renderer.AddHitRegion("preview-media-toggle", playR, () =>
                {
                    if (_state.Media.HasSession) WindowsSystemHooks.MediaTogglePlayPause(_state);
                    else { _previewPlaying = !_previewPlaying; RequestRender(); }
                });
                _renderer.AddHitRegion("preview-media-next", nextR, () =>
                {
                    if (_state.Media.HasSession) WindowsSystemHooks.MediaNextTrack(_state);
                    else { _previewTrackIdx = (_previewTrackIdx + 1) % _previewTracks.Length; _previewProgress = 0.08f; RequestRender(); }
                });

                float progressX = hudX + 18.0f;
                float progressY = hudY + 90.0f;
                float progressW = hudW - 36.0f;
                _renderer.FillRoundedRect(new RectangleF(progressX, progressY, progressW, 3.0f), 1.5f, Color.FromArgb(48, 255, 255, 255));
                float progress = _state.Media.HasSession && _state.Media.DurationSec > 0.0
                    ? (float)Math.Clamp(_state.Media.PositionSec / _state.Media.DurationSec, 0.0, 1.0)
                    : _previewProgress;
                float fillW = Math.Clamp(progressW * progress, 4.0f, progressW);
                Color barCol = settings.AccentColorArgb != 0 ? activeAccent : Color.FromArgb(255, 255, 118, 128);
                if (settings.ProgressBar == RustPixel.Core.ProgressBarStyle.Simple)
                {
                    _renderer.FillRoundedRect(new RectangleF(progressX, progressY, fillW, 3.0f), 1.5f, barCol);
                }
                else
                {
                    for (int i = 0; i < 22; ++i)
                    {
                        float px = progressX + fillW * i / 22.0f;
                        float py = progressY + 1.5f + (isPlayingNow ? MathF.Sin(_previewTimeSec * 3.8f + i * 0.72f) * 1.6f : 0.0f);
                        if (px <= progressX + fillW) _renderer.FillCircle(px, py, 1.6f, barCol);
                    }
                }
                _renderer.FillCircle(progressX + fillW, progressY + 1.5f, 3.5f, Color.White);
                _renderer.AddHitRegion("preview-media-seek", new RectangleF(progressX, progressY - 8.0f, progressW, 19.0f), null, norm =>
                {
                    if (_state.Media.HasSession && _state.Media.DurationSec > 0.1)
                        WindowsSystemHooks.SeekMediaPosition(_state, norm * _state.Media.DurationSec);
                    else
                    {
                        _previewProgress = Math.Clamp(norm, 0.0f, 1.0f);
                        RequestRender();
                    }
                });
            }

            _renderer.DrawTextStr("Live interactive preview — click pill, play, skip, scrub, or change theme.", new RectangleF(x + 12, y + 118, w - 134, 20), 9.6f, false, Color.FromArgb(215, 239, 237, 232));
            var pillBg = new RectangleF(x + w - 114, y + 115, 104, 23);
            _renderer.FillRoundedRect(pillBg, 11.5f, Color.FromArgb(190, 11, 11, 12));
            var restBtn = new RectangleF(pillBg.X + 2, pillBg.Y + 2, 50, 19);
            var openBtn = new RectangleF(pillBg.X + 52, pillBg.Y + 2, 50, 19);
            float slideX = restBtn.X + (openBtn.X - restBtn.X) * openT;
            _renderer.FillRoundedRect(new RectangleF(slideX, restBtn.Y, restBtn.Width, restBtn.Height), 9.5f, Color.White);

            _renderer.DrawTextStr("Resting", restBtn, 9.5f, _previewResting, _previewResting ? Color.FromArgb(255, 11, 11, 12) : Color.FromArgb(205, 239, 237, 232), hAlign: StringAlignment.Center);
            _renderer.DrawTextStr("Open", openBtn, 9.5f, !_previewResting, !_previewResting ? Color.FromArgb(255, 11, 11, 12) : Color.FromArgb(205, 239, 237, 232), hAlign: StringAlignment.Center);
            _renderer.AddHitRegion("appearance-preview-resting", restBtn, () => { _previewResting = true; RequestRender(); });
            _renderer.AddHitRegion("appearance-preview-open", openBtn, () => { _previewResting = false; RequestRender(); });
        }

        private void AccentPalette(float x, ref float y, float w, ThemeSpec theme, int selectedArgb, Action<int> onSelect)
        {
            _renderer.DrawTextStr("Accent", new RectangleF(x, y + 2, 160, 20), 11.5f, true, theme.TextPrimary);
            _renderer.DrawTextStr("Highlight color across the island", new RectangleF(x, y + 20, 180, 14), 9.0f, false, theme.TextFaint);

            float left = x + 190.0f;
            var themeChip = new RectangleF(left, y + 4, 38, 24);
            bool themeSelected = selectedArgb == 0;
            _renderer.FillRoundedRect(themeChip, 12.0f, themeSelected ? theme.TextPrimary : Color.FromArgb(18, 255, 255, 255));
            _renderer.DrawTextStr("Theme", themeChip, 8.3f, true,
                themeSelected ? ThemeSpec.AdaptiveInkForBackground(theme.TextPrimary) : theme.TextMuted,
                hAlign: StringAlignment.Center);
            _renderer.AddHitRegion("accent-theme", themeChip, () => onSelect(0));

            for (int i = 0; i < AccentChoices.Length; ++i)
            {
                float cx = left + 54.0f + i * 27.0f;
                var swatch = new RectangleF(cx, y + 5.0f, 20.0f, 20.0f);
                bool selected = selectedArgb == AccentChoices[i].ToArgb();
                if (selected) _renderer.DrawCircle(swatch.X + 10.0f, swatch.Y + 10.0f, 9.0f, theme.TextPrimary, 1.4f);
                _renderer.FillCircle(swatch.X + 10.0f, swatch.Y + 10.0f, selected ? 6.6f : 7.5f, AccentChoices[i]);
                int color = AccentChoices[i].ToArgb();
                _renderer.AddHitRegion($"accent-color-{i}", swatch, () => onSelect(color));
            }
            y += SegH;
        }

        private float _viewTop = 0.0f;
        private float _viewBottom = 0.0f;

        private bool ControlVisible(RectangleF r) => r.Bottom >= _viewTop - 2.0f && r.Top <= _viewBottom + 2.0f;

        private float CardHeight(params float[] rows)
        {
            // Russian descriptions wrap to a second line, so every row is a little taller.
            float ruExtra = Localization.IsRussian ? 12.0f : 0.0f;
            float h = 28.0f;
            foreach (float row in rows) h += row + ruExtra;
            return h;
        }

        private static string SubtitleFor(SettingsCategory cat) => cat switch
        {
            SettingsCategory.General => "Startup, performance and input",
            SettingsCategory.Accessibility => "Readability, contrast and reduced motion",
            SettingsCategory.Appearance => "Shape, size, themes and live preview",
            SettingsCategory.Island => "Placement, hover behaviour and privacy",
            SettingsCategory.Panels => "Tab behaviour and notification detail",
            SettingsCategory.Widgets => "Desktop widgets and clock format",
            SettingsCategory.Calls => "Microphone notices",
            SettingsCategory.Streaming => "Chat overlay and capture status",
            SettingsCategory.Gaming => "Fullscreen game overlay",
            SettingsCategory.AiAgents => "Local coding agent awareness",
            SettingsCategory.Tools => "PC Deck, taskbar and wallpapers",
            SettingsCategory.Keys => "Keyboard shortcuts",
            SettingsCategory.About => "Version and support",
            SettingsCategory.Configs => "Share or load a look",
            _ => ""
        };

        // --------------------------------------------------------------------
        // Controls
        // --------------------------------------------------------------------
        private bool IsRowVisible(float top, float height)
            => top + height >= _viewTop - 6.0f && top <= _viewBottom + 6.0f;

        private void Section(string title, float x, ref float y, ThemeSpec theme)
        {
            if (IsRowVisible(y, 28.0f))
            {
                _renderer.DrawTextStr(title, new RectangleF(x, y, 360, 14), 8.2f, false, Color.FromArgb(255, 118, 118, 124), mono: true);
                _renderer.DrawLine(x, y + 18.0f, x + (LogicalWidth - ContentLeft - 32.0f), y + 18.0f, Color.FromArgb(255, 30, 30, 32), 1.0f);
            }
            y += 28.0f;
        }

        private void FlatToggleRow(
            string title, string sub, float x, ref float y, float w,
            bool value, string key, ThemeSpec theme, float rowH, bool enabled, Action onToggle)
        {
            float scaledRowH = rowH * (1.0f + (UiScale - 1.0f) * 0.72f) + (Localization.IsRussian ? 12.0f : 0.0f);
            if (!IsRowVisible(y, scaledRowH + 8.0f))
            {
                y += scaledRowH + 8.0f;
                return;
            }
            var row = new RectangleF(x, y, w, scaledRowH);
            float hover = enabled ? GetHover($"ftog-{key}", _renderer.IsHovered(row, _mouseX, _mouseY)) : 0.0f;
            if (!enabled)
            {
                _renderer.FillRoundedRect(new RectangleF(x, y + 2, w, scaledRowH - 10), 6, Color.FromArgb(255, 19, 19, 21));
            }
            Color titleCol = enabled ? Color.FromArgb(255, 245, 245, 247) : Color.FromArgb(255, 128, 128, 134);
            Color subCol = enabled ? Color.FromArgb(255, 152, 152, 158) : Color.FromArgb(255, 92, 92, 98);

            float textW = w - 74.0f;
            float titleH = Math.Max(20.0f, 19.0f * UiScale);
            float subTop = y + 6.0f + titleH + 2.0f;
            _renderer.DrawTextStr(title, new RectangleF(x + (enabled ? 0 : 8), y + 6, textW, titleH), 11.2f, true, titleCol);
            _renderer.DrawTextStr(sub, new RectangleF(x + (enabled ? 0 : 8), subTop, textW, Math.Max(22.0f, scaledRowH - (subTop - y) - 6.0f)), 9.5f, false, subCol, noWrap: false);

            const float swW = 46.0f;
            const float swH = 26.0f;
            float swX = x + w - swW - (enabled ? 0 : 6);
            float swY = y + Math.Min(20.0f, (scaledRowH - swH) * 0.42f);
            DrawSwitch(swX, swY, swW, swH, GetToggle(key, value), hover, theme, enabled);

            if (enabled && ControlVisible(row))
            {
                _renderer.AddHitRegion($"ftog-{key}", row, () =>
                {
                    onToggle();
                    _toggleTarget[key] = !value ? 1.0f : 0.0f;
                }, accessibleName: title, accessibleRole: AccessibleRole.CheckButton, toggleState: value);
            }

            y += scaledRowH;
            _renderer.DrawLine(x, y, x + w, y, Color.FromArgb(255, 30, 30, 32), 1.0f);
            y += 8.0f;
        }

        private void FlatSliderRow(
            string title, string sub, string valueText, float x, ref float y, float w,
            float norm01, string key, ThemeSpec theme, Action<float> onSlide)
        {
            bool hasSub = !string.IsNullOrEmpty(sub);
            float rowH = (hasSub ? 66.0f : 44.0f) * (1.0f + (UiScale - 1.0f) * 0.6f) + (Localization.IsRussian ? 12.0f : 0.0f);
            if (!IsRowVisible(y, rowH + 8.0f))
            {
                y += rowH + 8.0f;
                return;
            }
            float leftW = Localization.IsRussian
                ? (hasSub ? w * 0.55f : Math.Min(280.0f, 200.0f * UiScale))
                : (hasSub ? w * 0.48f : Math.Min(210.0f, 150.0f * UiScale));
            float titleH = Math.Max(20.0f, 19.0f * UiScale);

            _renderer.DrawTextStr(title, new RectangleF(x, y + (hasSub ? 6 : (rowH - titleH) * 0.5f), leftW, titleH), 11.2f, true, Color.FromArgb(255, 245, 245, 247));
            if (hasSub)
            {
                float subTop = y + 6.0f + titleH + 2.0f;
                _renderer.DrawTextStr(sub, new RectangleF(x, subTop, leftW, Math.Max(24.0f, rowH - (subTop - y) - 4.0f)), 9.4f, false, Color.FromArgb(255, 152, 152, 158), noWrap: false);
            }

            float valW = Math.Max(58.0f, 54.0f * UiScale);
            float trackX = x + leftW + 18.0f;
            float trackW = Math.Max(80.0f, w - leftW - valW - 28.0f);
            float trackY = y + rowH * 0.45f;

            var track = new RectangleF(trackX, trackY, trackW, 4.0f);
            _renderer.FillRoundedRect(track, 2.0f, Color.FromArgb(255, 44, 44, 48));
            float fill = Math.Clamp(norm01, 0.0f, 1.0f);
            if (fill > 0.001f)
            {
                _renderer.FillRoundedRect(new RectangleF(track.X, track.Y, Math.Max(4.0f, track.Width * fill), 4.0f), 2.0f, Color.FromArgb(255, 237, 237, 237));
            }

            float thumbCx = track.X + track.Width * fill;
            float thumbCy = track.Y + 2.0f;
            _renderer.FillCircle(thumbCx, thumbCy, 7.0f, Color.FromArgb(255, 245, 245, 247));
            float valH = Math.Max(20.0f, 18.0f * UiScale);
            _renderer.DrawTextStr(valueText, new RectangleF(x + w - valW, trackY - valH * 0.42f, valW, valH), 10.0f, false, Color.FromArgb(255, 205, 205, 210), mono: true, hAlign: StringAlignment.Far);

            var slideArea = new RectangleF(track.X - 8, trackY - 14, track.Width + 16, 30);
            if (ControlVisible(slideArea))
                _renderer.AddHitRegion($"fsld-{key}", slideArea, null, onSlide,
                    accessibleName: title, accessibleRole: AccessibleRole.Slider,
                    sliderValue: Math.Clamp(norm01, 0.0f, 1.0f), accessibleDescription: valueText);

            y += rowH;
            _renderer.DrawLine(x, y, x + w, y, Color.FromArgb(255, 30, 30, 32), 1.0f);
            y += 8.0f;
        }

        private void RenderDayClockColorWheelRow(float x, ref float y, float w, AppSettings s, ThemeSpec theme)
        {
            if (_wheelSyncArgb != s.DayClockAccentColorArgb)
            {
                Color c = Color.FromArgb(s.DayClockAccentColorArgb);
                RgbToHsv(c, out _wheelHue, out _wheelSat, out _wheelVal);
                _wheelSyncArgb = s.DayClockAccentColorArgb;
            }

            float wheelSize = 148.0f;
            float wheelX = x + w - wheelSize - 8.0f;
            float wheelY = y + 8.0f;
            _wheelRect = new RectangleF(wheelX, wheelY, wheelSize, wheelSize);

            float leftW = Math.Max(140.0f, wheelX - x - 24.0f);
            _renderer.DrawTextStr("Widget color", new RectangleF(x, wheelY + 46.0f, leftW, 20), 11.2f, true, Color.FromArgb(255, 245, 245, 247));
            _renderer.DrawTextStr("Applies to all widgets", new RectangleF(x, wheelY + 66.0f, leftW, 16), 8.6f, false, Color.FromArgb(255, 142, 142, 148));
            _renderer.DrawTextStr(
                "Pick anywhere on the wheel. The middle is white; the bar under it goes from black to full brightness.",
                new RectangleF(x, wheelY + 74.0f, leftW, 50), 9.5f, false, Color.FromArgb(255, 152, 152, 158), noWrap: false);

            EnsureWheelBitmap();
            if (_wheelBitmap != null)
            {
                _renderer.G.DrawImage(_wheelBitmap, _wheelRect);
            }
            _renderer.DrawRoundedRect(_wheelRect, wheelSize * 0.5f, Color.FromArgb(60, 255, 255, 255), 1.0f);

            // Draggable double-ring selector reticle
            float rad = _wheelSat * (wheelSize * 0.5f - 2.0f);
            float angleRad = _wheelHue * MathF.PI / 180.0f;
            float selX = _wheelRect.X + wheelSize * 0.5f + MathF.Cos(angleRad) * rad;
            float selY = _wheelRect.Y + wheelSize * 0.5f + MathF.Sin(angleRad) * rad;
            using (var darkPen = new Pen(Color.FromArgb(180, 0, 0, 0), 2.5f))
                _renderer.G.DrawEllipse(darkPen, selX - 6.5f, selY - 6.5f, 13.0f, 13.0f);
            using (var whitePen = new Pen(Color.White, 1.8f))
                _renderer.G.DrawEllipse(whitePen, selX - 6.5f, selY - 6.5f, 13.0f, 13.0f);

            // Brightness gradient bar below wheel
            float barY = _wheelRect.Bottom + 14.0f;
            _valBarRect = new RectangleF(wheelX, barY, wheelSize, 12.0f);
            Color fullBright = HsvToRgb(_wheelHue, _wheelSat, 1.0f);
            using (var path = CreateRoundedPath(_valBarRect, 6.0f))
            using (var brush = new LinearGradientBrush(_valBarRect, Color.Black, fullBright, LinearGradientMode.Horizontal))
            {
                _renderer.G.FillPath(brush, path);
            }
            _renderer.DrawRoundedRect(_valBarRect, 6.0f, Color.FromArgb(255, 52, 52, 58), 1.0f);

            float thumbX = _valBarRect.X + Math.Clamp(_wheelVal, 0.0f, 1.0f) * _valBarRect.Width;
            float thumbY = _valBarRect.Y + _valBarRect.Height * 0.5f;
            _renderer.FillCircle(thumbX, thumbY, 7.0f, Color.FromArgb(255, 18, 18, 20));
            using (var whitePen = new Pen(Color.White, 2.0f))
                _renderer.G.DrawEllipse(whitePen, thumbX - 6.5f, thumbY - 6.5f, 13.0f, 13.0f);

            // Live hex readout underneath
            Color cur = Color.FromArgb(s.DayClockAccentColorArgb);
            string hex = $"#{cur.R:X2}{cur.G:X2}{cur.B:X2}";
            _renderer.DrawTextStr(hex, new RectangleF(wheelX, _valBarRect.Bottom + 8.0f, wheelSize, 18), 9.6f, false, Color.FromArgb(255, 220, 220, 226), mono: true, hAlign: StringAlignment.Center);

            y = _valBarRect.Bottom + 36.0f;
        }

        private void RenderIslandWidgetCardsGrid(float x, ref float y, float w, AppSettings s, ThemeSpec theme)
        {
            s.IslandWidgets ??= new List<string> { "calendar", "focus", "weather", "stats" };
            (string Id, string Title, string Desc, WidgetType? DesktopType)[] cards =
            {
                ("dayclock",     "Custom date",    "Spaced weekday, date and time on desktop or island.", WidgetType.DayClock),
                ("minimalclock", "Minimal clock",  "Pure frameless floating clock on your wallpaper — zero buttons or box.", WidgetType.MinimalClock),
                ("vinylplayer",  "Vinyl player",   "Spinning vinyl disc with album label and glass playback controls.", WidgetType.VinylPlayer),
                ("albumcard",    "Album cover",    "Square full-bleed album artwork card with bottom playback scrim.", WidgetType.AlbumCard),
                ("lyricscard",   "Live lyrics",    "Translucent floating synced lyrics card with track header & progress bar.", WidgetType.LyricsCard),
                ("nowplaying",   "Now Playing",    "Album art, song name, artist and play/pause matching your theme or song gradient.", WidgetType.NowPlaying),
                ("analogclock", "Analog clock",  "Smooth sweeping analog clock with live moving hands.", WidgetType.AnalogClock),
                ("flipclock",   "Flip clock",    "Retro split-flap digital clock cards with live seconds.", WidgetType.FlipClock),
                ("netspeed",    "Net speed",     "Live download and upload bandwidth with sparkline.", WidgetType.NetSpeed),
                ("countdown",   "Countdown",     "Live countdown to your next reminder or milestone.", WidgetType.Countdown),
                ("quote",       "Daily quote",   "Minimal aesthetic quote card — click to cycle.", WidgetType.DailyQuote),
                ("friends",     "Online friends","Live online friends across Discord, Xbox, and Steam.", WidgetType.OnlineFriends),
                ("stocks",      "Stocks",       "Price, day change and a trend line, with high and low alerts.", WidgetType.StockPrices),
                ("calendar",   "Today",        "The date and current week.",                       WidgetType.Calendar),
                ("focus",      "Focus timer",  "A Pomodoro timer you start on the island.",        WidgetType.FocusTimer),
                ("weather",    "Weather",      "Now, and today's high and low.",                   WidgetType.MinimalWeather),
                ("stats",      "System stats", "CPU, GPU and memory as they move.",                WidgetType.PcStats),
                ("clock",      "Clock",        "Your time, and the time in a city you pick.",      WidgetType.WorldClock),
                ("todo",       "To do",        "A short list you tick off.",                       WidgetType.TodoList),
                ("photos",     "Photos",       "Your pictures, a new one every half minute.",      WidgetType.Photos),
                ("batteries",  "Batteries",    "This PC, headphones, mouse and more.",             WidgetType.Batteries)
            };
            // A desktop PC has no battery, so do not offer a widget that cannot show anything.
            if (!WindowsSystemHooks.HasBattery)
                cards = Array.FindAll(cards, c => c.Id != "batteries");

            const float gap = 12.0f;
            float cardW = (w - gap) * 0.5f;
            float cardH = 166.0f + (UiScale - 1.0f) * 64.0f;

            for (int i = 0; i < cards.Length; ++i)
            {
                int col = i % 2;
                int row = i / 2;
                float cx = x + col * (cardW + gap);
                float cy = y + row * (cardH + gap);
                var rect = new RectangleF(cx, cy, cardW, cardH);

                var c = cards[i];
                int orderIdx = s.IslandWidgets.IndexOf(c.Id);
                bool selected = orderIdx >= 0;
                float hov = GetHover($"wcard-{c.Id}", _renderer.IsHovered(rect, _mouseX, _mouseY));

                _renderer.FillRoundedRect(rect, 12, Color.FromArgb(255, 14, 14, 16));
                Color borderCol = selected
                    ? Color.FromArgb(255, 237, 237, 237)
                    : Mix(Color.FromArgb(255, 36, 36, 40), Color.FromArgb(255, 86, 86, 94), hov);
                _renderer.DrawRoundedRect(rect, 12, borderCol, selected ? 1.5f : 1.0f);

                // Inner widget preview surface
                var inner = new RectangleF(rect.X + 12, rect.Y + 10, rect.Width - 24, 104);
                _renderer.FillRoundedRect(inner, 10, Color.FromArgb(255, 24, 24, 27));
                _renderer.DrawRoundedRect(inner, 10, Color.FromArgb(255, 42, 42, 46), 1.0f);

                // Custom date already shows its real design. The other cards draw the
                // actual pinned desktop-widget layout instead of the island mini tile.
                string fallbackId = c.Id == "clock" ? "worldclock" : c.Id;
                bool desktopDrawn = c.DesktopType is { } desktopType && c.Id != "dayclock" &&
                                    DrawDesktopWidgetPreview(desktopType, inner);
                if (!desktopDrawn)
                {
                    // Clear a partial desktop card before falling back to the live tile.
                    _renderer.FillRoundedRect(inner, 10, Color.FromArgb(255, 24, 24, 27));
                    _renderer.DrawRoundedRect(inner, 10, Color.FromArgb(255, 42, 42, 46), 1.0f);
                    DrawWidgetPreviewMockup(fallbackId, inner, s);
                }

                // Show a subtle "TOP" pill if this widget is pinned to the notch top bar
                bool pinnedTop = s.PinnedNotchWidgets != null &&
                                 s.PinnedNotchWidgets.Exists(w => string.Equals(w, c.Id, StringComparison.OrdinalIgnoreCase));
                if (pinnedTop)
                {
                    var topBadge = new RectangleF(inner.Right - 36, inner.Top + 6, 30, 15);
                    _renderer.FillRoundedRect(topBadge, 6, theme.Accent);
                    _renderer.DrawTextStr("TOP", topBadge, 7.2f, true, ThemeSpec.AdaptiveInkForBackground(theme.Accent), hAlign: StringAlignment.Center);
                }

                // Title + description + desktop pin icon + order badge (1..4 or +)
                float footY = inner.Bottom + 8.0f;
                float titleH = Math.Max(18.0f, 18.0f * UiScale);
                float descY = footY + titleH + 2.0f;
                float descH = Math.Max(20.0f, rect.Bottom - descY - 5.0f);
                _renderer.DrawTextStr(c.Title, new RectangleF(rect.X + 12, footY, rect.Width - 78, titleH), 10.2f, true, Color.FromArgb(255, 245, 245, 247));
                _renderer.DrawTextStr(c.Desc, new RectangleF(rect.X + 12, descY, rect.Width - 24, descH), 8.6f, false, Color.FromArgb(255, 142, 142, 148), noWrap: false);

                // Register whole-card island toggle FIRST so the desktop pin button wins on click
                if (ControlVisible(rect))
                {
                    string capturedId = c.Id;
                    bool cardSelected = selected;
                    _renderer.AddHitRegion($"wcard-{c.Id}", rect, () =>
                    {
                        if (s.IslandWidgets.Contains(capturedId))
                        {
                            s.IslandWidgets.Remove(capturedId);
                        }
                        else
                        {
                            if (s.IslandWidgets.Count >= 4) s.IslandWidgets.RemoveAt(s.IslandWidgets.Count - 1);
                            s.IslandWidgets.Add(capturedId);
                        }
                        NotifyChanged();
                    }, accessibleName: c.Title, accessibleRole: AccessibleRole.CheckButton,
                       toggleState: cardSelected, accessibleDescription: c.Desc);
                }

                // Desktop pin monitor button (registered AFTER card so it always receives clicks)
                var pinBtn = new RectangleF(rect.Right - 60, footY - 1, 22, 22);
                bool pinned = c.DesktopType.HasValue && AuxiliaryWindows.IsDesktopWidgetPinned(_state, c.DesktopType.Value);
                _renderer.DrawCircle(pinBtn.X + 11, pinBtn.Y + 11, 10.0f, pinned ? Color.FromArgb(255, 237, 237, 237) : Color.FromArgb(255, 76, 76, 82), 1.0f);
                _renderer.DrawRoundedRect(new RectangleF(pinBtn.X + 6, pinBtn.Y + 6.5f, 10, 7), 1.2f, pinned ? Color.White : Color.FromArgb(255, 168, 168, 174), 1.1f);
                if (c.DesktopType.HasValue && ControlVisible(pinBtn))
                {
                    WidgetType dt = c.DesktopType.Value;
                    _renderer.AddHitRegion($"wpin-{c.Id}", pinBtn, () =>
                    {
                        AuxiliaryWindows.ToggleDesktopWidget(_state, dt);
                        NotifyChanged();
                    }, accessibleName: "Show " + c.Title + " on desktop", accessibleRole: AccessibleRole.CheckButton, toggleState: pinned);
                }

                // Order badge circle (1-4 white fill or + outline)
                var badge = new RectangleF(rect.Right - 34, footY - 1, 22, 22);
                if (selected)
                {
                    _renderer.FillCircle(badge.X + 11, badge.Y + 11, 10.5f, Color.FromArgb(255, 237, 237, 237));
                    _renderer.DrawTextStr((orderIdx + 1).ToString(), badge, 9.6f, true, Color.FromArgb(255, 16, 16, 18), hAlign: StringAlignment.Center);
                }
                else
                {
                    _renderer.DrawCircle(badge.X + 11, badge.Y + 11, 10.0f, Color.FromArgb(255, 76, 76, 82), 1.0f);
                    _renderer.DrawTextStr("+", badge, 11.0f, false, Color.FromArgb(255, 168, 168, 174), hAlign: StringAlignment.Center);
                }
            }

            int totalRows = (cards.Length + 1) / 2;
            y += totalRows * (cardH + gap) + 10.0f;

            // Stocks: where the prices come from, how fresh they are, and the targets.
            y += 4.0f;
            _renderer.DrawTextStr(StockQuotes.SourceNote, new RectangleF(x + 2, y, w, 30), 9.0f, false, theme.TextFaint, noWrap: false);
            y += 32.0f;
            _renderer.DrawTextStr(StockQuotes.StatusLine(StockQuotes.LastUpdateMs, Environment.TickCount64,
                (s.StockSymbols?.Count ?? 0) > 0, StockQuotes.LastError),
                new RectangleF(x + 2, y, w, 30), 9.0f, false, theme.TextMuted, noWrap: false);
            y += 32.0f;
            ActionPill("Symbols and alerts",
                "One symbol per line: AAPL 250 180. The two numbers are your high and low target. Use 0 for no target.",
                "Edit", x, ref y, w, "stocks", theme, () =>
                {
                    FeatureActions.ManageStocks(_state);
                    NotifyChanged();
                });
            y += 8.0f;
        }

        private void DrawThemePillRow((string Label, SurfaceTheme Theme)[] items, float x, float y, float w, SurfaceTheme active, ThemeSpec theme, Action<SurfaceTheme> onPick)
        {
            if (items == null || items.Length == 0) return;
            const float gap = 4.0f;
            float[] widths = new float[items.Length];
            float totalRaw = 0.0f;
            for (int i = 0; i < items.Length; ++i)
            {
                widths[i] = Math.Max(46.0f, items[i].Label.Length * 7.2f + 18.0f);
                totalRaw += widths[i];
            }
            float availForPills = Math.Max(60.0f, w - gap * (items.Length - 1));
            float scale = totalRaw > availForPills ? (availForPills / totalRaw) : 1.0f;

            float cx = x;
            for (int i = 0; i < items.Length; ++i)
            {
                var item = items[i];
                float pw = widths[i] * scale;
                var pill = new RectangleF(cx, y, pw, 26.0f);
                bool isAct = item.Theme == active;
                float hov = GetHover($"thm-{item.Theme}", _renderer.IsHovered(pill, _mouseX, _mouseY) && !isAct);
                if (isAct)
                {
                    _renderer.FillRoundedRect(pill, 13.0f, Color.FromArgb(255, 237, 237, 237));
                }
                else if (hov > 0.01f)
                {
                    _renderer.FillRoundedRect(pill, 13.0f, Color.FromArgb((int)(24 * hov), 255, 255, 255));
                }
                _renderer.DrawTextStr(item.Label, pill, scale < 0.92f ? 8.8f : 9.5f, isAct, isAct ? Color.FromArgb(255, 16, 16, 18) : theme.TextPrimary, hAlign: StringAlignment.Center);
                if (ControlVisible(pill))
                {
                    SurfaceTheme cap = item.Theme;
                    bool pillActive = isAct;
                    _renderer.AddHitRegion($"thm-{item.Theme}", pill, () => onPick(cap),
                        accessibleName: "Surface theme " + item.Label, accessibleRole: AccessibleRole.RadioButton, toggleState: pillActive);
                }
                cx += pw + gap;
            }
        }

        private void DrawFontPillRow((int Index, string Label)[] items, float x, float y, int activeIdx, ThemeSpec theme, Action<int> onPick)
        {
            float cx = x;
            for (int i = 0; i < items.Length; ++i)
            {
                var item = items[i];
                float pw = Math.Max(58.0f, item.Label.Length * 8.0f + 24.0f);
                var pill = new RectangleF(cx, y, pw, 26.0f);
                bool isAct = item.Index == activeIdx;
                float hov = GetHover($"fnt-{item.Index}", _renderer.IsHovered(pill, _mouseX, _mouseY) && !isAct);
                if (isAct)
                {
                    _renderer.FillRoundedRect(pill, 13.0f, Color.FromArgb(255, 237, 237, 237));
                }
                else if (hov > 0.01f)
                {
                    _renderer.FillRoundedRect(pill, 13.0f, Color.FromArgb((int)(24 * hov), 255, 255, 255));
                }
                _renderer.DrawTextStr(item.Label, pill, 9.8f, isAct, isAct ? Color.FromArgb(255, 16, 16, 18) : theme.TextPrimary, hAlign: StringAlignment.Center);
                if (ControlVisible(pill))
                {
                    int cap = item.Index;
                    string fontLabel = item.Label;
                    bool fontActive = isAct;
                    _renderer.AddHitRegion($"fnt-{item.Index}", pill, () => onPick(cap),
                        accessibleName: "Font " + fontLabel, accessibleRole: AccessibleRole.RadioButton, toggleState: fontActive);
                }
                cx += pw + 4.0f;
            }
        }

        // One preview renderer draws every card. A drawing failure is caught here,
        // remembered for the session, and reported so the card can fall back to the
        // live island tile instead of aborting the whole Settings frame.
        private bool DrawDesktopWidgetPreview(WidgetType type, RectangleF r)
        {
            if (_failedDesktopPreviews.Contains(type)) return false;

            bool prevSuppress = _renderer.SuppressHitRegions;
            GraphicsState prevState = null;
            bool drawn = false;
            try
            {
                if (_widgetPreviewForm == null || _widgetPreviewForm.IsDisposed)
                    _widgetPreviewForm = new DesktopWidgetForm(_state, type, 0, 0, previewOnly: true, previewTarget: _renderer);

                prevState = _renderer.G.Save();
                _renderer.SuppressHitRegions = true;
                using var clipPath = CreateRoundedPath(r, 14.0f);
                _renderer.G.SetClip(clipPath, CombineMode.Intersect);
                drawn = _widgetPreviewForm.DrawPreviewTo(type, r);
            }
            catch
            {
                drawn = false;
            }
            finally
            {
                // Restore the full graphics state, not just the clip: even a failure
                // halfway through a widget cannot leave a scaled/translated Settings frame.
                try { if (prevState != null) _renderer.G.Restore(prevState); } catch { }
                _renderer.SuppressHitRegions = prevSuppress;
            }

            if (!drawn) _failedDesktopPreviews.Add(type);
            return drawn;
        }

        private void DrawWidgetPreviewMockup(string id, RectangleF r, AppSettings s)
        {
            // Render the EXACT live Island widget directly using IslandTabsRenderer.RenderIslandWidgetSlot
            string slotId = id == "worldclock" ? "clock" : id;
            ThemeSpec theme = ThemeSpec.Get(s.Theme);
            // The selection cards are always dark, so a light app theme would put
            // dark ink on a dark card. Preview against the dark widget palette.
            if (theme.IsLight) theme = ThemeSpec.Get(SurfaceTheme.Black);
            bool prevSuppress = _renderer.SuppressHitRegions;
            var widgetClipState = _renderer.G.Save();
            try
            {
                _renderer.SuppressHitRegions = true;
                using var clipPath = CreateRoundedPath(r, 14.0f);
                _renderer.G.SetClip(clipPath, CombineMode.Intersect);
                IslandTabsRenderer.RenderIslandWidgetSlot(_renderer, _state, s, theme, slotId, r, onToggleDesktopWidget: null);
            }
            finally
            {
                _renderer.G.Restore(widgetClipState);
                _renderer.SuppressHitRegions = prevSuppress;
            }
        }

        private void EnsureWheelBitmap()
        {
            if (_wheelBitmap != null) return;
            const int size = 160;
            var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            float center = (size - 1) * 0.5f;
            float radius = center - 1.0f;
            for (int y = 0; y < size; ++y)
            {
                for (int x = 0; x < size; ++x)
                {
                    float dx = x - center;
                    float dy = y - center;
                    float dist = MathF.Sqrt(dx * dx + dy * dy);
                    if (dist > radius + 1.0f)
                    {
                        bmp.SetPixel(x, y, Color.Transparent);
                        continue;
                    }
                    float alpha = dist > radius ? Math.Clamp(1.0f - (dist - radius), 0.0f, 1.0f) : 1.0f;
                    float sat = Math.Clamp(dist / radius, 0.0f, 1.0f);
                    float hue = MathF.Atan2(dy, dx) * 180.0f / MathF.PI;
                    if (hue < 0.0f) hue += 360.0f;
                    Color c = HsvToRgb(hue, sat, 1.0f);
                    bmp.SetPixel(x, y, Color.FromArgb((int)(alpha * 255.0f), c.R, c.G, c.B));
                }
            }
            _wheelBitmap = bmp;
        }

        private static Color HsvToRgb(float h, float s, float v)
        {
            h = ((h % 360.0f) + 360.0f) % 360.0f;
            s = Math.Clamp(s, 0.0f, 1.0f);
            v = Math.Clamp(v, 0.0f, 1.0f);
            float c = v * s;
            float x = c * (1.0f - MathF.Abs((h / 60.0f) % 2.0f - 1.0f));
            float m = v - c;
            float r = 0, g = 0, b = 0;
            if (h < 60) { r = c; g = x; }
            else if (h < 120) { r = x; g = c; }
            else if (h < 180) { g = c; b = x; }
            else if (h < 240) { g = x; b = c; }
            else if (h < 300) { r = x; b = c; }
            else { r = c; b = x; }
            return Color.FromArgb(255,
                Math.Clamp((int)MathF.Round((r + m) * 255.0f), 0, 255),
                Math.Clamp((int)MathF.Round((g + m) * 255.0f), 0, 255),
                Math.Clamp((int)MathF.Round((b + m) * 255.0f), 0, 255));
        }

        private static void RgbToHsv(Color c, out float h, out float s, out float v)
        {
            float r = c.R / 255.0f, g = c.G / 255.0f, b = c.B / 255.0f;
            float max = MathF.Max(r, MathF.Max(g, b));
            float min = MathF.Min(r, MathF.Min(g, b));
            float delta = max - min;
            v = max;
            s = max <= 0.0001f ? 0.0f : delta / max;
            if (delta <= 0.0001f) { h = 0.0f; return; }
            if (max == r) h = 60.0f * (((g - b) / delta) % 6.0f);
            else if (max == g) h = 60.0f * (((b - r) / delta) + 2.0f);
            else h = 60.0f * (((r - g) / delta) + 4.0f);
            if (h < 0.0f) h += 360.0f;
        }

        private void UpdateWheelFromPoint(float lx, float ly)
        {
            float cx = _wheelRect.X + _wheelRect.Width * 0.5f;
            float cy = _wheelRect.Y + _wheelRect.Height * 0.5f;
            float r = _wheelRect.Width * 0.5f;
            float dx = lx - cx;
            float dy = ly - cy;
            _wheelSat = Math.Clamp(MathF.Sqrt(dx * dx + dy * dy) / r, 0.0f, 1.0f);
            float deg = MathF.Atan2(dy, dx) * 180.0f / MathF.PI;
            if (deg < 0.0f) deg += 360.0f;
            _wheelHue = deg;
            ApplyWheelColor();
        }

        private void UpdateValBarFromPoint(float lx)
        {
            _wheelVal = Math.Clamp((lx - _valBarRect.X) / Math.Max(1.0f, _valBarRect.Width), 0.0f, 1.0f);
            ApplyWheelColor();
        }

        private void ApplyWheelColor()
        {
            Color col = HsvToRgb(_wheelHue, _wheelSat, _wheelVal);
            int argb = col.ToArgb();
            _wheelSyncArgb = argb;
            _state.Settings.DayClockAccentColorArgb = argb;
            AuxiliaryWindows.ClearPerWidgetColorOverrides();
            AuxiliaryWindows.ApplyDayClockSettings(_state);
            NotifyChanged();
        }

        private static string GetLanguageDisplayLabel(string code)
        {
            string normalized = Localization.Normalize(code);
            foreach (var opt in LanguageOptions)
                if (string.Equals(opt.Code, normalized, StringComparison.OrdinalIgnoreCase)) return opt.Label;
            return "English";
        }

        private void RenderLanguageDropdownPopup(RectangleF anchor)
        {
            const float itemH = 28.0f;
            float popupH = LanguageOptions.Length * itemH + 8.0f;
            float maxBottom = LogicalHeight - 16.0f;
            float popupY = anchor.Bottom + 4.0f;
            if (popupY + popupH > maxBottom) popupY = Math.Max(52.0f, maxBottom - popupH);

            var popup = new RectangleF(anchor.X, popupY, anchor.Width, popupH);
            _renderer.FillRoundedRect(new RectangleF(popup.X + 2, popup.Y + 4, popup.Width, popup.Height), 9, Color.FromArgb(140, 0, 0, 0));
            _renderer.FillRoundedRect(popup, 8, Color.FromArgb(255, 20, 20, 23));
            _renderer.DrawRoundedRect(popup, 8, Color.FromArgb(255, 52, 52, 58), 1.0f);

            string activeCode = Localization.Normalize(_state.Settings.Language);
            for (int i = 0; i < LanguageOptions.Length; ++i)
            {
                var opt = LanguageOptions[i];
                var item = new RectangleF(popup.X + 4, popup.Y + 4 + i * itemH, popup.Width - 8, itemH);
                bool sel = string.Equals(activeCode, opt.Code, StringComparison.OrdinalIgnoreCase);
                bool hov = _renderer.IsHovered(item, _mouseX, _mouseY);
                if (hov || sel)
                    _renderer.FillRoundedRect(item, 6, hov ? Color.FromArgb(255, 38, 38, 43) : Color.FromArgb(255, 28, 28, 32));
                _renderer.DrawTextStr(opt.Label, new RectangleF(item.X + 10, item.Y, item.Width - 26, item.Height), 10.0f, sel, Color.FromArgb(255, 242, 242, 245));
                if (sel) _renderer.FillCircle(item.Right - 12, item.Y + item.Height * 0.5f, 2.5f, Color.FromArgb(255, 237, 237, 237));
                string capCode = opt.Code;
                _renderer.AddHitRegion($"set-lang-{i}", item, () =>
                {
                    _state.Settings.Language = capCode;
                    _langDropdownOpen = false;
                    Localization.NotifyLanguageChanged();
                    NotifyChanged();
                });
            }
        }

        private void RenderVersionDropdownPopup(RectangleF anchor)
        {
            var releases = AutoUpdater.Releases;
            if (releases.Count == 0)
            {
                _versionDropdownOpen = false;
                return;
            }

            const float itemH = 30.0f;
            const int maxRows = 8;
            int rows = Math.Min(releases.Count, maxRows);
            bool scrollable = releases.Count > rows;
            float popupH = rows * itemH + 8.0f + (scrollable ? 16.0f : 0.0f);
            float w = Math.Max(anchor.Width, 260.0f);
            float maxBottom = LogicalHeight - 16.0f;
            float popupY = anchor.Bottom + 4.0f;
            if (popupY + popupH > maxBottom) popupY = Math.Max(52.0f, anchor.Top - popupH - 4.0f);
            var popup = new RectangleF(anchor.Right - w, popupY, w, popupH);

            _renderer.FillRoundedRect(new RectangleF(popup.X + 2, popup.Y + 4, popup.Width, popup.Height), 9, Color.FromArgb(140, 0, 0, 0));
            _renderer.FillRoundedRect(popup, 8, Color.FromArgb(255, 20, 20, 23));
            _renderer.DrawRoundedRect(popup, 8, Color.FromArgb(255, 52, 52, 58), 1.0f);

            int start = Math.Clamp(_versionDropdownStart, 0, Math.Max(0, releases.Count - rows));
            _versionDropdownStart = start;

            for (int i = 0; i < rows; ++i)
            {
                var release = releases[start + i];
                var item = new RectangleF(popup.X + 4, popup.Y + 4 + i * itemH, popup.Width - 8, itemH);
                bool installed = string.Equals(release.Tag, AutoUpdater.CurrentVersion, StringComparison.OrdinalIgnoreCase);
                bool hov = _renderer.IsHovered(item, _mouseX, _mouseY);
                if (hov || installed)
                    _renderer.FillRoundedRect(item, 6, hov ? Color.FromArgb(255, 38, 38, 43) : Color.FromArgb(255, 28, 28, 32));

                _renderer.DrawTextStr(release.Tag, new RectangleF(item.X + 10, item.Y, 90, item.Height), 10.0f, installed, Color.FromArgb(255, 242, 242, 245), mono: true);
                string right = installed
                    ? "installed"
                    : release.PublishedAt > DateTimeOffset.MinValue
                        ? release.PublishedAt.ToLocalTime().ToString("d MMM yyyy")
                        : "";
                if (!string.IsNullOrEmpty(right))
                    _renderer.DrawTextStr(right, new RectangleF(item.X + 100, item.Y, item.Width - 110, item.Height), 8.8f, false, Color.FromArgb(255, 150, 150, 156), hAlign: StringAlignment.Far);

                string tag = release.Tag;
                _renderer.AddHitRegion($"set-ver-{start + i}", item, () =>
                {
                    _versionDropdownOpen = false;
                    if (!string.Equals(tag, AutoUpdater.CurrentVersion, StringComparison.OrdinalIgnoreCase))
                        _ = AutoUpdater.InstallVersionAsync(tag, _state);
                    RenderNow();
                });
            }

            if (scrollable)
                _renderer.DrawTextStr("Scroll for more versions", new RectangleF(popup.X, popup.Bottom - 18, popup.Width, 16), 8.4f, false, Color.FromArgb(255, 130, 130, 136), hAlign: StringAlignment.Center);
        }

        // --------------------------------------------------------------------
        // Configs page: text fields, messages and the profile actions
        // --------------------------------------------------------------------
        private int _cfgFocus;            // 0 none, 1 name, 2 paste, 3 rename
        private string _cfgName = "";
        private string _cfgPaste = "";
        private int _cfgRenameIdx = -1;
        private string _cfgRenameText = "";
        private string _cfgMsg = "";
        private bool _cfgMsgErr = false;
        private int _cfgMsgSlot = 0;
        private long _cfgMsgMs = 0;
        private RectangleF _cfgNameRect = RectangleF.Empty;
        private RectangleF _cfgPasteRect = RectangleF.Empty;
        private readonly List<RectangleF> _cfgProfileRects = new();

        // Slot 0 is the line beside "Copy config", slot 1 the line under the add row.
        // A message shows in one place only, so a single problem never looks like two.
        private void ConfigsMessage(string text, bool error, int slot = 0)
        {
            _cfgMsg = text ?? "";
            _cfgMsgErr = error;
            _cfgMsgSlot = slot;
            _cfgMsgMs = Environment.TickCount64;
            RequestRender();
        }

        private void DrawConfigMessage(int slot, float x, float y, float w, ThemeSpec theme)
        {
            if (_cfgMsgMs == 0 || _cfgMsgSlot != slot || string.IsNullOrEmpty(_cfgMsg)) return;
            if (Environment.TickCount64 - _cfgMsgMs > 6000) return;
            _renderer.DrawTextStr(_cfgMsg, new RectangleF(x, y, Math.Max(60.0f, w), 24), 9.6f, false,
                _cfgMsgErr ? Color.FromArgb(255, 255, 112, 118) : Color.FromArgb(255, 120, 220, 150), noWrap: false);
        }

        private void DrawConfigField(RectangleF rect, string text, string placeholder, bool focused, ThemeSpec theme, bool multiLine = false)
        {
            _renderer.FillRoundedRect(rect, 9, Color.FromArgb(255, focused ? 24 : 16, focused ? 24 : 16, focused ? 27 : 18));
            _renderer.DrawRoundedRect(rect, 9, focused ? theme.Accent : Color.FromArgb(255, 42, 42, 46), focused ? 1.2f : 1.0f);
            bool empty = string.IsNullOrEmpty(text);
            var inner = new RectangleF(rect.X + 10, rect.Y + (multiLine ? 7.0f : 0.0f), rect.Width - 20, multiLine ? rect.Height - 12.0f : rect.Height);
            _renderer.DrawTextStr(empty ? placeholder : text, inner,
                multiLine ? 8.4f : 10.0f, false,
                empty ? Color.FromArgb(255, 118, 118, 126) : Color.FromArgb(255, 240, 240, 244),
                mono: multiLine, noWrap: !multiLine);
            if (focused && !multiLine)
            {
                if ((Environment.TickCount64 / 530) % 2 == 0)
                {
                    float cx = empty
                        ? inner.X + 1.0f
                        : Math.Min(inner.Right - 4.0f, _renderer.MeasureTextEndX(text, inner, 10.0f, false, false) + 1.5f);
                    _renderer.FillRoundedRect(new RectangleF(cx, rect.Y + 9.0f, 1.3f, 16.0f), 0.65f, Color.FromArgb(235, theme.TextPrimary));
                }
            }
        }

        private void CopyConfigToClipboard()
        {
            try
            {
                Clipboard.SetText(Configs.Export(_state.Settings));
                ConfigsMessage("Copied.", false, 0);
            }
            catch { ConfigsMessage("This text is not a config.", true, 0); }
        }

        // Copies a saved profile's own text, so it can be shared without using it.
        private void CopyProfileToClipboard(string name)
        {
            ConfigProfile profile = Configs.Find(_state.Settings, name);
            if (profile == null) { ConfigsMessage(Configs.ErrProfileGone, true, 1); return; }
            try
            {
                Clipboard.SetText(profile.Data ?? "");
                ConfigsMessage("Profile copied.", false, 1);
            }
            catch { ConfigsMessage(Configs.ErrNotAConfig, true, 1); }
        }

        private void PasteConfigFromClipboard()
        {
            try
            {
                if (Clipboard.ContainsText())
                {
                    string clip = Clipboard.GetText() ?? "";
                    if (clip.Length > Configs.MaxTextLength) clip = clip.Substring(0, Configs.MaxTextLength);
                    _cfgPaste = clip;
                    _cfgFocus = 2;
                    RequestRender();
                    return;
                }
            }
            catch { }
            ConfigsMessage(Configs.ErrNotAConfig, true, 1);
        }

        private void AddProfileFromFields()
        {
            string error = Configs.AddProfile(_state, _cfgName, _cfgPaste);
            if (error.Length > 0) { ConfigsMessage(error, true, 1); return; }
            _cfgName = "";
            _cfgPaste = "";
            _cfgFocus = 0;
            ConfigsMessage("Profile added.", false, 1);
            NotifyChanged();
        }

        private void UseProfileByName(string name)
        {
            string error = Configs.UseProfile(_state, name);
            if (error.Length > 0) { ConfigsMessage(error, true, 1); return; }
            AuxiliaryWindows.UpdateBottomTaskbar(_state);
            // The profile carries the desktop widgets too: put them at their saved spot.
            AuxiliaryWindows.ApplyWidgetLayout(_state);
            ConfigsMessage("The look is in use.", false, 1);
            NotifyChanged();
        }

        private void DeleteProfileByName(string name)
        {
            bool wasActive = string.Equals(_state.Settings.ActiveProfile, name, StringComparison.OrdinalIgnoreCase);
            Configs.DeleteProfile(_state, name);
            _cfgFocus = 0;
            _cfgRenameIdx = -1;
            if (wasActive) AuxiliaryWindows.UpdateBottomTaskbar(_state);
            ConfigsMessage(wasActive ? "Your look is back to the built-in style." : "Profile deleted.", false, 1);
            NotifyChanged();
        }

        private void CommitRename()
        {
            if (_cfgRenameIdx < 0 || _cfgRenameIdx >= (_state.Settings.Profiles?.Count ?? 0))
            {
                _cfgFocus = 0;
                _cfgRenameIdx = -1;
                return;
            }
            string oldName = _state.Settings.Profiles[_cfgRenameIdx].Name;
            string error = Configs.RenameProfile(_state, oldName, _cfgRenameText);
            if (error.Length > 0) { ConfigsMessage(error, true, 1); return; }
            _cfgFocus = 0;
            _cfgRenameIdx = -1;
            NotifyChanged();
        }

        private void DrawTopBarBadge(RectangleF rect)
        {
            _renderer.FillRoundedRect(rect, 5, Color.FromArgb(255, 24, 24, 27));
            _renderer.DrawRoundedRect(rect, 5, Color.FromArgb(255, 44, 44, 49), 1.0f);
            BrandLogo.Draw(_renderer.G, RectangleF.Inflate(rect, -2.5f, -2.5f));
        }

        private void DrawCloseGlyph(RectangleF rect, Color color)
        {
            float cx = rect.X + rect.Width * 0.5f;
            float cy = rect.Y + rect.Height * 0.5f;
            using var pen = new Pen(color, 1.35f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            _renderer.G.DrawLine(pen, cx - 4.5f, cy - 4.5f, cx + 4.5f, cy + 4.5f);
            _renderer.G.DrawLine(pen, cx + 4.5f, cy - 4.5f, cx - 4.5f, cy + 4.5f);
        }

        private void DrawMaximizeGlyph(RectangleF rect, Color color, bool maximized)
        {
            float cx = rect.X + rect.Width * 0.5f;
            float cy = rect.Y + rect.Height * 0.5f;
            using var pen = new Pen(color, 1.35f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
            if (maximized)
            {
                _renderer.G.DrawRectangle(pen, cx - 2.5f, cy - 4.5f, 7.0f, 7.0f);
                _renderer.G.DrawLines(pen, new[]
                {
                    new PointF(cx - 2.5f, cy - 2.5f), new PointF(cx - 4.5f, cy - 2.5f),
                    new PointF(cx - 4.5f, cy + 2.5f), new PointF(cx + 0.5f, cy + 2.5f),
                    new PointF(cx + 0.5f, cy + 0.5f)
                });
            }
            else
            {
                _renderer.G.DrawRectangle(pen, cx - 4.5f, cy - 4.5f, 9.0f, 9.0f);
            }
        }

        private void DrawChevronDown(float cx, float cy, Color color)
        {
            using var pen = new Pen(color, 1.35f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            _renderer.G.DrawLines(pen, new[] { new PointF(cx - 3.8f, cy - 1.8f), new PointF(cx, cy + 2.0f), new PointF(cx + 3.8f, cy - 1.8f) });
        }

        private void DrawSidebarIcon(string icon, float cx, float cy, float size, Color color)
        {
            using var pen = new Pen(color, 1.35f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            float r = size * 0.45f;
            switch (icon)
            {
                case "island":
                    _renderer.DrawRoundedRect(new RectangleF(cx - r, cy - r * 0.72f, r * 2, r * 1.44f), 2.5f, color, 1.3f);
                    _renderer.G.DrawLine(pen, cx - r * 0.45f, cy - r * 0.3f, cx + r * 0.45f, cy - r * 0.3f);
                    return;
                case "taskbar":
                    _renderer.DrawRoundedRect(new RectangleF(cx - r, cy - r * 0.72f, r * 2, r * 1.44f), 2.5f, color, 1.3f);
                    _renderer.G.DrawLine(pen, cx - r + 1.5f, cy + r * 0.25f, cx + r - 1.5f, cy + r * 0.25f);
                    return;
                case "gauge":
                    _renderer.G.DrawArc(pen, cx - r, cy - r * 0.7f, r * 2, r * 2, 180, 180);
                    _renderer.G.DrawLine(pen, cx, cy + r * 0.3f, cx + r * 0.55f, cy - r * 0.25f);
                    return;
                case "radio":
                    _renderer.FillCircle(cx, cy, 1.6f, color);
                    _renderer.G.DrawArc(pen, cx - r * 0.65f, cy - r * 0.65f, r * 1.3f, r * 1.3f, -45, 90);
                    _renderer.G.DrawArc(pen, cx - r * 0.65f, cy - r * 0.65f, r * 1.3f, r * 1.3f, 135, 90);
                    _renderer.G.DrawArc(pen, cx - r, cy - r, r * 2, r * 2, -45, 90);
                    _renderer.G.DrawArc(pen, cx - r, cy - r, r * 2, r * 2, 135, 90);
                    return;
                case "terminal":
                    _renderer.G.DrawLines(pen, new[] { new PointF(cx - r * 0.75f, cy - r * 0.5f), new PointF(cx - r * 0.1f, cy), new PointF(cx - r * 0.75f, cy + r * 0.5f) });
                    _renderer.G.DrawLine(pen, cx + r * 0.1f, cy + r * 0.5f, cx + r * 0.8f, cy + r * 0.5f);
                    return;
                case "zap":
                    _renderer.G.DrawPolygon(pen, new[] { new PointF(cx + 1.0f, cy - r), new PointF(cx - r * 0.75f, cy + 0.5f), new PointF(cx, cy + 0.5f), new PointF(cx - 1.0f, cy + r), new PointF(cx + r * 0.75f, cy - 0.5f), new PointF(cx, cy - 0.5f) });
                    return;
                case "keyboard":
                    _renderer.DrawRoundedRect(new RectangleF(cx - r, cy - r * 0.65f, r * 2, r * 1.3f), 2.2f, color, 1.3f);
                    _renderer.G.DrawLine(pen, cx - r * 0.45f, cy + r * 0.25f, cx + r * 0.45f, cy + r * 0.25f);
                    return;
                default:
                    _renderer.DrawLucideIcon(icon, cx, cy, size, color, 1.45f);
                    return;
            }
        }

        private static GraphicsPath CreateRoundedPath(RectangleF rect, float radius)
        {
            float r = Math.Min(radius, Math.Min(rect.Width, rect.Height) * 0.5f);
            float d = Math.Max(0.5f, r * 2.0f);
            var path = new GraphicsPath();
            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private void Card(float y, float h, float x, float w, Color bg, Color border)
        {
            // Flat borderless section layout matching RustPixel Settings (step_160_shot_1)
            if (h <= 2.0f || !IsRowVisible(y + h, 2.0f)) return;
            _renderer.DrawLine(x, y + h, x + w, y + h, Color.FromArgb(24, 255, 255, 255), 1.0f);
        }

        private void Hairline(float x, float y, float w, Color color, ThemeSpec theme)
        {
            if (!IsRowVisible(y, 2.0f)) return;
            _renderer.DrawLine(x, y, x + w, y, color, 1.0f);
        }

        private void ToggleCard(string title, string sub, float x, ref float y, float w, bool value, string key,
            Color bg, Color border, ThemeSpec theme, Action onToggle)
        {
            float cardH = 56.0f + (UiScale - 1.0f) * 44.0f;
            float stepH = cardH + 4.0f;
            if (!IsRowVisible(y, stepH)) { y += stepH; return; }
            var card = new RectangleF(x, y, w, cardH);
            float hover = GetHover($"tcard-{key}", _renderer.IsHovered(card, _mouseX, _mouseY));
            if (hover > 0.01f)
                _renderer.FillRoundedRect(card, 10, Color.FromArgb((int)(10 * hover), 255, 255, 255));
            _renderer.DrawLine(x, y + cardH, x + w, y + cardH, Color.FromArgb(20, 255, 255, 255), 1.0f);
            float titleH = Math.Max(22.0f, 20.0f * UiScale);
            float subTop = y + 8.0f + titleH + 1.0f;
            _renderer.DrawTextStr(title, new RectangleF(x + 4, y + 8, w - 82, titleH), 11.5f, true, theme.TextPrimary);
            _renderer.DrawTextStr(sub, new RectangleF(x + 4, subTop, w - 82, Math.Max(18.0f, cardH - (subTop - y) - 6.0f)), 9.6f, false, theme.TextMuted, noWrap: false);
            DrawSwitch(x + w - 58, y + (cardH - 24.0f) * 0.5f, 52, 24, GetToggle(key, value), hover, theme);
            if (ControlVisible(card))
            {
                _renderer.AddHitRegion($"tcard-{key}", card, () =>
                {
                    onToggle();
                    _toggleTarget[key] = !value ? 1.0f : 0.0f;
                }, accessibleName: title, accessibleRole: AccessibleRole.CheckButton,
                   toggleState: value, accessibleDescription: sub);
            }
            y += stepH;
        }

        // A row with a small pill button on the right, for one action.
        private void ActionPill(string title, string sub, string buttonLabel, float x, ref float y, float w, string key,
            ThemeSpec theme, Action onAction)
        {
            float cardH = 56.0f + (UiScale - 1.0f) * 44.0f;
            float stepH = cardH + 4.0f;
            if (!IsRowVisible(y, stepH)) { y += stepH; return; }
            var card = new RectangleF(x, y, w, cardH);
            float hover = GetHover($"apill-{key}", _renderer.IsHovered(card, _mouseX, _mouseY));
            if (hover > 0.01f)
                _renderer.FillRoundedRect(card, 10, Color.FromArgb((int)(10 * hover), 255, 255, 255));
            _renderer.DrawLine(x, y + cardH, x + w, y + cardH, Color.FromArgb(20, 255, 255, 255), 1.0f);
            float titleH = Math.Max(22.0f, 20.0f * UiScale);
            float subTop = y + 8.0f + titleH + 1.0f;
            _renderer.DrawTextStr(title, new RectangleF(x + 4, y + 8, w - 118, titleH), 11.5f, true, theme.TextPrimary);
            _renderer.DrawTextStr(sub, new RectangleF(x + 4, subTop, w - 118, Math.Max(18.0f, cardH - (subTop - y) - 6.0f)), 9.6f, false, theme.TextMuted, noWrap: false);
            var pill = new RectangleF(x + w - 96, y + (cardH - 28.0f) * 0.5f, 88, 28);
            _renderer.FillRoundedRect(pill, 14, Color.FromArgb(28, 255, 255, 255));
            _renderer.DrawRoundedRect(pill, 14, Color.FromArgb(60, 255, 255, 255), 1.0f);
            _renderer.DrawTextStr(buttonLabel, pill, 10.5f, true, theme.TextPrimary, hAlign: StringAlignment.Center);
            if (ControlVisible(card))
                _renderer.AddHitRegion($"apill-{key}", card, onAction,
                    accessibleName: title, accessibleRole: AccessibleRole.PushButton,
                    accessibleDescription: sub);
            y += stepH;
        }

        private void ToggleRow(string title, string sub, float x, ref float y, float w, bool value, string key,
            ThemeSpec theme, Action onToggle)
        {
            float rowH = ToggleRowH;
            if (!IsRowVisible(y, rowH)) { y += rowH; return; }
            var row = new RectangleF(x, y, w, rowH);
            float hover = GetHover($"trow-{key}", _renderer.IsHovered(row, _mouseX, _mouseY));
            if (hover > 0.01f)
                _renderer.FillRoundedRect(new RectangleF(row.X - 6, row.Y - 2, row.Width + 12, row.Height), 9, Color.FromArgb((int)(10 * hover), 255, 255, 255));
            float titleH = Math.Max(20.0f, 19.0f * UiScale);
            float subTop = y + 3.0f + titleH;
            _renderer.DrawTextStr(title, new RectangleF(x, y + 3, w - 70, titleH), 11.5f, true, theme.TextPrimary);
            _renderer.DrawTextStr(sub, new RectangleF(x, subTop, w - 70, Math.Max(16.0f, rowH - (subTop - y) - 2.0f)), 9.6f, false, theme.TextMuted, noWrap: false);
            DrawSwitch(x + w - 52, y + (rowH - 24.0f) * 0.5f, 52, 24, GetToggle(key, value), hover, theme);
            if (ControlVisible(row))
            {
                _renderer.AddHitRegion($"trow-{key}", row, () =>
                {
                    onToggle();
                    _toggleTarget[key] = !value ? 1.0f : 0.0f;
                }, accessibleName: title, accessibleRole: AccessibleRole.CheckButton,
                   toggleState: value, accessibleDescription: sub);
            }
            y += rowH;
        }

        private void DrawSwitch(float x, float y, float w, float h, float t, float hover, ThemeSpec theme, bool enabled = true)
        {
            var track = new RectangleF(x, y, w, h);
            if (!enabled)
            {
                Color disTrack = Mix(Color.FromArgb(255, 34, 34, 38), Color.FromArgb(255, 118, 118, 124), t);
                _renderer.FillRoundedRect(track, h * 0.5f, disTrack);
                float dPad = 4.0f;
                float dKnob = h - dPad * 2.0f;
                float dKx = x + dPad + (w - dPad * 2.0f - dKnob) * t;
                _renderer.FillCircle(dKx + dKnob * 0.5f, y + h * 0.5f, dKnob * 0.5f, Color.FromArgb(255, 22, 22, 24));
                return;
            }

            Color offTrack = Mix(Color.FromArgb(255, 20, 20, 22), Color.FromArgb(255, 30, 30, 34), hover);
            Color onTrack = Mix(Color.FromArgb(255, 237, 237, 237), Color.White, hover);
            _renderer.FillRoundedRect(track, h * 0.5f, Mix(offTrack, onTrack, t));
            if (t < 0.98f)
            {
                _renderer.DrawRoundedRect(track, h * 0.5f, Color.FromArgb((int)(255 * (1.0f - t)), 54, 54, 60), 1.0f);
            }

            float pad = 4.0f;
            float knobD = h - pad * 2.0f;
            float knobX = x + pad + (w - pad * 2.0f - knobD) * t;
            Color knobCol = Mix(Color.FromArgb(255, 118, 118, 124), Color.FromArgb(255, 16, 16, 18), t);
            _renderer.FillCircle(knobX + knobD * 0.5f, y + h * 0.5f, knobD * 0.5f, knobCol);
        }

        // Liquid Glass Slider (RustPixel white track + Kyant0/AndroidLiquidGlass capsule glass thumb & pressed halo)
        private void Slider(string label, string value, float x, ref float y, float w, float norm01, string key,
            ThemeSpec theme, Action<float> onSlide)
        {
            float sH = SliderH;
            if (!IsRowVisible(y, sH)) { y += sH; return; }
            var row = new RectangleF(x, y, w, sH);
            float hover = GetHover($"sld-{key}", _renderer.IsHovered(row, _mouseX, _mouseY));
            float valW = Math.Max(58.0f, 54.0f * UiScale);
            // Russian slider labels need a wider text column; the track gives up the space.
            float lblW = Localization.IsRussian
                ? Math.Min(290.0f, w * 0.58f)
                : Math.Min(182.0f, Math.Max(155.0f, 155.0f * UiScale));
            _renderer.DrawTextStr(label, new RectangleF(x, y + 2, lblW, sH - 4), 11.5f, true, theme.TextPrimary);
            _renderer.DrawTextStr(value, new RectangleF(x + w - valW, y + 2, valW, sH - 4), 10.5f, false, theme.TextMuted, mono: true, hAlign: StringAlignment.Far);

            float trackX = x + lblW + 10.0f;
            float trackW = Math.Max(40.0f, w - lblW - valW - 18.0f);
            var track = new RectangleF(trackX, y + sH * 0.42f, trackW, 4.5f);
            _renderer.FillRoundedRect(track, 2.25f, Color.FromArgb(52, 255, 255, 255));
            float fill = Math.Clamp(norm01, 0.0f, 1.0f);
            if (fill > 0.001f)
                _renderer.FillRoundedRect(new RectangleF(track.X, track.Y, Math.Max(4.0f, track.Width * fill), 4.5f), 2.25f, Color.White);

            float thumbCx = track.X + track.Width * fill;
            float thumbCy = track.Y + 2.25f;
            float pillW = 14.0f + 12.0f * hover;
            float pillH = 14.0f + 3.0f * hover;
            var thumbRect = new RectangleF(thumbCx - pillW * 0.5f, thumbCy - pillH * 0.5f, pillW, pillH);

            if (hover > 0.02f)
            {
                // Concentric Liquid Glass refraction halo on hover/drag (step_160_shot_1 + Kyant0 lens)
                var haloRect = new RectangleF(thumbRect.X - 3.5f, thumbRect.Y - 3.5f, thumbRect.Width + 7.0f, thumbRect.Height + 7.0f);
                _renderer.DrawRoundedRect(haloRect, haloRect.Height * 0.5f, Color.FromArgb((int)(135 * hover), 255, 255, 255), 1.4f);
            }
            int thumbAlpha = (int)(255 - 125 * hover);
            _renderer.FillRoundedRect(thumbRect, thumbRect.Height * 0.5f, Color.FromArgb(thumbAlpha, 255, 255, 255));
            if (hover > 0.02f)
            {
                _renderer.DrawRoundedRect(thumbRect, thumbRect.Height * 0.5f, Color.FromArgb((int)(170 * hover), 180, 235, 255), 1.1f);
            }

            var slideArea = new RectangleF(track.X - 8, y, track.Width + 16, SliderH);
            if (ControlVisible(slideArea))
                _renderer.AddHitRegion($"sld-{key}", slideArea, null, onSlide,
                    accessibleName: label, accessibleRole: AccessibleRole.Slider,
                    sliderValue: Math.Clamp(norm01, 0.0f, 1.0f), accessibleDescription: value);
            y += SliderH;
        }

        private void Segmented(string label, string sub, float x, ref float y, float w, string[] items, int activeIdx, string key,
            ThemeSpec theme, Action<int> onSelect)
        {
            // Russian labels and option names are wider than the English source. In Russian
            // the label sits above a full-width track instead of beside a narrow one, so no
            // option name is ever cut off. English keeps the original side-by-side layout.
            bool stacked = Localization.IsRussian;
            float segTitleH = Math.Max(20.0f, 19.0f * UiScale);
            float segSubH = Math.Max(14.0f, 16.0f * UiScale);
            float segRowH = SegH;
            if (!IsRowVisible(y, segRowH)) { y += segRowH; return; }
            _renderer.DrawTextStr(label, new RectangleF(x, y + 2, stacked ? w : 178.0f, segTitleH), 11.5f, true, theme.TextPrimary);
            _renderer.DrawTextStr(sub, new RectangleF(x, y + 2 + segTitleH, stacked ? w : 182.0f, stacked ? segSubH : Math.Max(14.0f, segRowH - segTitleH - 4.0f)), 9.0f, false, theme.TextFaint);
            float segL = stacked ? x : x + 186.0f;
            float segW = stacked ? w : Math.Max(60.0f, w - 186.0f);
            float trackY = stacked ? y + 2 + segTitleH + segSubH + 4.0f : y + 2;
            float pad = 3.0f;
            float innerW = segW - pad * 2.0f;
            float gap = 3.0f;
            float btnW = (innerW - (items.Length - 1) * gap) / items.Length;

            // Encased capsule track matching the Settings segmented pills
            var trackRect = new RectangleF(segL, trackY, segW, 28);
            _renderer.FillRoundedRect(trackRect, 14, theme.IsLight ? Color.FromArgb(14, 12, 12, 14) : Color.FromArgb(255, 20, 20, 22));
            _renderer.DrawRoundedRect(trackRect, 14, theme.IsLight ? Color.FromArgb(24, 12, 12, 14) : Color.FromArgb(24, 255, 255, 255), 1.0f);

            float anim = activeIdx >= 0 ? GetSeg(key, activeIdx) : -1.0f;
            if (activeIdx >= 0)
            {
                float pillX = segL + pad + Math.Clamp(anim, 0.0f, items.Length - 1) * (btnW + gap);
                _renderer.FillRoundedRect(new RectangleF(pillX, trackY + 3, btnW, 22), 11, theme.TextPrimary);
            }

            for (int i = 0; i < items.Length; ++i)
            {
                float bx = segL + pad + i * (btnW + gap);
                var rect = new RectangleF(bx, trackY + 3, btnW, 22);
                bool act = i == activeIdx;
                float hov = GetHover($"seg-{key}-{i}", _renderer.IsHovered(rect, _mouseX, _mouseY) && !act);
                if (!act && hov > 0.01f)
                    _renderer.FillRoundedRect(rect, 11, Color.FromArgb((int)(18 * hov), 255, 255, 255));
                Color fg = act ? ThemeSpec.AdaptiveInkForBackground(theme.TextPrimary) : Mix(theme.TextMuted, theme.TextPrimary, hov);
                _renderer.DrawTextStr(items[i], rect, 9.8f, act, fg, hAlign: StringAlignment.Center);
                int cap = i;
                if (ControlVisible(rect))
                {
                    _renderer.AddHitRegion($"seg-{key}-{i}", rect, () =>
                    {
                        _segTarget[key] = cap;
                        onSelect(cap);
                    }, accessibleName: label + ": " + items[i], accessibleRole: AccessibleRole.RadioButton,
                       toggleState: act, accessibleDescription: sub);
                }
            }
            y += segRowH;
        }

        private void AccentButton(string label, float x, float y, float w, ThemeSpec theme, Action onClick, bool enabled = true,
            string accessibleName = null)
        {
            if (!IsRowVisible(y, 32.0f)) return;
            var rect = new RectangleF(x, y, w, 32);
            float hover = enabled ? GetHover($"btn-{label}", _renderer.IsHovered(rect, _mouseX, _mouseY)) : 0.0f;
            if (enabled)
            {
                _renderer.FillRoundedRect(rect, 9, Mix(theme.Accent, Color.White, hover * 0.35f));
                _renderer.DrawTextStr(label, rect, 10.5f, true, ThemeSpec.AdaptiveInkForBackground(theme.Accent), hAlign: StringAlignment.Center);
            }
            else
            {
                _renderer.FillRoundedRect(rect, 9, Color.FromArgb(255, 30, 30, 34));
                _renderer.DrawTextStr(label, rect, 10.5f, false, Color.FromArgb(255, 110, 110, 116), hAlign: StringAlignment.Center);
            }
            if (enabled && ControlVisible(rect))
                _renderer.AddHitRegion($"btn-{label}", rect, onClick, accessibleName: accessibleName ?? label);
        }

        private void SmallButton(string label, float x, float y, float w, ThemeSpec theme, Action onClick, bool enabled = true,
            string accessibleName = null)
        {
            if (!IsRowVisible(y, 30.0f)) return;
            var rect = new RectangleF(x, y, w, 30);
            float hover = enabled ? GetHover($"btn-{label}", _renderer.IsHovered(rect, _mouseX, _mouseY)) : 0.0f;
            _renderer.FillRoundedRect(rect, 8, Color.FromArgb(enabled ? (int)(22 + 14 * hover) : 14, 255, 255, 255));
            _renderer.DrawTextStr(label, rect, 10.0f, true, enabled ? theme.TextPrimary : Color.FromArgb(255, 110, 110, 116), hAlign: StringAlignment.Center);
            if (enabled && ControlVisible(rect))
                _renderer.AddHitRegion($"btn-{label}", rect, onClick, accessibleName: accessibleName ?? label);
        }
    }
}
