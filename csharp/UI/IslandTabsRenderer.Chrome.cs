using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using RustPixel.Core;
using RustPixel.Rendering;
using RustPixel.Services;

namespace RustPixel.UI
{
    public static partial class IslandTabsRenderer
    {
        public static string GetWidgetIconName(string wid) => (wid ?? "").ToLowerInvariant() switch
        {
            "batteries" => "battery",
            "stats" => "cpu",
            "weather" => "cloud-sun",
            "calendar" => "calendar",
            "focus" => "timer",
            "clock" or "worldclock" or "analogclock" or "flipclock" or "dayclock" => "clock",
            "netspeed" => "activity",
            "nowplaying" => "music",
            "todo" => "check-square",
            "photos" => "image",
            "friends" => "users",
            "quote" => "quote",
            "countdown" => "hourglass",
            _ => "layout-grid"
        };

        public static string GetWidgetDisplayName(string wid) => (wid ?? "").ToLowerInvariant() switch
        {
            "batteries" => "Batteries",
            "stats" => "System stats",
            "weather" => "Weather",
            "calendar" => "Today",
            "focus" => "Focus timer",
            "clock" or "worldclock" => "World clock",
            "analogclock" => "Analog clock",
            "flipclock" => "Flip clock",
            "dayclock" => "Custom date",
            "netspeed" => "Net speed",
            "nowplaying" => "Now Playing",
            "todo" => "To-Do",
            "photos" => "Photos",
            "friends" => "Online friends",
            "quote" => "Daily quote",
            "countdown" => "Countdown",
            _ => wid ?? "Widget"
        };

        public static string PanelDisplayName(PanelId pid) => pid switch
        {
            PanelId.Music => "Music",
            PanelId.Web => "Web",
            PanelId.Notifications => "Notifications",
            PanelId.Chat => "Stream chat",
            PanelId.Shelf => "File shelf",
            PanelId.Clipboard => "Clipboard",
            PanelId.Widgets => "Widgets",
            PanelId.Controls => "Controls",
            PanelId.Launcher => "Launcher",
            PanelId.Calls => "Calls",
            PanelId.PhoneDeck => "Phone Deck",
            PanelId.Terminal => "Terminal",
            PanelId.GitHub => "GitHub",
            PanelId.AiChat => "AI Chat",
            PanelId.AiUsage => "AI Usage",
            PanelId.Discord => "Discord",
            PanelId.Files => "Files",
            PanelId.Wallpapers => "Wallpapers",
            PanelId.Memory => "Memory",
            _ => pid.ToString()
        };

        private static string GetButtonTooltip(string hitId, GlobalAppState state)
        {
            if (string.IsNullOrEmpty(hitId)) return "";
            if (hitId.StartsWith("pinw-", StringComparison.Ordinal))
            {
                string wid = hitId.Substring(5);
                return $"{GetWidgetDisplayName(wid)} · Right-click to unpin";
            }
            if (hitId.StartsWith("tab-", StringComparison.Ordinal) && int.TryParse(hitId.Substring(4), out int tid))
            {
                return (PanelId)tid switch
                {
                    PanelId.Music => "Music — Now playing, controls & lyrics",
                    PanelId.Web => "Web — Quick pinned browser apps",
                    PanelId.Notifications => "Notifications & live alerts",
                    PanelId.Chat => "Stream chat — Twitch & YouTube live chat",
                    PanelId.Shelf => "File shelf — Drag & drop files to hold or share",
                    PanelId.Clipboard => "Clipboard history & pinned clips",
                    PanelId.Widgets => "Widgets — Right-click any widget to pin to top",
                    PanelId.Controls => "Controls — Volume, brightness, mixer & Easy Snap",
                    PanelId.Launcher => "Quick launcher — 6 customizable app slots",
                    PanelId.Calls => "Microphone & calls — Mute toggle & live monitor",
                    PanelId.PhoneDeck => "Phone Deck — Connect your Android companion",
                    PanelId.Terminal => "Terminal — Quick command runner",
                    PanelId.GitHub => "GitHub — Repo notifications & pull requests",
                    PanelId.AiChat => "AI Chat — Ask questions without leaving your app",
                    PanelId.AiUsage => "AI Usage — Track token & model usage",
                    PanelId.Discord => "Discord — Voice status & quick mute/deafen",
                    PanelId.Memory => "RAM Optimizer — Free up memory & trim heavy apps",
                    _ => ""
                };
            }
            return hitId switch
            {
                "m-pal" => "Album gradient — Match notch background to song colors",
                "m-loop" => "Loop — Repeat the current track",
                "music-lyrics" => "Live lyrics — Show synced lyrics inside the notch",
                "music-lyrics-fs" => "Fullscreen lyrics — Open BetterLyrics overlay",
                "m-play" or "music-play" => "Play / Pause current media",
                "m-prev" or "music-prev" => "Previous track",
                "m-next" or "music-next" => "Next track",
                "music-scrub" => "Seek — Drag to scrub through the song",
                "top-settings" or "gear" => "RustPixel Settings",
                "top-mic-dot" => "Microphone active — Click to mute/unmute mic",
                "w-mode-tabs" => "Tabs view — Give each widget a full-size page",
                "w-mode-grid" => "Grid view — Show 4 widgets in a 2×2 grid",
                "w-bell" => "Reminders — View & create timed reminders",
                "pinw-unpin" => "Unpin this widget from the top bar",
                "ctrl-vol" => "Master volume — Drag to adjust",
                "ctrl-bright" => "Screen brightness — Drag to adjust",
                "ctrl-mixer" => "App volume mixer — Control each app individually",
                "ctrl-easysnap" => "Easy Snap — Window snapping zone layouts",
                "mem-clean" => "Smart Clean — Free background app RAM safely without stalling active apps",
                "mem-deep" => "Deep Clean (Admin) — Purge Windows Standby List, Modified Pages & File Cache",
                "mem-auto" => "Keep RAM Low — Continuously trims background RAM every 25s (active app safe)",
                _ when hitId.StartsWith("mem-trim-", StringComparison.Ordinal) => "Trim this app's unused RAM right now",
                _ when hitId.StartsWith("wtab-", StringComparison.Ordinal) => "Switch widget · Right-click to pin to notch top",
                _ => ""
            };
        }

        private static void RenderHoverTooltip(LiquidGlassRenderer r, GlobalAppState state, float cardLeft, float cardTop, float cardW, float cardH)
        {
            long now = Environment.TickCount64;
            if (!r.TryGetHoverRegion(state.PointerDipX, state.PointerDipY, out string hitId, out RectangleF hitRect) ||
                string.IsNullOrEmpty(hitId))
            {
                state.HoveredHitId = "";
                state.HoveredHitSinceMs = 0;
                state.HoveredHitRect = RectangleF.Empty;
                return;
            }

            if (!string.Equals(state.HoveredHitId, hitId, StringComparison.Ordinal))
            {
                state.HoveredHitId = hitId;
                state.HoveredHitSinceMs = now;
                state.HoveredHitRect = hitRect;
                return;
            }

            if (now - state.HoveredHitSinceMs < 3000) return;

            string tip = GetButtonTooltip(hitId, state);
            if (string.IsNullOrEmpty(tip)) return;

            float tipW = Math.Clamp(tip.Length * 5.8f + 22.0f, 96.0f, Math.Max(120.0f, cardW - 20.0f));
            float tipH = 22.0f;
            float tipX = Math.Clamp(hitRect.X + (hitRect.Width - tipW) * 0.5f, cardLeft + 10.0f, cardLeft + cardW - tipW - 10.0f);
            float tipY = hitRect.Bottom + 6.0f;
            if (tipY + tipH > cardTop + cardH - 6.0f)
                tipY = Math.Max(cardTop + 6.0f, hitRect.Top - tipH - 6.0f);

            var tipRect = new RectangleF(tipX, tipY, tipW, tipH);
            r.FillRoundedRect(tipRect, 9.0f, Color.FromArgb(242, 18, 19, 24));
            r.DrawRoundedRect(tipRect, 9.0f, Color.FromArgb(88, 255, 255, 255), 1.0f);
            r.DrawTextStr(tip, tipRect, 8.8f, true, Color.FromArgb(250, 245, 245, 248), hAlign: StringAlignment.Center);
        }

        private static float EaseHover(GlobalAppState state, string key, bool hovered)
        {
            float target = hovered ? 1.0f : 0.0f;
            state.HoverTargets[key] = target;
            if (!state.HoverAlphas.TryGetValue(key, out float val))
            {
                state.HoverAlphas[key] = target;
                return target;
            }
            return val;
        }

        private static Color LerpCol(Color a, Color b, float t)
        {
            t = Math.Clamp(t, 0.0f, 1.0f);
            return Color.FromArgb(
                (int)(a.A + (b.A - a.A) * t),
                (int)(a.R + (b.R - a.R) * t),
                (int)(a.G + (b.G - a.G) * t),
                (int)(a.B + (b.B - a.B) * t));
        }

        private static float BackOut(float u)
        {
            float x = u - 1.0f;
            return 1.0f + 2.1f * x * x * x + 1.1f * x * x;
        }

        private static void ComputeCoverSwoosh(GlobalAppState state, float timeSec, out float offsetX, out float scale, out float fade)
        {
            if (state.Settings.ReduceMotion) { offsetX = 0.0f; scale = 1.0f; fade = 1.0f; return; }
            float t = timeSec - state.SwapAtSec;
            int dir = state.SwapDir >= 0 ? 1 : -1;
            // Single-step smooth slide + crossfade (no double-flip or vanish-reappear)
            if (t >= 0.0f && t < 0.24f)
            {
                float u = t / 0.24f;
                float inv = 1.0f - u;
                float easeOut = 1.0f - inv * inv * inv;
                offsetX = dir * 12.0f * (1.0f - easeOut);
                scale = 0.94f + 0.06f * easeOut;
                fade = 0.25f + 0.75f * easeOut;
                return;
            }
            offsetX = 0.0f;
            scale = 1.0f;
            fade = 1.0f;
        }

        private static void ComputeSwapShift(GlobalAppState state, float timeSec, out float shiftY, out float fade)
        {
            if (state.Settings.ReduceMotion) { shiftY = 0.0f; fade = 1.0f; return; }
            float t = timeSec - state.SwapAtSec;
            if (t >= 0.0f && t < 0.14f)
            {
                float u = t / 0.14f;
                float easeIn = u * u;
                shiftY = -6.0f * easeIn;
                fade = 1.0f - easeIn;
                return;
            }
            if (t >= 0.14f && t < 0.42f)
            {
                float u = (t - 0.14f) / 0.28f;
                float inv = 1.0f - u;
                float easeOut = 1.0f - inv * inv * inv;
                shiftY = 8.0f * (1.0f - easeOut);
                fade = easeOut;
                return;
            }
            shiftY = 0.0f;
            fade = 1.0f;
        }

        private static float KickNudge(float kickSec, float timeSec, bool reduced)
        {
            if (reduced) return 0.0f;
            float t = timeSec - kickSec;
            if (t < 0.0f || t > 0.45f) return 0.0f;
            return t < 0.06f ? (t / 0.06f) : MathF.Exp(-(t - 0.06f) / 0.09f) * MathF.Cos((t - 0.06f) * 18.0f);
        }

        private static bool IsLocalMediaFile(MediaSessionState media)
        {
            if (media == null || !media.HasSession) return false;
            string t = (media.Title ?? "").Trim().ToLowerInvariant();
            if (t.EndsWith(".mp3") || t.EndsWith(".mp4") || t.EndsWith(".mkv") || t.EndsWith(".wav") ||
                t.EndsWith(".flac") || t.EndsWith(".m4a") || t.EndsWith(".aac") || t.EndsWith(".ogg") ||
                t.EndsWith(".avi") || t.EndsWith(".mov") || t.EndsWith(".webm") || t.EndsWith(".wmv"))
                return true;
            string app = (media.SourceAppId ?? "").ToLowerInvariant();
            if ((app.Contains("vlc") || app.Contains("zunevideo") || app.Contains("wmplayer") || app.Contains("mpv")) &&
                string.IsNullOrWhiteSpace(media.Artist))
                return true;
            return false;
        }

        private static Color AlbumArtistTint(Color dom, Color fallback)
        {
            float r = dom.R / 255.0f, g = dom.G / 255.0f, b = dom.B / 255.0f;
            float mx = MathF.Max(r, MathF.Max(g, b)), mn = MathF.Min(r, MathF.Min(g, b));
            float d = mx - mn;
            if (d < 0.04f) return fallback;
            float l = (mx + mn) * 0.5f;
            float s = l > 0.5f ? d / (2.0f - mx - mn) : d / (mx + mn);
            if (s < 0.12f) return fallback;
            float h = mx == r ? (g - b) / d + (g < b ? 6.0f : 0.0f)
                    : mx == g ? (b - r) / d + 2.0f
                    : (r - g) / d + 4.0f;
            h *= 60.0f;
            // Match island.js tintOf(): text at lightness 0.72, saturation boosted 1.1x
            float ns = Math.Clamp(s * 1.1f, 0.0f, 1.0f);
            float nl = 0.72f;
            float c = (1.0f - MathF.Abs(2.0f * nl - 1.0f)) * ns;
            float hp = ((h % 360.0f) + 360.0f) % 360.0f / 60.0f;
            float x = c * (1.0f - MathF.Abs(hp % 2.0f - 1.0f));
            float rr, gg, bb;
            if (hp < 1) { rr = c; gg = x; bb = 0; }
            else if (hp < 2) { rr = x; gg = c; bb = 0; }
            else if (hp < 3) { rr = 0; gg = c; bb = x; }
            else if (hp < 4) { rr = 0; gg = x; bb = c; }
            else if (hp < 5) { rr = x; gg = 0; bb = c; }
            else { rr = c; gg = 0; bb = x; }
            float m = nl - c * 0.5f;
            return Color.FromArgb(255,
                Math.Clamp((int)MathF.Round((rr + m) * 255.0f), 0, 255),
                Math.Clamp((int)MathF.Round((gg + m) * 255.0f), 0, 255),
                Math.Clamp((int)MathF.Round((bb + m) * 255.0f), 0, 255));
        }

        // Renders the active media square with smooth color-shifting gradient and
        // soft radial album glow while playing, settling cleanly when paused or idle.
        private static void RenderAnimatedMediaSquare(
            LiquidGlassRenderer r, GlobalAppState state, RectangleF rect, float radius,
            float playT, float timeSec, bool isResting)
        {
            var media = state.Media;
            Color dom = media.HasSession ? media.DominantColor : Color.FromArgb(255, 78, 179, 255);
            Color sec = media.HasSession ? media.SecondaryColor : Color.FromArgb(255, 26, 122, 240);
            float phase = (0.5f + 0.5f * MathF.Sin(timeSec * 2.4f)) * playT;
            float angle = (timeSec * 48.0f * playT + 35.0f) % 360.0f;
            Color c1 = LerpCol(dom, sec, phase);
            Color c2 = LerpCol(sec, Color.FromArgb(255, Math.Min(255, dom.R + 46), Math.Min(255, dom.G + 36), Math.Min(255, dom.B + 56)), 0.35f + 0.5f * phase);

            // Soft radial glow behind the expanded cover (matches island.js blur(22px) halo)
            if (!isResting && media.HasSession)
            {
                float glow = 0.55f * playT * state.AlbumBgEase * r.Opacity;
                if (glow > 0.01f)
                {
                    var halo = new RectangleF(rect.X - 28.0f, rect.Y - 28.0f, rect.Width + 56.0f, rect.Height + 56.0f);
                    using var gp = new GraphicsPath();
                    gp.AddEllipse(halo);
                    using var pgb = new PathGradientBrush(gp)
                    {
                        CenterColor = Color.FromArgb((int)Math.Clamp(glow * 145.0f, 0, 255), c1.R, c1.G, c1.B),
                        SurroundColors = new[] { Color.FromArgb(0, c1.R, c1.G, c1.B) }
                    };
                    r.G.FillPath(pgb, gp);
                }
            }

            if (media.HasSession && media.AlbumArt != null)
            {
                try
                {
                    using var covClip = r.CreateIslandOrNotchPath(rect.X, rect.Y, rect.Width, rect.Height, radius, 0.0f, EdgePlacement.TopCenter);
                    Region prevArtClip = r.G.Clip;
                    r.G.SetClip(covClip, CombineMode.Intersect);
                    r.G.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    r.G.DrawImage(media.AlbumArt, rect);
                    r.G.Clip = prevArtClip;
                    return;
                }
                catch { }
            }

            if (media.HasSession)
            {
                using var path = r.CreateIslandOrNotchPath(rect.X, rect.Y, rect.Width, rect.Height, radius, 0.0f, EdgePlacement.TopCenter);
                using var grad = new LinearGradientBrush(rect, c1, c2, angle);
                r.G.FillPath(grad, path);
                r.DrawLucideIcon("music", rect.X + rect.Width * 0.5f, rect.Y + rect.Height * 0.5f,
                    isResting ? 12.0f : 24.0f, ThemeSpec.AdaptiveInkForBackground(c1));
            }
            else
            {
                r.FillRoundedRect(rect, radius, Color.FromArgb(18, 255, 255, 255));
                r.DrawLucideIcon("music", rect.X + rect.Width * 0.5f, rect.Y + rect.Height * 0.5f,
                    isResting ? 12.0f : 24.0f, Color.FromArgb(135, 255, 255, 255));
            }
        }

        private static void RenderRestingFace(
            LiquidGlassRenderer r, GlobalAppState state,
            float left, float top, float width, float height, ThemeSpec theme, float timeSec)
        {
            // When collapsed into the slim top idling line, keep it a pure clean themed strip.
            if (height < 12.0f) return;

            var s = state.Settings;
            float cy = top + height * 0.5f;

            // 1. Fullscreen 10 Hz Game Strip (when Mode == SlimStrip)
            if (state.IsFullscreenGameActive && !state.IslandOpen && !state.ToastActive &&
                s.GameOverlayMasterEnabled && s.GameOverlayMode == GameOverlayMode.SlimStrip)
            {
                string line = "";
                if (s.GameStripShowFps)
                    line += state.Telemetry.FpsAvailable ? $"FPS {(int)state.Telemetry.Fps}   " : "FPS --   ";
                if (s.GameStripShowCpu)
                {
                    line += $"CPU {(int)state.Telemetry.CpuPercent}%";
                    if (s.GameStripShowTemps && state.Telemetry.CpuTempAvailable) line += $" {(int)state.Telemetry.CpuTempC}\u00B0";
                    line += "   ";
                }
                if (s.GameStripShowGpu) line += $"GPU {(int)state.Telemetry.GpuPercent}%   ";
                if (s.GameStripShowRam) line += $"RAM {(int)state.Telemetry.RamPercent}%   ";
                if (s.GameStripShowNet)
                {
                    line += s.GameStripNetInMbps
                        ? $"\u2193 {(state.Telemetry.NetDownKbps / 1000.0f):F1} Mbps   "
                        : $"\u2193 {(int)state.Telemetry.NetDownKbps} Kbps   ";
                }
                line += DateTime.Now.ToString("HH:mm");
                r.DrawTextStr(line, new RectangleF(left + 6, top, width - 12, height), 10.5f, true, theme.TextPrimary, mono: true, hAlign: StringAlignment.Center);
                return;
            }

            // 2. Top-Center Pop-Ups (Volume, Brightness, Mic Mute, Color Picker, Free Buff Alert, Reminder)
            if (state.ToastActive)
            {
                if (ConfigManager.GetTickMs() > state.ToastExpireMs && !state.ToastIsReminder)
                {
                    state.ToastActive = false;
                    state.ToastPopupType = TopPopupType.None;
                }
                else
                {
                    if (state.ToastPopupType == TopPopupType.Volume || state.ToastPopupType == TopPopupType.Brightness)
                    {
                        bool isVolume = state.ToastPopupType == TopPopupType.Volume;
                        float level = Math.Clamp((isVolume ? state.VolumeLevel : state.BrightnessLevel).Value, 0.0f, 1.0f);
                        if (isVolume) r.DrawVolumeLevelIcon(left + 20, cy, 20, level, state.MuteSlash.Value, theme.TextPrimary);
                        else r.DrawBrightnessLevelIcon(left + 20, cy, 20, level, theme.TextPrimary);
                        float trackL = left + 36, trackR = left + width - 48, trackW = Math.Max(20, trackR - trackL);
                        r.FillRoundedRect(new RectangleF(trackL, cy - 3, trackW, 6), 3, Color.FromArgb(46, 255, 255, 255));
                        float fillW = trackW * level;
                        if (fillW > 2) r.FillRoundedRect(new RectangleF(trackL, cy - 3, fillW, 6), 3, theme.TextPrimary);
                        r.DrawTextStr($"{(int)MathF.Round(level * 100.0f)}%", new RectangleF(trackR + 4, top, 40, height), 11.0f, true, theme.TextPrimary, mono: true, hAlign: StringAlignment.Far);
                        return;
                    }
                    if (state.ToastPopupType == TopPopupType.Charging)
                    {
                        // WinOrbit-smooth spring fade + Volume-Up style emerald green bar with lightning bolt
                        float toastAlpha = Math.Clamp(state.ToastSpring.Value / 100.0f, 0.0f, 1.0f);
                        float prevOp = r.Opacity;
                        r.Opacity = prevOp * toastAlpha;
                        float elapsed = Math.Max(0.0f, (ConfigManager.GetTickMs() - state.ToastStartMs) / 1000.0f);
                        // Smooth ease-out-back icon pop (0.65 -> 1.0 with tiny bounce)
                        float tPop = Math.Clamp(elapsed / 0.34f, 0.0f, 1.0f);
                        float back = 1.0f + 2.2f * MathF.Pow(tPop - 1.0f, 3.0f) + 1.2f * MathF.Pow(tPop - 1.0f, 2.0f);
                        float iconScale = 0.65f + 0.35f * Math.Clamp(back, 0.0f, 1.12f);

                        Color green = Color.FromArgb(255, 48, 209, 88);
                        Color brightGreen = Color.FromArgb(255, 134, 255, 168);
                        r.DrawLucideIcon("zap", left + 20.0f, cy, 14.5f * iconScale, brightGreen, 1.6f);

                        float trackL = left + 36.0f, trackR = left + width - 48.0f, trackW = Math.Max(24.0f, trackR - trackL);
                        r.FillRoundedRect(new RectangleF(trackL, cy - 3.0f, trackW, 6.0f), 3.0f, Color.FromArgb(42, 48, 209, 88));
                        float barEase = 1.0f - MathF.Pow(1.0f - Math.Clamp(elapsed / 0.42f, 0.0f, 1.0f), 3.0f);
                        float fillW = trackW * Math.Clamp(state.ToastProgress01, 0.06f, 1.0f) * (0.20f + 0.80f * barEase);
                        if (fillW > 2.0f)
                        {
                            r.FillRoundedRect(new RectangleF(trackL, cy - 3.0f, fillW, 6.0f), 3.0f, green);
                            float sheenX = trackL + ((elapsed * 1.15f) % 1.0f) * Math.Max(4.0f, fillW - 14.0f);
                            r.FillRoundedRect(new RectangleF(sheenX, cy - 3.0f, Math.Min(16.0f, fillW), 6.0f), 3.0f, Color.FromArgb(135, 224, 255, 234));
                        }
                        r.DrawTextStr(state.ToastTitle, new RectangleF(trackR + 4.0f, top, 40.0f, height), 11.0f, true, brightGreen, mono: true, hAlign: StringAlignment.Far);
                        r.Opacity = prevOp;
                        return;
                    }
                    if (state.ToastPopupType == TopPopupType.Usb ||
                        state.ToastPopupType == TopPopupType.Wifi ||
                        state.ToastPopupType == TopPopupType.Bluetooth ||
                        state.ToastPopupType == TopPopupType.AgentNudge)
                    {
                        // WinOrbit-style smooth concentric tile card:
                        // 1. Tile arrives first with an ease-out-back spring bounce (0.6 -> 1.0)
                        // 2. Title & subtitle glide in a beat behind (+55ms / +105ms)
                        float toastAlpha = Math.Clamp(state.ToastSpring.Value / 100.0f, 0.0f, 1.0f);
                        float prevOp = r.Opacity;
                        float elapsed = Math.Max(0.0f, (ConfigManager.GetTickMs() - state.ToastStartMs) / 1000.0f);

                        float tTile = Math.Clamp(elapsed / 0.36f, 0.0f, 1.0f);
                        float tileEase = 1.0f + 2.1f * MathF.Pow(tTile - 1.0f, 3.0f) + 1.1f * MathF.Pow(tTile - 1.0f, 2.0f);
                        float tileScale = 0.62f + 0.38f * Math.Clamp(tileEase, 0.0f, 1.10f);

                        float tTitle = Math.Clamp((elapsed - 0.055f) / 0.28f, 0.0f, 1.0f);
                        float titleEase = 1.0f - MathF.Pow(1.0f - tTitle, 3.0f);
                        float tSub = Math.Clamp((elapsed - 0.105f) / 0.28f, 0.0f, 1.0f);
                        float subEase = 1.0f - MathF.Pow(1.0f - tSub, 3.0f);

                        Color acc = state.ToastPopupType == TopPopupType.Bluetooth
                            ? Color.FromArgb(255, 10, 132, 255)
                            : state.ToastAccent;

                        // Concentric rounded icon tile scaled cleanly to the configured pill height
                        bool isAgentToast = state.ToastPopupType == TopPopupType.AgentNudge;
                        bool isNotchAiToast = isAgentToast && IsNotchAiName(state.ToastAppName);
                        float baseTile = Math.Clamp(height - 10.0f, 20.0f, 36.0f);
                        float tileSz = baseTile * tileScale;
                        float tileCx = left + 10.0f + baseTile * 0.5f;
                        var tileRect = new RectangleF(tileCx - tileSz * 0.5f, cy - tileSz * 0.5f, tileSz, tileSz);
                        float tileR = Math.Max(6.0f, tileSz * 0.30f);

                        r.Opacity = prevOp * toastAlpha * Math.Clamp(tTile * 1.8f, 0.0f, 1.0f);
                        if (!isAgentToast)
                        {
                            using (var tilePath = RoundedRectPath(tileRect, tileR))
                            {
                                using var grad = new LinearGradientBrush(
                                    tileRect,
                                    Color.FromArgb(Math.Clamp((int)(88 * r.Opacity), 0, 255), acc.R, acc.G, acc.B),
                                    Color.FromArgb(Math.Clamp((int)(36 * r.Opacity), 0, 255), acc.R, acc.G, acc.B),
                                    90.0f);
                                r.G.FillPath(grad, tilePath);
                                using var rimPen = new Pen(Color.FromArgb(Math.Clamp((int)(120 * r.Opacity), 0, 255), acc.R, acc.G, acc.B), 1.0f);
                                r.G.DrawPath(rimPen, tilePath);
                            }
                        }

                        if (state.ToastPopupType == TopPopupType.Usb)
                        {
                            r.DrawLucideIcon("usb", tileCx, cy, 16.5f * tileScale, acc, 1.75f);
                        }
                        else if (state.ToastPopupType == TopPopupType.Bluetooth)
                        {
                            r.DrawLucideIcon("bluetooth", tileCx, cy, 16.5f * tileScale, Color.FromArgb(255, 132, 196, 255), 1.8f);
                        }
                        else if (state.ToastPopupType == TopPopupType.AgentNudge)
                        {
                            if (isNotchAiToast)
                            {
                                // Simulated Notch AI alert keeps the green background with the crisp N logo
                                TryDrawAgentBadge(r, state.ToastAppName, tileRect);
                            }
                            else
                            {
                                // Real app/agent notifications: no colored background box — bigger app logo + tiny status outline
                                Bitmap realIcon = AppIcons.ForAppName(state.ToastAppName);
                                if (realIcon != null)
                                {
                                    float iconPad = Math.Max(2.0f, tileSz * 0.06f);
                                    var imgRect = new RectangleF(tileRect.X + iconPad, tileRect.Y + iconPad,
                                        Math.Max(4.0f, tileRect.Width - iconPad * 2.0f), Math.Max(4.0f, tileRect.Height - iconPad * 2.0f));
                                    r.G.InterpolationMode = InterpolationMode.HighQualityBicubic;
                                    r.G.DrawImage(realIcon, imgRect);
                                }
                                else if (!TryDrawAgentBadge(r, state.ToastAppName, RectangleF.Inflate(tileRect, -1.5f, -1.5f)))
                                {
                                    r.DrawLucideIcon("sparkles", tileCx, cy, 18.0f * tileScale, acc, 1.8f);
                                }
                                // Tiny status outline: green = finished, yellow = awaiting input, red = stopped
                                using (var outlinePath = RoundedRectPath(tileRect, tileR))
                                using (var outlinePen = new Pen(Color.FromArgb(Math.Clamp((int)(215 * r.Opacity), 0, 255), acc.R, acc.G, acc.B), 1.5f))
                                {
                                    r.G.DrawPath(outlinePen, outlinePath);
                                }
                            }
                        }
                        else // Wifi: smooth sequential expanding arcs inside the concentric tile
                        {
                            float wcy = cy + 5.5f * tileScale;
                            r.FillCircle(tileCx, wcy, 1.9f * tileScale, acc);
                            for (int a = 1; a <= 3; a++)
                            {
                                float arcT = Math.Clamp((elapsed - a * 0.08f) / 0.22f, 0.0f, 1.0f);
                                float rad = a * 4.2f * tileScale;
                                int alpha = Math.Clamp((int)((40 + 205 * arcT) * r.Opacity), 0, 255);
                                using var wp = new Pen(Color.FromArgb(alpha, acc.R, acc.G, acc.B), 1.65f)
                                {
                                    StartCap = LineCap.Round,
                                    EndCap = LineCap.Round
                                };
                                r.G.DrawArc(wp, tileCx - rad, wcy - rad, rad * 2.0f, rad * 2.0f, 225.0f, 90.0f);
                            }
                        }

                        // Staggered Title & Subtitle glide-in centered cleanly inside the configured pill height
                        float textX = left + 16.0f + baseTile;
                        float textW = Math.Max(40.0f, width - (textX - left) - 14.0f);
                        float titleDx = (1.0f - titleEase) * 8.0f;
                        float subDx = (1.0f - subEase) * 8.0f;
                        float titleH = Math.Min(18.0f, height * 0.46f);
                        float subH = Math.Min(15.0f, height * 0.40f);
                        float blockTop = top + Math.Max(2.0f, (height - (titleH + subH)) * 0.5f);

                        r.Opacity = prevOp * toastAlpha * titleEase;
                        r.DrawTextStr(state.ToastTitle, new RectangleF(textX + titleDx, blockTop, textW, titleH),
                            height < 36.0f ? 10.2f : 11.2f, true, theme.TextPrimary);

                        string subText = state.ToastPopupType == TopPopupType.Bluetooth
                            ? "Bluetooth \u00B7 Connected"
                            : state.ToastSubtitle;
                        r.Opacity = prevOp * toastAlpha * subEase;
                        r.DrawTextStr(subText, new RectangleF(textX + subDx, blockTop + titleH - 1.0f, textW, subH),
                            height < 36.0f ? 8.6f : 9.2f, false, theme.TextMuted);

                        r.Opacity = prevOp;
                        return;
                    }
                    if (state.ToastPopupType == TopPopupType.VerificationCode)
                    {
                        float toastAlpha = Math.Clamp(state.ToastSpring.Value / 100.0f, 0.0f, 1.0f);
                        float prevOp = r.Opacity;
                        float elapsed = Math.Max(0.0f, (ConfigManager.GetTickMs() - state.ToastStartMs) / 1000.0f);

                        // Ease-out-back pop animation for badge tile + staggered glide-in for sender & code
                        float tTile = Math.Clamp(elapsed / 0.36f, 0.0f, 1.0f);
                        float tileEase = 1.0f + 2.1f * MathF.Pow(tTile - 1.0f, 3.0f) + 1.1f * MathF.Pow(tTile - 1.0f, 2.0f);
                        float tileScale = 0.62f + 0.38f * Math.Clamp(tileEase, 0.0f, 1.10f);
                        float tText = Math.Clamp((elapsed - 0.06f) / 0.28f, 0.0f, 1.0f);
                        float textEase = 1.0f - MathF.Pow(1.0f - tText, 3.0f);

                        Color acc = state.ToastOtpCopied
                            ? Color.FromArgb(255, 48, 209, 88)
                            : theme.Accent;

                        // Left badge tile with animated lock/check icon
                        float baseTile = Math.Clamp(height - 10.0f, 22.0f, 34.0f);
                        float tileSz = baseTile * tileScale;
                        float tileCx = left + 10.0f + baseTile * 0.5f;
                        var tileRect = new RectangleF(tileCx - tileSz * 0.5f, cy - tileSz * 0.5f, tileSz, tileSz);
                        r.Opacity = prevOp * toastAlpha * Math.Clamp(tTile * 1.8f, 0.0f, 1.0f);
                        r.FillRoundedRect(tileRect, Math.Max(6.0f, tileSz * 0.30f), Color.FromArgb(52, acc.R, acc.G, acc.B));
                        r.DrawRoundedRect(tileRect, Math.Max(6.0f, tileSz * 0.30f), Color.FromArgb(145, acc.R, acc.G, acc.B), 1.1f);
                        r.DrawLucideIcon(state.ToastOtpCopied ? "check" : "lock",
                            tileCx, cy, Math.Clamp(tileSz * 0.46f, 11.0f, 16.5f), acc, 1.85f);

                        // Right "Copy" / "Copied" pill button
                        r.Opacity = prevOp * toastAlpha * textEase;
                        string btnLabel = state.ToastOtpCopied ? "Copied" : "Copy";
                        float copyW = MeasureButtonWidth(r, state, "Copied", 10.2f, true, 18.0f, 54.0f, 78.0f);
                        float copyH = Math.Clamp(height - 12.0f, 22.0f, 28.0f);
                        var copyBtn = new RectangleF(left + width - copyW - 10.0f, cy - copyH * 0.5f, copyW, copyH);
                        float cHov = EaseHover(state, "otp-copy", r.IsHovered(copyBtn, state.PointerDipX, state.PointerDipY));
                        Color btnFill = state.ToastOtpCopied
                            ? Color.FromArgb(240, 48, 209, 88)
                            : Color.FromArgb((int)(225 + 30 * cHov), theme.Accent.R, theme.Accent.G, theme.Accent.B);
                        r.FillRoundedRect(copyBtn, copyH * 0.5f, btnFill);
                        r.DrawTextStr(btnLabel, copyBtn, 10.2f, true,
                            ThemeSpec.AdaptiveInkForBackground(btnFill), hAlign: StringAlignment.Center);

                        string rawCode = state.ToastOtpCode ?? "";
                        r.AddHitRegion("otp-copy", copyBtn, () =>
                        {
                            if (!string.IsNullOrEmpty(rawCode))
                            {
                                try
                                {
                                    var th = new System.Threading.Thread(() =>
                                    {
                                        try { System.Windows.Forms.Clipboard.SetText(rawCode); } catch { }
                                    });
                                    th.SetApartmentState(System.Threading.ApartmentState.STA);
                                    th.Start();
                                    th.Join(400);
                                }
                                catch { }
                            }
                            lock (state.SyncRoot)
                            {
                                state.ToastOtpCopied = true;
                                state.ToastExpireMs = ConfigManager.GetTickMs() + 1400;
                            }
                            WindowsSystemHooks.RequestUiWake();
                        });

                        // Middle: sender/source on top + bold spaced verification code centered cleanly inside pill height
                        float textX = left + 16.0f + baseTile + (1.0f - textEase) * 8.0f;
                        float textW = Math.Max(52.0f, copyBtn.X - textX - 8.0f);
                        string senderLine = string.IsNullOrWhiteSpace(state.ToastTitle) ? "Verification Code" : state.ToastTitle;
                        string displayCode = rawCode.Length == 6 && long.TryParse(rawCode, out _)
                            ? rawCode.Substring(0, 3) + " " + rawCode.Substring(3, 3)
                            : rawCode;
                        float senderH = Math.Min(14.0f, height * 0.36f);
                        float codeH = Math.Min(20.0f, height * 0.54f);
                        float blockTop = top + Math.Max(2.0f, (height - (senderH + codeH)) * 0.5f);
                        r.DrawTextStr(senderLine, new RectangleF(textX, blockTop, textW, senderH),
                            height < 36.0f ? 8.2f : 9.0f, false, theme.TextMuted);
                        r.DrawTextStr(displayCode, new RectangleF(textX, blockTop + senderH - 1.0f, textW, codeH),
                            height < 36.0f ? 12.0f : 14.2f, true, theme.TextPrimary, mono: true);

                        r.Opacity = prevOp;
                        return;
                    }
                    if (state.ToastPopupType == TopPopupType.MicMute)
                    {
                        Color col = state.GlobalMicMuted ? Color.FromArgb(255, 255, 69, 58) : Color.FromArgb(255, 48, 209, 88);
                        r.DrawLucideIcon("mic", left + 18, cy, 14, col);
                        string timerStr = state.Sensors.MicCallStartMs > 0
                            ? FormatTimeSec((ConfigManager.GetTickMs() - state.Sensors.MicCallStartMs) / 1000.0)
                            : "0:00";
                        r.DrawTextStr(timerStr, new RectangleF(left + 32, top, 80, height), 11.5f, true, theme.TextPrimary, mono: true);
                        r.DrawTextStr(state.ToastTitle, new RectangleF(left + 110, top, width - 124, height), 12.0f, true, col, hAlign: StringAlignment.Far);
                        return;
                    }
                    if (state.ToastPopupType == TopPopupType.Update)
                    {
                        // Update published on GitHub: shows once per release with a
                        // one-click Update button that runs the normal verified install.
                        float toastAlpha = Math.Clamp(state.ToastSpring.Value / 100.0f, 0.0f, 1.0f);
                        float prevOp = r.Opacity;
                        r.Opacity = prevOp * toastAlpha;
                        Color acc = Color.FromArgb(255, 78, 179, 255);

                        float baseTile = Math.Clamp(height - 10.0f, 20.0f, 32.0f);
                        float tileCx = left + 10.0f + baseTile * 0.5f;
                        var tileRect = new RectangleF(tileCx - baseTile * 0.5f, cy - baseTile * 0.5f, baseTile, baseTile);
                        r.FillRoundedRect(tileRect, Math.Max(5.0f, baseTile * 0.30f), Color.FromArgb(58, acc.R, acc.G, acc.B));
                        r.DrawLucideIcon("download", tileCx, cy, Math.Clamp(baseTile * 0.52f, 11.0f, 16.0f), acc, 1.8f);

                        float btnW = MeasureButtonWidth(r, state, "Update", 10.2f, true, 18.0f, 56.0f, 82.0f);
                        float btnH = Math.Clamp(height - 12.0f, 22.0f, 28.0f);
                        var updateBtn = new RectangleF(left + width - btnW - 10.0f, cy - btnH * 0.5f, btnW, btnH);
                        r.FillRoundedRect(updateBtn, btnH * 0.5f, acc);
                        r.DrawTextStr("Update", updateBtn, 10.2f, true, Color.FromArgb(255, 12, 12, 14), hAlign: StringAlignment.Center);

                        float textX = left + 16.0f + baseTile;
                        float textW = Math.Max(40.0f, updateBtn.X - textX - 8.0f);
                        float titleH = Math.Min(16.0f, height * 0.44f);
                        float subH = Math.Min(14.0f, height * 0.36f);
                        float blockTop = top + Math.Max(2.0f, (height - (titleH + subH)) * 0.5f);
                        r.DrawTextStr(state.ToastTitle, new RectangleF(textX, blockTop, textW, titleH),
                            height < 36.0f ? 10.2f : 11.2f, true, theme.TextPrimary);
                        r.DrawTextStr(state.ToastSubtitle, new RectangleF(textX, blockTop + titleH - 1.0f, textW, subH),
                            height < 36.0f ? 8.6f : 9.2f, false, theme.TextMuted);

                        string tag = state.ToastUpdateTag;
                        r.AddHitRegion("toast-update", updateBtn, () =>
                        {
                            if (string.IsNullOrWhiteSpace(tag)) return;
                            lock (state.SyncRoot)
                            {
                                state.ToastActive = false;
                                state.ToastPopupType = TopPopupType.None;
                                state.ToastUpdateTag = "";
                            }
                            WindowsSystemHooks.RequestUiWake();
                            _ = AutoUpdater.InstallVersionAsync(tag, state);
                        }, accessibleName: "Update RustPixel", accessibleRole: AccessibleRole.PushButton);
                        r.Opacity = prevOp;
                        return;
                    }
                    if (state.ToastIsReminder)
                    {
                        r.FillCircle(left + 16, cy, 4.5f, state.ToastAccent);
                        r.DrawTextStr("\u23F0 " + state.ToastTitle, new RectangleF(left + 26, top + 4, width - 144, height - 8), 12.0f, true, theme.TextPrimary);
                        var snoozeBtn = new RectangleF(left + width - 114, top + 8, 54, height - 16);
                        var doneBtn = new RectangleF(left + width - 54, top + 8, 44, height - 16);
                        r.FillRoundedRect(snoozeBtn, 10, Color.FromArgb(36, 255, 255, 255));
                        r.DrawTextStr("Snooze", snoozeBtn, 10.5f, true, theme.TextPrimary, hAlign: StringAlignment.Center);
                        r.FillRoundedRect(doneBtn, 10, Color.FromArgb(235, 48, 209, 88));
                        r.DrawTextStr("Done", doneBtn, 10.5f, true, Color.FromArgb(255, 12, 12, 14), hAlign: StringAlignment.Center);

                        r.AddHitRegion("rem-snooze", snoozeBtn, () =>
                        {
                            foreach (var rem in state.Reminders)
                                if (rem.Id == state.ActiveReminderId) { rem.DueTimestampMs = ConfigManager.GetTickMs() + 600000; rem.Triggered = false; }
                            state.ToastActive = false;
                            state.ToastIsReminder = false;
                        });
                        r.AddHitRegion("rem-done", doneBtn, () =>
                        {
                            foreach (var rem in state.Reminders)
                                if (rem.Id == state.ActiveReminderId) rem.Completed = true;
                            state.ToastActive = false;
                            state.ToastIsReminder = false;
                        });
                        return;
                    }

                    string full = string.IsNullOrEmpty(state.ToastSubtitle) ? state.ToastTitle : $"{state.ToastTitle} \u00B7 {state.ToastSubtitle}";
                    bool drewToastImg = false;
                    float thumbSz = Math.Clamp(height - 8.0f, 20.0f, 30.0f);
                    var thumbRect = new RectangleF(left + 10.0f, cy - thumbSz * 0.5f, thumbSz, thumbSz);
                    lock (state.SyncRoot)
                    {
                        Bitmap toastImg = state.ToastPreviewImage;
                        if (toastImg != null)
                        {
                            using (var clipPath = RoundedRectPath(thumbRect, Math.Max(5.0f, thumbSz * 0.25f)))
                            {
                                var imgState = r.G.Save();
                                try
                                {
                                    r.G.SetClip(clipPath, CombineMode.Intersect);
                                    r.G.DrawImage(toastImg, thumbRect);
                                    drewToastImg = true;
                                }
                                catch { }
                                finally { r.G.Restore(imgState); }
                            }
                        }
                    }
                    if (drewToastImg)
                    {
                        r.DrawRoundedRect(thumbRect, Math.Max(5.0f, thumbSz * 0.25f), Color.FromArgb(90, 255, 255, 255), 0.9f);
                        r.DrawTextStr(full, new RectangleF(thumbRect.Right + 8.0f, top + 2, width - (thumbRect.Right - left) - 18.0f, height - 4), 11.4f, true, theme.TextPrimary);
                    }
                    else
                    {
                        r.FillCircle(left + 16, cy, 5.0f, state.ToastAccent);
                        r.DrawTextStr(full, new RectangleF(left + 28, top + 2, width - 26, height - 4), 11.5f, true, theme.TextPrimary);
                    }
                    return;
                }
            }

            // 3. Active Screen Recording Pill (`pill-rec`) or OBS Studio REC Pill
            if (state.IsRecordingScreen || (s.ShowObsRecPill && state.ObsRecordingActive))
            {
                long startMs = state.IsRecordingScreen ? state.RecordingStartMs : state.ObsRecordingStartMs;
                double elapsed = (ConfigManager.GetTickMs() - startMs) / 1000.0;
                r.FillCircle(left + 18, cy, 5.0f, Color.FromArgb(255, 255, 59, 48));
                string label = (state.IsRecordingScreen ? "REC " : "OBS REC ") + FormatTimeSec(elapsed);
                r.DrawTextStr(label, new RectangleF(left + 28, top, width - 92, height), 12.0f, true, theme.TextPrimary, mono: true);
                var stopBtn = new RectangleF(left + width - 58, top + 6, 48, height - 12);
                r.FillRoundedRect(stopBtn, 11, Color.FromArgb(230, 255, 59, 48));
                r.DrawTextStr("Stop", stopBtn, 11.0f, true, Color.White, hAlign: StringAlignment.Center);
                r.AddHitRegion("rec-stop", stopBtn, () =>
                {
                    if (state.IsRecordingScreen) WindowsSystemHooks.StopScreenRecording(state);
                    state.ObsRecordingActive = false;
                    state.RecSpring.SetTarget(0.0f, state.Settings.ReduceMotion);
                });
                return;
            }

            // 4. Live Volume-Reactive Mic Pill (opt-in via ShowVoiceWaveBar, never hijacks on ambient noise,
            //    auto-clears after 30s, and includes a 1-click Dismiss X button so it never gets in the way).
            long micNowMs = ConfigManager.GetTickMs();
            bool micWithinWindow = state.Sensors.MicCallStartMs <= 0 || (micNowMs - state.Sensors.MicCallStartMs) < 30_000L;
            bool showMicPill = s.ShowVoiceWaveBar &&
                               !state.MicPillDismissedForCall &&
                               state.Sensors.MicActive &&
                               micWithinWindow &&
                               !WindowsSystemHooks.IsDiscordMicApp(state.Sensors.MicAppName);
            if (showMicPill)
            {
                if (state.Sensors.MicCallStartMs <= 0) state.Sensors.MicCallStartMs = micNowMs;
                float level = state.GlobalMicMuted ? 0.0f : Math.Clamp(MathF.Pow(state.MicPeakSmoothed * 2.2f, 0.72f), 0.0f, 1.0f);
                Color dimGreen = Color.FromArgb(255, 28, 108, 56);
                Color brightGreen = Color.FromArgb(255, 118, 255, 156);
                Color micCol = state.GlobalMicMuted
                    ? Color.FromArgb(255, 255, 69, 58)
                    : LerpCol(dimGreen, brightGreen, level);

                // Volume-reactive halo + mic icon (clicking only the mic icon toggles mute)
                if (!state.GlobalMicMuted)
                {
                    r.FillCircle(left + 20.0f, cy, 9.5f + 3.5f * level, Color.FromArgb((int)(28 + 64 * level), micCol.R, micCol.G, micCol.B));
                }
                r.DrawLucideIcon("mic", left + 20.0f, cy, 14.5f, micCol, 1.9f);
                r.AddHitRegion("pill-mic-mute", new RectangleF(left + 4.0f, top, 32.0f, height), () => WindowsSystemHooks.ToggleGlobalMicMute(state));

                // Stacked elapsed timer + active app/purpose underneath
                string elapsed = FormatTimeSec(Math.Max(0.0, (micNowMs - state.Sensors.MicCallStartMs) / 1000.0));
                string micApp = string.IsNullOrWhiteSpace(state.Sensors.MicAppName) ? "Voice call" : state.Sensors.MicAppName;
                r.DrawTextStr(elapsed, new RectangleF(left + 38.0f, top + 3.0f, width - 118.0f, 19.0f), 12.2f, true, theme.TextPrimary, mono: true);
                r.DrawTextStr(micApp, new RectangleF(left + 38.0f, top + 20.0f, width - 118.0f, 16.0f), 10.0f, false, theme.TextMuted);

                // Right live voice-level bars + 1-click Dismiss (X) button
                if (state.GlobalMicMuted)
                {
                    r.DrawTextStr("Muted", new RectangleF(left + width - 86.0f, top, 52.0f, height), 10.8f, true, micCol, hAlign: StringAlignment.Far);
                }
                else
                {
                    float bx = left + width - 58.0f;
                    float[] weights = { 0.55f, 1.0f, 0.80f, 0.45f };
                    for (int b = 0; b < 4; ++b)
                    {
                        float bh = 4.0f + 13.0f * Math.Clamp(level * weights[b], 0.0f, 1.0f);
                        r.FillRoundedRect(new RectangleF(bx + b * 5.5f, cy - bh * 0.5f, 3.2f, bh), 1.6f, micCol);
                    }
                }
                var dismissBtn = new RectangleF(left + width - 26.0f, cy - 10.0f, 20.0f, 20.0f);
                r.FillCircle(dismissBtn.X + 10.0f, dismissBtn.Y + 10.0f, 8.5f, Color.FromArgb(46, 255, 255, 255));
                r.DrawLucideIcon("x", dismissBtn.X + 10.0f, dismissBtn.Y + 10.0f, 9.5f, theme.TextPrimary);
                r.AddHitRegion("pill-mic-dismiss", dismissBtn, () =>
                {
                    state.MicPillDismissedForCall = true;
                    WindowsSystemHooks.RequestUiWake();
                });
                return;
            }
            if (state.FocusTimerRunning && !state.Media.IsPlaying)
            {
                int total = Math.Max(60, state.FocusTimerTotalMin * 60);
                float frac = Math.Clamp(state.FocusTimerRemainingSec / (float)total, 0.0f, 1.0f);
                var miniRing = new RectangleF(left + 12.0f, cy - 7.5f, 15.0f, 15.0f);
                using (var tp = new Pen(Color.FromArgb(60, theme.TextPrimary.R, theme.TextPrimary.G, theme.TextPrimary.B), 1.8f))
                    r.G.DrawEllipse(tp, miniRing);
                using (var pp = new Pen(theme.TextPrimary, 1.8f))
                    r.G.DrawArc(pp, miniRing, -90.0f, 360.0f * frac);
                r.FillCircle(miniRing.X + 7.5f, miniRing.Y, 1.8f, theme.TextPrimary);
                r.DrawTextStr(FormatTimeSec(state.FocusTimerRemainingSec), new RectangleF(left + 32.0f, top, 56.0f, height), 11.2f, true, theme.TextPrimary, mono: true);
                string fLabel = string.IsNullOrWhiteSpace(state.FocusTimerLabel) ? "focus" : state.FocusTimerLabel;
                r.DrawTextStr(fLabel, new RectangleF(left + width - 78.0f, top, 64.0f, height), 10.6f, false, theme.TextMuted, hAlign: StringAlignment.Far);
                return;
            }

            // 4b. Resting Pill Left Side: Real Media (ONLY if HasSession) or Resting Info Face
            if (state.Media.HasSession && (s.RestingMode == RestingInfoMode.MediaOnly || state.Media.IsPlaying))
            {
                float playT = Math.Clamp(state.PlaySpring.Value / 100.0f, 0.0f, 1.0f);
                float artSz = Math.Clamp(height - 6.0f, 13.0f, 22.0f);
                var cov = new RectangleF(left + 7, cy - artSz * 0.5f, artSz, artSz);
                RenderAnimatedMediaSquare(r, state, cov, Math.Max(2.5f, 4.0f * s.CornerRadiusScale), playT, timeSec, isResting: true);
                DateTime now = DateTime.Now;
                string clockText = s.Use24HourClock ? now.ToString("HH:mm") : now.ToString("h:mm");
                float fontSz = height <= 22.0f ? 9.0f : 9.8f;
                bool showLiveRestingLyric = s.ShowLyricsOnRestingNotch && !s.NotchAutoHide &&
                                            state.Media.Lyrics.Count > 0 && state.Media.ActiveLyricIndex >= 0 &&
                                            state.Media.ActiveLyricIndex < state.Media.Lyrics.Count;
                if (showLiveRestingLyric)
                {
                    // Crisp rise-up animation whenever a new lyric line arrives
                    string lyricLine = state.Media.Lyrics[state.Media.ActiveLyricIndex].Text ?? "";
                    float elapsed = Math.Max(0.0f, timeSec - state.RestingLyricChangeSec);
                    float riseT = s.ReduceMotion ? 1.0f : Math.Clamp(elapsed / 0.34f, 0.0f, 1.0f);
                    float ease = 1.0f - MathF.Pow(1.0f - riseT, 3.0f);
                    float dy = (1.0f - ease) * 10.0f;
                    float prevOp = r.Opacity;
                    var clipRect = new RectangleF(left + artSz + 10, top, Math.Max(48, width - artSz - 52), height);
                    var lyrState = r.G.Save();
                    try
                    {
                        r.G.SetClip(clipRect, CombineMode.Intersect);
                        r.Opacity = prevOp * Math.Clamp(0.15f + 0.85f * ease, 0.0f, 1.0f);
                        r.DrawTextStr(lyricLine, new RectangleF(clipRect.X, clipRect.Y + dy, clipRect.Width, clipRect.Height),
                            10.4f, true, Color.FromArgb(255, 250, 250, 252), hAlign: StringAlignment.Center);
                    }
                    finally
                    {
                        r.Opacity = prevOp;
                        r.G.Restore(lyrState);
                    }
                }
                else if (s.ShowSongTitleInClosedPill && !string.IsNullOrEmpty(state.Media.Title))
                {
                    float titleW = s.ShowIdleClock ? Math.Max(32, width - artSz - 94) : Math.Max(32, width - artSz - 52);
                    r.DrawTextStr(state.Media.Title, new RectangleF(left + artSz + 12, top, titleW, height), fontSz, false, Color.FromArgb(255, 244, 242, 238), hAlign: StringAlignment.Near);
                    if (s.ShowIdleClock)
                        r.DrawTextStr(clockText, new RectangleF(left + width - 78, top, 40, height), fontSz, true, Color.FromArgb(200, 230, 228, 224), hAlign: StringAlignment.Far);
                }
                else if (s.RestingMode == RestingInfoMode.Time && s.ShowIdleClock)
                {
                    r.DrawTextStr(clockText, new RectangleF(left + artSz + 12, top, Math.Max(36, width - artSz - 52), height), fontSz, true, Color.FromArgb(255, 244, 242, 238), hAlign: StringAlignment.Center);
                }
            }
            else
            {
                DateTime now = DateTime.Now;
                string timeStr = s.ShowIdleClock ? (s.Use24HourClock ? now.ToString("HH:mm") : now.ToString("h:mm tt")) : "";
                string infoText = s.RestingMode switch
                {
                    RestingInfoMode.Date => now.ToString("ddd, MMM d"),
                    RestingInfoMode.Weather => $"{((now.Hour < 6 || now.Hour >= 19) ? "\u263D" : "\u2600")} {s.WeatherTempC}\u00B0",
                    RestingInfoMode.Battery => WindowsSystemHooks.HasBattery
                        ? $"\u26A1 {state.Telemetry.BatteryPercent}%"
                        : now.ToString("ddd, MMM d"),
                    RestingInfoMode.CpuTemp => $"CPU {(int)state.Telemetry.CpuPercent}% \u00B7 RAM {(int)state.Telemetry.RamPercent}%",
                    RestingInfoMode.NextEvent => string.IsNullOrWhiteSpace(s.UpcomingMeetingTitle) ? timeStr : s.UpcomingMeetingTitle,
                    RestingInfoMode.PixelPet => ((int)(timeSec * 2) % 2 == 0) ? "(\u2022\u03C9\u2022)" : "(^\u03C9^)",
                    RestingInfoMode.Time => timeStr,
                    _ => timeStr // MediaOnly idle: show crisp live clock (or blank if user hid Idle Clock)
                };
                if (!string.IsNullOrEmpty(infoText))
                {
                    float fontSz = height <= 22.0f ? 9.2f : 10.2f;
                    r.DrawTextStr(infoText, new RectangleF(left + 14, top, Math.Max(40, width - 54), height), fontSz, true, theme.TextPrimary, mono: s.RestingMode == RestingInfoMode.MediaOnly || s.RestingMode == RestingInfoMode.Time);
                }
            }
            if (state.Sensors.CamActive || state.Sensors.ScreenActive)
            {
                Color dotCol = Color.FromArgb(255, 255, 159, 10);
                r.FillCircle(left + width - 48, cy, 3.8f, dotCol);
                string app = state.Sensors.CamAppName;
                r.DrawTextStr(app, new RectangleF(left + 40, top, width - 94, height), 10.5f, false, dotCol, mono: true, hAlign: StringAlignment.Far);
            }

            // 6. Right side: ALWAYS the four-column visualizer.
            // Color: music's dominant color when a media session exists, else theme accent.
            // State: 4 resting squares along the bottom when idle or paused; smooth staggered
            // 4-bar motion while audio plays so all 4 never peg at the top or rest together.
            {
                float right = left + width - 10.0f;
                bool hasLiveAudio = state.AudioPeakSmoothed > 0.014f;
                bool playing = (state.Media.HasSession && state.Media.IsPlaying) || hasLiveAudio;
                // High-legibility pastel/luminous album tint so the 4-column pixel visualizer is ALWAYS readable
                Color rawVis = state.Media.HasSession ? state.Media.DominantColor : theme.Accent;
                Color baseVis = state.Media.HasSession
                    ? AlbumArtistTint(rawVis, Color.FromArgb(255, 196, 206, 255))
                    : rawVis;
                // Guarantee bright contrast (>= 175 average brightness) over the blurred album color wash
                if (state.Media.HasSession && (baseVis.R + baseVis.G + baseVis.B) < 510)
                {
                    baseVis = Color.FromArgb(255,
                        Math.Min(255, baseVis.R + 70),
                        Math.Min(255, baseVis.G + 70),
                        Math.Min(255, baseVis.B + 78));
                }
                Color visCol = Color.FromArgb((int)Math.Clamp(r.Opacity * 255.0f, 0, 255),
                    baseVis.R, baseVis.G, baseVis.B);
                using var visBrush = new SolidBrush(visCol);
                for (int i = 0; i < 4; ++i)
                {
                    float lvl = 0.0f;
                    if (!playing && !s.ReduceMotion)
                    {
                        // Idle: a slow staggered breathing keeps the resting pill alive
                        // without pretending any audio is playing.
                        float breath = 0.5f + 0.5f * MathF.Sin(timeSec * 1.5f - i * 0.7f);
                        lvl = 0.14f + 0.30f * breath;
                    }
                    if (playing)
                    {
                        if (s.ReduceMotion)
                        {
                            lvl = i switch { 0 => 0.42f, 1 => 0.74f, 2 => 0.56f, _ => 0.34f };
                        }
                        else
                        {
                            // Staggered quadrature phases so at least one bar is mid/high and one is low,
                            // never all 4 touching the ceiling and never all 4 resting while audio plays.
                            float phaseA = timeSec * (3.4f + i * 0.62f) + i * 1.57f;
                            float phaseB = timeSec * (2.1f + (3 - i) * 0.48f) + i * 2.25f;
                            float wave = 0.5f + 0.32f * MathF.Sin(phaseA) + 0.18f * MathF.Cos(phaseB);
                            float energy = hasLiveAudio
                                ? Math.Clamp(0.74f + MathF.Min(0.24f, state.AudioPeakSmoothed * 0.55f), 0.74f, 0.98f)
                                : 0.80f;
                            float maxCap = i switch { 0 => 0.78f, 1 => 0.90f, 2 => 0.84f, _ => 0.72f };
                            lvl = Math.Clamp((0.24f + 0.62f * wave) * energy, 0.24f, maxCap);
                        }
                    }

                    if (s.Visualizer == VisualizerStyle.Pixels)
                    {
                        float cell = height <= 22.0f ? 2.2f : 3.0f;
                        float gap = height <= 22.0f ? 1.0f : 1.5f;
                        int count = playing ? Math.Clamp((int)MathF.Round(lvl * 4.0f), 1, 4)
                                            : Math.Clamp((int)MathF.Round(lvl * 4.0f), 1, 2);
                        float bx = right - (4 - i) * (cell + 2.2f);
                        float bottom = cy + (4 * (cell + gap) - gap) * 0.5f;
                        for (int p = 0; p < count; ++p)
                            r.G.FillRectangle(visBrush, bx, bottom - (p + 1) * cell - p * gap, cell, cell);
                    }
                    else
                    {
                        float maxBarH = height <= 22.0f ? 11.5f : 15.5f;
                        float bh = Math.Max(3.0f, maxBarH * lvl);
                        float bx = right - (4 - i) * 5.6f;
                        float by = playing ? (cy - bh * 0.5f) : (cy + maxBarH * 0.34f - (bh - 2.6f));
                        r.FillRoundedRect(new RectangleF(bx, by, 2.8f, bh), 1.4f, visCol);
                    }
                }
            }
        }

        // Extra width the active language needs on top of an English width. English
        // returns 0, so an English surface keeps its exact pixel size.
        private static float TranslatedExtra(
            LiquidGlassRenderer r, GlobalAppState state, string english, float fontSizeDip, bool bold)
        {
            float en = MeasureButtonWidth(r, state, english, fontSizeDip, bold, 0.0f, 0.0f, 400.0f);
            float tr = MeasureButtonWidth(r, state, Localization.T(english), fontSizeDip, bold, 0.0f, 0.0f, 400.0f);
            return Math.Max(0.0f, tr - en);
        }

        private static float MeasureButtonWidth(
            LiquidGlassRenderer r, GlobalAppState state, string text, float fontSizeDip,
            bool bold, float horizontalPad, float minW, float maxW)
        {
            float scale = Math.Clamp(state.Settings.TextScale, 0.85f, 1.5f) *
                          Math.Clamp(r.TextScaleMultiplier, 0.72f, 2.2f);
            float measured = minW;
            try
            {
                using var f = UiFonts.Get(Math.Max(7.5f, fontSizeDip * scale), bold, mono: false);
                measured = r.G.MeasureString(text ?? "", f, int.MaxValue, StringFormat.GenericTypographic).Width + horizontalPad;
            }
            catch { }
            return Math.Clamp(measured, minW, Math.Max(minW, maxW));
        }

        private static void RenderTopTabBar(
            LiquidGlassRenderer r, GlobalAppState state,
            float cardLeft, float cardTop, float cardWidth, ThemeSpec theme, Action onOpenSettings)
        {
            string[] icons = { "music", "globe", "bell", "message-circle", "folder", "clipboard", "layout-grid", "sliders-horizontal", "grip-horizontal", "headphones", "smartphone", "terminal", "github", "chatgpt", "cpu", "discord", "file-text", "image", "zap" };
            var order = state.Settings.PanelOrder;
            int actualCount = order?.Count ?? 0;
            var pinnedWidgets = state.Settings.PinnedNotchWidgets;
            int pinnedCount = pinnedWidgets?.Count ?? 0;
            int totalTabs = Math.Max(1, actualCount + pinnedCount);
            // Scale top tab icons & spacing naturally with both card width and customizable TabIconSizePercent!
            float userIconScale = Math.Clamp(state.Settings.TabIconSizePercent / 100.0f, 0.70f, 1.60f);
            float cardScale = Math.Clamp(cardWidth / 492.0f, 0.85f, 1.45f);
            float iconScale = Math.Clamp(userIconScale * cardScale, 0.72f, 1.75f);
            float maxRowW = Math.Max(80.0f, cardWidth - 46.0f);
            float desiredSpacing = 22.0f * iconScale;
            float spacing = Math.Clamp(maxRowW / totalTabs, 12.0f, Math.Max(21.0f, desiredSpacing));
            float tabHitW = Math.Clamp(spacing, 12.0f, 34.0f);
            float tabStart = Math.Max(18.0f, cardWidth * 0.5f - (totalTabs * spacing + 10.0f) * 0.5f);
            float tabY = cardTop + 13.0f;
            float gearX = Math.Min(cardLeft + cardWidth - 16.0f, cardLeft + tabStart + totalTabs * spacing + 10.0f);
            bool inDiscordVc = state.Discord.InVoice && !string.IsNullOrWhiteSpace(state.Discord.ChannelName);
            bool showMicDot = (state.Sensors.MicActive || inDiscordVc) && tabStart > 28.0f;

            // Top-left active mic / Discord VC status indicator (shows live VC name right next to the dot!)
            if (showMicDot)
            {
                Color micDotCol = (state.GlobalMicMuted || (inDiscordVc && state.Discord.SelfMute))
                    ? Color.FromArgb(255, 255, 69, 58)
                    : (inDiscordVc && state.Discord.SelfDeaf
                        ? Color.FromArgb(255, 255, 214, 10)
                        : Color.FromArgb(255, 48, 209, 88));
                var micDotRect = new RectangleF(cardLeft + 12.0f, tabY - 7.0f, 14.0f, 14.0f);
                r.FillCircle(micDotRect.X + 7.0f, micDotRect.Y + 7.0f, 4.2f, micDotCol);

                if (inDiscordVc)
                {
                    float availVcW = Math.Max(0.0f, (cardLeft + tabStart - 10.0f) - (micDotRect.Right + 3.0f));
                    if (availVcW >= 34.0f)
                    {
                        string vcLabel = EndEllipsis(state.Discord.ChannelName.Trim(), Math.Max(5, (int)(availVcW / 6.2f)));
                        float pillW = Math.Min(availVcW, Math.Max(34.0f, vcLabel.Length * 6.0f + 12.0f));
                        var vcPill = new RectangleF(micDotRect.Right + 2.0f, tabY - 8.5f, pillW, 17.0f);
                        r.FillRoundedRect(vcPill, 8.5f, Color.FromArgb(34, micDotCol.R, micDotCol.G, micDotCol.B));
                        r.DrawRoundedRect(vcPill, 8.5f, Color.FromArgb(80, micDotCol.R, micDotCol.G, micDotCol.B), 0.9f);
                        r.DrawTextStr(vcLabel, new RectangleF(vcPill.X + 5.0f, vcPill.Y, vcPill.Width - 10.0f, vcPill.Height),
                            8.6f, true, theme.TextPrimary);
                        r.AddHitRegion("top-vc-pill", new RectangleF(micDotRect.X, vcPill.Y, vcPill.Right - micDotRect.X, vcPill.Height),
                            () => state.SelectPanel(PanelId.Discord));
                    }
                    else
                    {
                        r.AddHitRegion("top-mic-dot", micDotRect, () => state.SelectPanel(PanelId.Discord));
                    }
                }
                else
                {
                    r.AddHitRegion("top-mic-dot", micDotRect, () => WindowsSystemHooks.ToggleGlobalMicMute(state));
                }

                if (r.IsHovered(micDotRect, state.PointerDipX, state.PointerDipY))
                {
                    string app = inDiscordVc
                        ? $"Discord VC · {state.Discord.ChannelName}"
                        : (string.IsNullOrWhiteSpace(state.Sensors.MicAppName) ? "Microphone active" : $"Microphone, {state.Sensors.MicAppName}");
                    float tipW = Math.Clamp(app.Length * 6.4f + 18.0f, 100.0f, 210.0f);
                    var tipRect = new RectangleF(cardLeft + 12.0f, tabY + 11.0f, tipW, 20.0f);
                    r.FillRoundedRect(tipRect, 10.0f, Color.FromArgb(242, 22, 22, 25));
                    r.DrawRoundedRect(tipRect, 10.0f, Color.FromArgb(72, micDotCol.R, micDotCol.G, micDotCol.B), 1.0f);
                    r.DrawTextStr(app, tipRect, 9.2f, true, Color.White, hAlign: StringAlignment.Center);
                }
            }

            for (int i = 0; i < actualCount; ++i)
            {
                PanelId pid = order[i];
                float cx = cardLeft + tabStart + i * spacing;
                bool isActive = state.ActivePanel == pid && string.IsNullOrEmpty(state.ActivePinnedWidgetId);
                int idx = Math.Clamp((int)pid, 0, icons.Length - 1);
                // paper(1) active, paper(.4) at rest: Geist's own paper colour, not a blend
                Color iconCol = isActive
                    ? theme.TextPrimary
                    : Color.FromArgb(102, theme.TextPrimary.R, theme.TextPrimary.G, theme.TextPrimary.B);
                float tabIconSz = Math.Clamp(15.0f * iconScale, 11.5f, Math.Min(23.0f, spacing - 2.5f));
                if (icons[idx] == "discord") tabIconSz *= 0.84f;
                r.DrawLucideIcon(icons[idx], cx, tabY, tabIconSz, iconCol, 1.75f);

                if (isActive)
                {
                    // a 2.64 DIP square, not a dot
                    using (var dotBrush = new SolidBrush(theme.Accent))
                        r.G.FillRectangle(dotBrush, cx - 1.32f, tabY + 6.0f + 3.84f, 2.64f, 2.64f);
                }
                if (pid == PanelId.Chat && state.Settings.StreamChatEnabled)
                {
                    r.FillCircle(cx + 5.5f, tabY - 5.0f, 2.6f, Color.FromArgb(255, 255, 59, 48));
                }
                if (pid == PanelId.Notifications)
                {
                    bool needsInput = state.Agents.Exists(a => a.NeedsInput);
                    bool almostDone = state.Agents.Exists(a => a.IsAlmostDone);
                    if (needsInput) r.FillCircle(cx + 5.5f, tabY - 5.0f, 2.8f, Color.FromArgb(255, 255, 159, 10));
                    else if (almostDone) r.FillCircle(cx + 5.5f, tabY - 5.0f, 2.8f, Color.FromArgb(255, 48, 209, 88));
                }

                r.AddHitRegion($"tab-{idx}", new RectangleF(cx - tabHitW * 0.5f, cardTop + 2.0f, tabHitW, 25.0f), () =>
                {
                    state.ShowCalendarInIsland = false;
                    state.SelectPanel(pid);
                }, accessibleName: PanelDisplayName(pid), accessibleRole: AccessibleRole.PageTab,
                   toggleState: isActive, accessibleDescription: GetButtonTooltip($"tab-{idx}", state));
            }

            // Dedicated top-bar icon tabs for widgets the user pinned to the top of the notch
            for (int pi = 0; pi < pinnedCount; ++pi)
            {
                string wid = pinnedWidgets[pi];
                float cx = cardLeft + tabStart + (actualCount + pi) * spacing;
                bool isActive = state.ActivePanel == PanelId.Widgets &&
                                string.Equals(state.ActivePinnedWidgetId, wid, StringComparison.OrdinalIgnoreCase);
                Color iconCol = isActive
                    ? theme.TextPrimary
                    : Color.FromArgb(118, theme.TextPrimary.R, theme.TextPrimary.G, theme.TextPrimary.B);
                float tabIconSz = Math.Clamp(14.5f * iconScale, 11.5f, Math.Min(22.0f, spacing - 2.5f));
                r.DrawLucideIcon(GetWidgetIconName(wid), cx, tabY, tabIconSz, iconCol, 1.75f);

                if (isActive)
                {
                    using (var dotBrush = new SolidBrush(theme.Accent))
                        r.G.FillRectangle(dotBrush, cx - 1.32f, tabY + 6.0f + 3.84f, 2.64f, 2.64f);
                }

                string capWid = wid;
                r.AddHitRegion($"pinw-{capWid}", new RectangleF(cx - tabHitW * 0.5f, cardTop + 2.0f, tabHitW, 25.0f), () =>
                {
                    state.SelectPinnedWidget(capWid);
                }, accessibleName: "Pinned widget: " + GetWidgetDisplayName(wid), accessibleRole: AccessibleRole.PageTab,
                   toggleState: isActive);
            }

            // divider, then the gear, scaling smoothly with the top icons
            float gearSz = Math.Clamp(14.2f * iconScale, 12.0f, 21.0f);
            using (var divBrush = new SolidBrush(Color.FromArgb(46, theme.TextPrimary.R, theme.TextPrimary.G, theme.TextPrimary.B)))
                r.G.FillRectangle(divBrush, gearX - 16.5f, tabY - 5.4f, 1.0f, 10.8f);
            r.DrawLucideIcon("settings", gearX, tabY, gearSz,
                Color.FromArgb(102, theme.TextPrimary.R, theme.TextPrimary.G, theme.TextPrimary.B));
            r.AddHitRegion("tab-settings", new RectangleF(gearX - 11.0f, cardTop + 2.0f, 22.0f, 25.0f), onOpenSettings);

            if (state.IsRecordingScreen)
            {
                var stopRec = new RectangleF(cardLeft + cardWidth - 58.0f, tabY - 9.0f, 44.0f, 18.0f);
                r.FillRoundedRect(stopRec, 9.0f, Color.FromArgb(235, 255, 59, 48));
                r.DrawTextStr("\u25CF Stop", stopRec, 9.5f, true, Color.White, hAlign: StringAlignment.Center);
                r.AddHitRegion("tab-stop-rec", stopRec, () =>
                {
                    state.IsRecordingScreen = false;
                    state.RecSpring.SetTarget(0.0f, state.Settings.ReduceMotion);
                });
            }
        }

        private static bool IsNotchAiName(string appName)
        {
            string key = (appName ?? "").Trim().ToLowerInvariant();
            return key == "notchai" || key == "notch ai" || key.Contains("notchai") || key.Contains("notch ai");
        }

        private static bool IsAgentStatusColor(Color c)
        {
            // Finished green (48,209,88), awaiting input yellow (255,214,10)/(255,159,10), stopped red (255,69,58)
            bool isGreen = c.R == 48 && c.G == 209 && c.B == 88;
            bool isYellow = (c.R == 255 && c.G == 214 && c.B == 10) || (c.R == 255 && c.G == 159 && c.B == 10);
            bool isRed = c.R == 255 && c.G == 69 && c.B == 58;
            return isGreen || isYellow || isRed;
        }

        // Coding-agent CLIs usually run inside Windows Terminal or as an npm shim, so the
        // shell often has no icon to hand back. Draw their own mark instead of a plain bell.
        private static bool TryDrawAgentBadge(LiquidGlassRenderer r, string appName, RectangleF rect)
        {
            string key = (appName ?? "").Trim().ToLowerInvariant();
            if (key.Length == 0) return false;
            float cx = rect.X + rect.Width * 0.5f;
            float cy = rect.Y + rect.Height * 0.5f;
            float rad = Math.Max(6.0f, rect.Width * 0.28f);

            if (IsNotchAiName(key))
            {
                // Notch AI: crisp geometric white 'N' mark on a green rounded background
                using (var bgPath = RoundedRectPath(rect, rad))
                using (var bgGrad = new LinearGradientBrush(
                    rect,
                    Color.FromArgb(Math.Clamp((int)(255 * r.Opacity), 0, 255), 52, 214, 94),
                    Color.FromArgb(Math.Clamp((int)(255 * r.Opacity), 0, 255), 32, 174, 70),
                    90.0f))
                {
                    r.G.FillPath(bgGrad, bgPath);
                }
                float hw = rect.Width * 0.21f;
                float hh = rect.Height * 0.24f;
                float stroke = Math.Max(2.2f, rect.Width * 0.085f);
                using (var nPath = new GraphicsPath())
                {
                    nPath.AddLine(cx - hw, cy + hh, cx - hw, cy - hh);
                    nPath.AddLine(cx - hw, cy - hh, cx + hw, cy + hh);
                    nPath.AddLine(cx + hw, cy + hh, cx + hw, cy - hh);
                    using var nPen = new Pen(Color.FromArgb(Math.Clamp((int)(255 * r.Opacity), 0, 255), 255, 255, 255), stroke)
                    {
                        StartCap = LineCap.Round,
                        EndCap = LineCap.Round,
                        LineJoin = LineJoin.Round
                    };
                    r.G.DrawPath(nPen, nPath);
                }
                return true;
            }

            if (key.Contains("claude"))
            {
                r.FillRoundedRect(rect, 10.0f, Color.FromArgb(255, 217, 119, 87));
                float ray = rect.Width * 0.27f;
                for (int i = 0; i < 4; ++i)
                {
                    float a = i * MathF.PI / 4.0f;
                    float dx = MathF.Cos(a) * ray;
                    float dy = MathF.Sin(a) * ray;
                    r.DrawLine(cx - dx, cy - dy, cx + dx, cy + dy, Color.FromArgb(255, 255, 246, 241), 2.0f);
                }
                return true;
            }

            if (key.Contains("gemini"))
            {
                // Official Google Gemini 4-point sparkle star on deep indigo tile
                r.FillRoundedRect(rect, 10.0f, Color.FromArgb(255, 20, 24, 42));
                float arm = rect.Width * 0.31f;
                float mid = arm * 0.24f;
                var pts = new[]
                {
                    new PointF(cx, cy - arm),
                    new PointF(cx + mid, cy - mid),
                    new PointF(cx + arm, cy),
                    new PointF(cx + mid, cy + mid),
                    new PointF(cx, cy + arm),
                    new PointF(cx - mid, cy + mid),
                    new PointF(cx - arm, cy),
                    new PointF(cx - mid, cy - mid)
                };
                using var gp = new GraphicsPath();
                gp.AddPolygon(pts);
                using var gb = new LinearGradientBrush(rect, Color.FromArgb(255, 66, 133, 244), Color.FromArgb(255, 217, 101, 112), 45.0f);
                r.G.FillPath(gb, gp);
                return true;
            }

            if (key.Contains("antigravity"))
            {
                // Google Antigravity stylized blue-violet orbital 'A' chevron mark
                r.FillRoundedRect(rect, 10.0f, Color.FromArgb(255, 16, 18, 28));
                float sz = rect.Width * 0.28f;
                using var gp = new GraphicsPath();
                gp.AddLine(cx - sz, cy + sz * 0.9f, cx, cy - sz * 1.05f);
                gp.AddLine(cx, cy - sz * 1.05f, cx + sz, cy + sz * 0.9f);
                using var ap = new Pen(Color.FromArgb(255, 104, 168, 255), 2.4f)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round,
                    LineJoin = LineJoin.Round
                };
                r.G.DrawPath(ap, gp);
                r.DrawLine(cx - sz * 0.55f, cy + sz * 0.35f, cx + sz * 0.55f, cy + sz * 0.10f, Color.FromArgb(255, 168, 128, 255), 2.0f);
                return true;
            }

            if (key.Contains("codex") || key.Contains("chatgpt"))
            {
                r.FillRoundedRect(rect, 10.0f, Color.FromArgb(255, 16, 17, 20));
                r.DrawLucideIcon("chatgpt", cx, cy, rect.Width * 0.56f, Color.FromArgb(255, 244, 244, 246), 1.5f);
                return true;
            }

            if (key.Contains("freebuff") || key.Contains("free buff") || key.Contains("free-buff"))
            {
                r.FillRoundedRect(rect, 10.0f, Color.FromArgb(255, 16, 26, 22));
                r.DrawLucideIcon("zap", cx, cy, rect.Width * 0.56f, Color.FromArgb(255, 48, 209, 88), 1.7f);
                return true;
            }

            return false;
        }
    }
}
