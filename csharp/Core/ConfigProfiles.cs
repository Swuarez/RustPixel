using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace RustPixel.Core
{
    // A named look. The look is stored as the same short text the user shares, so
    // a profile and the text pasted into Discord can never mean two things.
    public sealed class ConfigProfile
    {
        public string Name { get; set; } = "";
        public string Data { get; set; } = "";
    }

    // ========================================================================
    // Configs: share the look as one short line of text.
    //
    // The text is a compact JSON object that starts with a version number:
    //   {"v":1,"sh":1,"th":4,"bl":20,"ps":100,...}
    // It holds the look only. It never holds a language, an account, a token,
    // a path, a device name or any other personal value, and reading it can
    // never throw: a bad text returns a short message and nothing changes.
    // ========================================================================
    public static class Configs
    {
        public const int Version = 1;
        // A long text is still read; this only stops a paste of megabytes.
        public const int MaxTextLength = 4000;
        public const int MaxProfiles = 40;
        // Desktop widgets in one config. Nobody has more, and a fake text cannot flood.
        public const int MaxWidgets = 16;

        // The error strings double as the text the user sees, so they pass
        // through Localization.T like every other string.
        public const string ErrNotAConfig = "This text is not a config.";
        public const string ErrNewerVersion = "This config is from a newer RustPixel.";
        public const string ErrNoSettings = "This config has no settings.";
        public const string ErrNameEmpty = "Give the profile a name.";
        public const string ErrNameUsed = "That name is already used.";
        public const string ErrTooMany = "No room for more profiles.";
        public const string ErrProfileGone = "That profile is gone.";

        // ------------------------------------------------------------------
        // Writing the look as text
        // ------------------------------------------------------------------
        private static string F(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);

        public static string Export(AppSettings s)
        {
            if (s == null) return "{\"v\":" + Version + "}";
            var sb = new StringBuilder(640);
            sb.Append("{\"v\":").Append(Version);
            sb.Append(",\"sh\":").Append((int)s.Shape);
            sb.Append(",\"ed\":").Append((int)s.Edge);
            sb.Append(",\"te\":").Append(F(s.TopEdgeDistanceDip));
            sb.Append(",\"cr\":").Append(F(s.CornerRadiusScale));
            sb.Append(",\"ps\":").Append(F(s.PillSizePercent));
            sb.Append(",\"os\":").Append(F(s.OpenSizePercent));
            sb.Append(",\"ar\":").Append(s.AccentColorArgb);
            sb.Append(",\"mo\":").Append((int)s.MotionSpeed);
            sb.Append(",\"hd\":").Append(F(s.HoverOpenDelaySec));
            sb.Append(",\"ts\":").Append(F(s.TabScrollSpeed));
            sb.Append(",\"ah\":").Append(s.NotchAutoHide ? 1 : 0);
            sb.Append(",\"il\":").Append(F(s.IdleNotchLengthPercent));
            sb.Append(",\"iw\":").Append(F(s.IdleNotchWidthPercent));
            sb.Append(",\"th\":").Append((int)s.Theme);
            sb.Append(",\"bl\":").Append(F(s.GlassBlurRadius));
            sb.Append(",\"pb\":").Append((int)s.ProgressBar);
            sb.Append(",\"vz\":").Append((int)s.Visualizer);
            sb.Append(",\"cb\":").Append((int)s.CardBackground);
            sb.Append(",\"fi\":").Append(s.FontIndex);
            sb.Append(",\"fs\":").Append(F(s.TextScale));
            sb.Append(",\"ti\":").Append(F(s.TabIconSizePercent));
            sb.Append(",\"hc\":").Append(s.HigherContrast ? 1 : 0);
            sb.Append(",\"rm\":").Append(s.ReduceMotion ? 1 : 0);
            sb.Append(",\"rc\":").Append((int)s.RestingMode);
            sb.Append(",\"ic\":").Append(s.ShowIdleClock ? 1 : 0);
            sb.Append(",\"st\":").Append(s.ShowSongTitleInClosedPill ? 1 : 0);
            sb.Append(",\"lr\":").Append(s.ShowLyricsOnRestingNotch ? 1 : 0);
            sb.Append(",\"sa\":").Append(s.SyncThemeToAudioColor ? 1 : 0);
            sb.Append(",\"vw\":").Append(s.ShowVoiceWaveBar ? 1 : 0);
            sb.Append(",\"tb\":").Append(F(s.TaskbarSizePercent));
            sb.Append(",\"tm\":").Append(s.TaskbarDockMagnification ? 1 : 0);
            sb.Append(",\"wh\":").Append(F(s.WallpaperHue));
            sb.Append(",\"ws\":").Append(F(s.WallpaperSaturation));
            sb.Append(",\"wb\":").Append(F(s.WallpaperBrightness));
            sb.Append(",\"wc\":").Append(F(s.WallpaperContrast));
            sb.Append(",\"dc\":").Append(s.DayClockScalePercent);
            sb.Append(",\"dl\":").Append(s.DayClockLetterSpacing);

            sb.Append(",\"po\":[");
            var order = s.PanelOrder ?? new List<PanelId>();
            for (int i = 0; i < order.Count; ++i)
            {
                if (i > 0) sb.Append(',');
                sb.Append((int)order[i]);
            }
            sb.Append(']');

            AppendIds(sb, "pw", s.PinnedNotchWidgets);
            AppendIds(sb, "wi", s.IslandWidgets);
            sb.Append(",\"wt\":").Append(s.WidgetsTabbedMode ? 1 : 0);

            // The desktop widgets: which one, where, how big, which style and colour.
            // One short array per widget keeps the whole line short.
            sb.Append(",\"wg\":[");
            var widgets = s.PinnedWidgets ?? new List<WidgetPinRecord>();
            int written = 0;
            for (int i = 0; i < widgets.Count && written < MaxWidgets; ++i)
            {
                WidgetPinRecord w = widgets[i];
                if (w == null) continue;
                if (written > 0) sb.Append(',');
                sb.Append('[').Append(w.Type).Append(',').Append(w.X).Append(',').Append(w.Y)
                  .Append(',').Append(w.ScalePercent).Append(',').Append(w.StyleMode)
                  .Append(',').Append(w.CustomAccentArgb).Append(']');
                ++written;
            }
            sb.Append(']');

            sb.Append('}');
            return sb.ToString();
        }

        private static void AppendIds(StringBuilder sb, string key, List<string> ids)
        {
            sb.Append(",\"").Append(key).Append("\":[");
            if (ids != null)
            {
                for (int i = 0; i < ids.Count; ++i)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append('"').Append(CleanId(ids[i])).Append('"');
                }
            }
            sb.Append(']');
        }

        private static string CleanId(string id)
        {
            if (string.IsNullOrEmpty(id)) return "";
            var sb = new StringBuilder(24);
            foreach (char c in id)
            {
                if (sb.Length >= 24) break;
                if (char.IsLetterOrDigit(c) || c == '-' || c == '_') sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        // ------------------------------------------------------------------
        // Reading text into the look
        // ------------------------------------------------------------------
        private sealed class Look
        {
            public int? Shape, Edge, Accent, Motion, Theme, ProgressBar, Visualizer, CardBackground,
                FontIndex, RestingMode, DayClockScale, DayClockSpacing;
            public float? TopEdge, Corner, PillSize, OpenSize, HoverDelay, TabScroll, IdleLength,
                IdleWidth, Blur, FontScale, TabIconSize, TaskbarSize, Wp1, Wp2, Wp3, Wp4;
            public bool? AutoHide, HigherContrast, ReduceMotion, IdleClock, SongTitle, Lyrics,
                SyncAudio, VoiceWave, TaskbarMagnify, WidgetsTabbed;
            public List<PanelId> PanelOrder;
            public List<string> PinnedWidgets, IslandWidgets;
            public List<WidgetPinRecord> DesktopWidgets;
        }

        private static bool TryInt(JsonElement root, string key, out int value)
        {
            value = 0;
            if (!root.TryGetProperty(key, out JsonElement el)) return false;
            if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out value)) return true;
            if (el.ValueKind == JsonValueKind.True) { value = 1; return true; }
            if (el.ValueKind == JsonValueKind.False) { value = 0; return true; }
            return false;
        }

        private static bool TryFloat(JsonElement root, string key, out float value)
        {
            value = 0.0f;
            if (!root.TryGetProperty(key, out JsonElement el)) return false;
            if (el.ValueKind != JsonValueKind.Number || !el.TryGetDouble(out double d)) return false;
            if (double.IsNaN(d) || double.IsInfinity(d)) return false;
            value = (float)d;
            return true;
        }

        private static bool TryBool(JsonElement root, string key, out bool value)
        {
            value = false;
            if (!root.TryGetProperty(key, out JsonElement el)) return false;
            if (el.ValueKind == JsonValueKind.True) { value = true; return true; }
            if (el.ValueKind == JsonValueKind.False) { value = false; return true; }
            if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int n)) { value = n != 0; return true; }
            return false;
        }

        private static List<string> TryIdList(JsonElement root, string key)
        {
            if (!root.TryGetProperty(key, out JsonElement el) || el.ValueKind != JsonValueKind.Array) return null;
            var list = new List<string>();
            foreach (JsonElement item in el.EnumerateArray())
            {
                if (list.Count >= 12) break;
                if (item.ValueKind != JsonValueKind.String) continue;
                string id = CleanId(item.GetString());
                if (id.Length > 0) list.Add(id);
            }
            return list;
        }

        private static bool EnumOk<T>(int value, out T parsed) where T : struct, Enum
        {
            parsed = default;
            if (!Enum.IsDefined(typeof(T), value)) return false;
            parsed = (T)Enum.ToObject(typeof(T), value);
            return true;
        }

        private static bool Parse(string text, out Look look, out string error)
        {
            look = null;
            error = ErrNotAConfig;
            if (string.IsNullOrWhiteSpace(text)) return false;
            string body = text.Trim();
            // Never cut the text: a cut config would be a different config.
            if (body.Length > MaxTextLength) return false;
            // A paste often carries a line break or a quote around it.
            if (body.StartsWith("\"") && body.EndsWith("\"") && body.Length > 2)
                body = body.Substring(1, body.Length - 2).Trim();

            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(body, new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip
                });
            }
            catch { return false; }

            using (doc)
            {
                JsonElement root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return false;
                if (!TryInt(root, "v", out int version)) return false;
                if (version > Version)
                {
                    error = ErrNewerVersion;
                    return false;
                }
                if (version < 1) return false;

                var l = new Look();
                bool sawOne = false;

                void ReadInt(string key, Action<int> set)
                {
                    if (TryInt(root, key, out int v)) { set(v); sawOne = true; }
                }
                void ReadFloat(string key, float min, float max, Action<float> set)
                {
                    if (TryFloat(root, key, out float v)) { set(Math.Clamp(v, min, max)); sawOne = true; }
                }
                void ReadBool(string key, Action<bool> set)
                {
                    if (TryBool(root, key, out bool v)) { set(v); sawOne = true; }
                }

                ReadInt("sh", v => { if (EnumOk<IslandShape>(v, out var e)) l.Shape = (int)e; });
                ReadInt("ed", v => { if (EnumOk<EdgePlacement>(v, out var e)) l.Edge = (int)e; });
                ReadInt("ar", v => l.Accent = v);
                ReadInt("mo", v => { if (EnumOk<MotionSpeed>(v, out var e)) l.Motion = (int)e; });
                ReadInt("th", v => { if (EnumOk<SurfaceTheme>(v, out var e)) l.Theme = (int)e; });
                ReadInt("pb", v => { if (EnumOk<ProgressBarStyle>(v, out var e)) l.ProgressBar = (int)e; });
                ReadInt("vz", v => { if (EnumOk<VisualizerStyle>(v, out var e)) l.Visualizer = (int)e; });
                ReadInt("cb", v => { if (EnumOk<CardBackgroundMode>(v, out var e)) l.CardBackground = (int)e; });
                ReadInt("fi", v => l.FontIndex = Math.Clamp(v, 0, 8));
                ReadInt("rc", v => { if (EnumOk<RestingInfoMode>(v, out var e)) l.RestingMode = (int)e; });
                ReadInt("dc", v => l.DayClockScale = Math.Clamp(v, 60, 180));
                ReadInt("dl", v => l.DayClockSpacing = Math.Clamp(v, 0, 40));

                ReadFloat("te", 0.0f, 120.0f, v => l.TopEdge = v);
                ReadFloat("cr", 0.25f, 1.0f, v => l.Corner = v);
                ReadFloat("ps", 70.0f, 140.0f, v => l.PillSize = v);
                ReadFloat("os", 70.0f, 150.0f, v => l.OpenSize = v);
                ReadFloat("hd", 0.0f, 1.5f, v => l.HoverDelay = v);
                ReadFloat("ts", 0.25f, 2.0f, v => l.TabScroll = v);
                ReadFloat("il", 0.0f, 150.0f, v => l.IdleLength = v);
                ReadFloat("iw", 0.0f, 250.0f, v => l.IdleWidth = v);
                ReadFloat("bl", 0.0f, 40.0f, v => l.Blur = v);
                ReadFloat("fs", 0.80f, 1.40f, v => l.FontScale = v);
                ReadFloat("ti", 70.0f, 160.0f, v => l.TabIconSize = v);
                ReadFloat("tb", 70.0f, 130.0f, v => l.TaskbarSize = v);
                ReadFloat("wh", -180.0f, 180.0f, v => l.Wp1 = v);
                ReadFloat("ws", 0.0f, 200.0f, v => l.Wp2 = v);
                ReadFloat("wb", 0.0f, 200.0f, v => l.Wp3 = v);
                ReadFloat("wc", 0.0f, 200.0f, v => l.Wp4 = v);

                ReadBool("ah", v => l.AutoHide = v);
                ReadBool("hc", v => l.HigherContrast = v);
                ReadBool("rm", v => l.ReduceMotion = v);
                ReadBool("ic", v => l.IdleClock = v);
                ReadBool("st", v => l.SongTitle = v);
                ReadBool("lr", v => l.Lyrics = v);
                ReadBool("sa", v => l.SyncAudio = v);
                ReadBool("vw", v => l.VoiceWave = v);
                ReadBool("tm", v => l.TaskbarMagnify = v);
                ReadBool("wt", v => l.WidgetsTabbed = v);

                if (root.TryGetProperty("po", out JsonElement po) && po.ValueKind == JsonValueKind.Array)
                {
                    var order = new List<PanelId>();
                    foreach (JsonElement item in po.EnumerateArray())
                    {
                        if (order.Count >= 24) break;
                        if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt32(out int id)) continue;
                        if (!EnumOk<PanelId>(id, out PanelId pid)) continue;
                        if (pid == PanelId.Files) continue; // no longer offered in the notch
                        if (!order.Contains(pid)) order.Add(pid);
                    }
                    if (order.Count > 0) { l.PanelOrder = order; sawOne = true; }
                }

                List<string> pinned = TryIdList(root, "pw");
                if (pinned != null) { l.PinnedWidgets = pinned; sawOne = true; }
                List<string> islandWidgets = TryIdList(root, "wi");
                if (islandWidgets != null && islandWidgets.Count > 0) { l.IslandWidgets = islandWidgets; sawOne = true; }

                if (root.TryGetProperty("wg", out JsonElement wg) && wg.ValueKind == JsonValueKind.Array)
                {
                    var placed = new List<WidgetPinRecord>();
                    foreach (JsonElement item in wg.EnumerateArray())
                    {
                        if (placed.Count >= MaxWidgets) break;
                        if (item.ValueKind != JsonValueKind.Array) continue;
                        var f = new int[6];
                        int n = 0;
                        foreach (JsonElement num in item.EnumerateArray())
                        {
                            if (n >= 6) break;
                            if (num.ValueKind != JsonValueKind.Number || !num.TryGetInt32(out f[n])) break;
                            ++n;
                        }
                        // Type and one position are the least a widget needs.
                        if (n < 2) continue;
                        if (!EnumOk<WidgetType>(f[0], out WidgetType kind)) continue;
                        if (placed.Exists(p => p.Type == (int)kind)) continue;
                        placed.Add(new WidgetPinRecord
                        {
                            Type = (int)kind,
                            X = Math.Clamp(f[1], -20000, 20000),
                            Y = n > 2 ? Math.Clamp(f[2], -20000, 20000) : 96,
                            ScalePercent = n > 3 ? Math.Clamp(f[3], 60, 200) : 100,
                            StyleMode = n > 4 ? Math.Clamp(f[4], 0, 3) : 0,
                            CustomAccentArgb = n > 5 ? f[5] : 0
                        });
                    }
                    // An empty list is a real answer: this look has no desktop widgets.
                    l.DesktopWidgets = placed;
                    sawOne = true;
                }

                if (!sawOne)
                {
                    error = ErrNoSettings;
                    return false;
                }

                look = l;
                error = "";
                return true;
            }
        }

        private static void ApplyLook(GlobalAppState state, Look l)
        {
            AppSettings s = state.Settings;
            ApplyLookTo(s, l);

            // Everything above lands on the next frame: the surface switches with the
            // same cross-fade the theme pills use, and the pill snaps to its new size.
            state.QueueTheme(s.Theme);
            state.QueueBlurRadius(s.GlassBlurRadius);
            state.CommitPendingParametersOnRenderTick();
            state.SnapNextGeometryFrame = true;
            try
            {
                state.NotchSpring.SetTarget(s.Shape == IslandShape.Notch ? 100.0f : 0.0f, s.ReduceMotion);
                state.NotchSpring.Snap(s.Shape == IslandShape.Notch ? 100.0f : 0.0f);
            }
            catch { }
        }

        /// <summary>Applies a config text. Returns "" on success, or a short message.</summary>
        public static string ApplyText(GlobalAppState state, string text)
        {
            if (state?.Settings == null) return ErrNotAConfig;
            if (!Parse(text, out Look look, out string error)) return error;
            ApplyLook(state, look);
            return "";
        }

        // ------------------------------------------------------------------
        // Profiles
        // ------------------------------------------------------------------
        private static string NormalizeName(string name)
        {
            string n = (name ?? "").Trim();
            while (n.Contains("  ")) n = n.Replace("  ", " ");
            if (n.Length > 28) n = n.Substring(0, 28).Trim();
            return n;
        }

        public static ConfigProfile Find(AppSettings s, string name)
        {
            if (s?.Profiles == null || string.IsNullOrEmpty(name)) return null;
            foreach (ConfigProfile p in s.Profiles)
                if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) return p;
            return null;
        }

        /// <summary>Adds a profile from a pasted text. Returns "" on success, or a short message.</summary>
        public static string AddProfile(GlobalAppState state, string name, string text)
        {
            AppSettings s = state?.Settings;
            if (s == null) return ErrNotAConfig;
            string clean = NormalizeName(name);
            if (clean.Length == 0) return ErrNameEmpty;
            if (Find(s, clean) != null) return ErrNameUsed;
            s.Profiles ??= new List<ConfigProfile>();
            if (s.Profiles.Count >= MaxProfiles) return ErrTooMany;
            if (!Parse(text, out Look look, out string error)) return error;

            // Store the canonical text: short, ordered, and free of unknown keys.
            AppSettings probe = CloneLook(s);
            ApplyLookTo(probe, look);
            s.Profiles.Add(new ConfigProfile { Name = clean, Data = Export(probe) });
            return "";
        }

        private static void ApplyLookTo(AppSettings s, Look l)
        {
            // Same rules as ApplyLook, on a plain settings object (no live state).
            if (l.Shape.HasValue) s.Shape = (IslandShape)l.Shape.Value;
            if (l.Edge.HasValue) s.Edge = (EdgePlacement)l.Edge.Value;
            if (l.TopEdge.HasValue) s.TopEdgeDistanceDip = l.TopEdge.Value;
            if (l.Corner.HasValue) s.CornerRadiusScale = l.Corner.Value;
            if (l.PillSize.HasValue) s.PillSizePercent = l.PillSize.Value;
            if (l.OpenSize.HasValue) s.OpenSizePercent = l.OpenSize.Value;
            if (l.Accent.HasValue) s.AccentColorArgb = l.Accent.Value;
            if (l.Motion.HasValue) s.MotionSpeed = (MotionSpeed)l.Motion.Value;
            if (l.HoverDelay.HasValue) s.HoverOpenDelaySec = l.HoverDelay.Value;
            if (l.TabScroll.HasValue) s.TabScrollSpeed = l.TabScroll.Value;
            if (l.AutoHide.HasValue) s.NotchAutoHide = l.AutoHide.Value;
            if (l.IdleLength.HasValue) s.IdleNotchLengthPercent = l.IdleLength.Value;
            if (l.IdleWidth.HasValue) s.IdleNotchWidthPercent = l.IdleWidth.Value;
            if (l.Theme.HasValue) s.Theme = (SurfaceTheme)l.Theme.Value;
            if (l.Blur.HasValue) s.GlassBlurRadius = l.Blur.Value;
            if (l.ProgressBar.HasValue) s.ProgressBar = (ProgressBarStyle)l.ProgressBar.Value;
            if (l.Visualizer.HasValue) s.Visualizer = (VisualizerStyle)l.Visualizer.Value;
            if (l.CardBackground.HasValue) s.CardBackground = (CardBackgroundMode)l.CardBackground.Value;
            if (l.FontIndex.HasValue) s.FontIndex = l.FontIndex.Value;
            if (l.FontScale.HasValue) s.TextScale = l.FontScale.Value;
            if (l.TabIconSize.HasValue) s.TabIconSizePercent = l.TabIconSize.Value;
            if (l.HigherContrast.HasValue) s.HigherContrast = l.HigherContrast.Value;
            if (l.ReduceMotion.HasValue) s.ReduceMotion = l.ReduceMotion.Value;
            if (l.RestingMode.HasValue) s.RestingMode = (RestingInfoMode)l.RestingMode.Value;
            if (l.IdleClock.HasValue) s.ShowIdleClock = l.IdleClock.Value;
            if (l.SongTitle.HasValue) s.ShowSongTitleInClosedPill = l.SongTitle.Value;
            if (l.Lyrics.HasValue) s.ShowLyricsOnRestingNotch = l.Lyrics.Value;
            if (l.SyncAudio.HasValue) s.SyncThemeToAudioColor = l.SyncAudio.Value;
            if (l.VoiceWave.HasValue) s.ShowVoiceWaveBar = l.VoiceWave.Value;
            if (l.TaskbarSize.HasValue) s.TaskbarSizePercent = l.TaskbarSize.Value;
            if (l.TaskbarMagnify.HasValue) s.TaskbarDockMagnification = l.TaskbarMagnify.Value;
            if (l.Wp1.HasValue) s.WallpaperHue = l.Wp1.Value;
            if (l.Wp2.HasValue) s.WallpaperSaturation = l.Wp2.Value;
            if (l.Wp3.HasValue) s.WallpaperBrightness = l.Wp3.Value;
            if (l.Wp4.HasValue) s.WallpaperContrast = l.Wp4.Value;
            if (l.DayClockScale.HasValue) s.DayClockScalePercent = l.DayClockScale.Value;
            if (l.DayClockSpacing.HasValue) s.DayClockLetterSpacing = l.DayClockSpacing.Value;
            if (l.PanelOrder != null) s.PanelOrder = new List<PanelId>(l.PanelOrder);
            if (l.PinnedWidgets != null) s.PinnedNotchWidgets = new List<string>(l.PinnedWidgets);
            if (l.IslandWidgets != null) s.IslandWidgets = new List<string>(l.IslandWidgets);
            if (l.WidgetsTabbed.HasValue) s.WidgetsTabbedMode = l.WidgetsTabbed.Value;
            if (l.DesktopWidgets != null)
            {
                s.PinnedWidgets = new List<WidgetPinRecord>();
                foreach (WidgetPinRecord w in l.DesktopWidgets)
                    s.PinnedWidgets.Add(new WidgetPinRecord
                    {
                        Type = w.Type, X = w.X, Y = w.Y, ScalePercent = w.ScalePercent,
                        StyleMode = w.StyleMode, CustomAccentArgb = w.CustomAccentArgb
                    });
            }
        }

        /// <summary>A plain copy that holds the look fields only (safe to write to).</summary>
        private static AppSettings CloneLook(AppSettings s) => new AppSettings
        {
            Shape = s.Shape, Edge = s.Edge, TopEdgeDistanceDip = s.TopEdgeDistanceDip,
            CornerRadiusScale = s.CornerRadiusScale, PillSizePercent = s.PillSizePercent,
            OpenSizePercent = s.OpenSizePercent, AccentColorArgb = s.AccentColorArgb,
            MotionSpeed = s.MotionSpeed, HoverOpenDelaySec = s.HoverOpenDelaySec,
            TabScrollSpeed = s.TabScrollSpeed, NotchAutoHide = s.NotchAutoHide,
            IdleNotchLengthPercent = s.IdleNotchLengthPercent, IdleNotchWidthPercent = s.IdleNotchWidthPercent,
            Theme = s.Theme, GlassBlurRadius = s.GlassBlurRadius, ProgressBar = s.ProgressBar,
            Visualizer = s.Visualizer, CardBackground = s.CardBackground, FontIndex = s.FontIndex,
            TextScale = s.TextScale, TabIconSizePercent = s.TabIconSizePercent,
            HigherContrast = s.HigherContrast, ReduceMotion = s.ReduceMotion, RestingMode = s.RestingMode,
            ShowIdleClock = s.ShowIdleClock, ShowSongTitleInClosedPill = s.ShowSongTitleInClosedPill,
            ShowLyricsOnRestingNotch = s.ShowLyricsOnRestingNotch,
            SyncThemeToAudioColor = s.SyncThemeToAudioColor, ShowVoiceWaveBar = s.ShowVoiceWaveBar,
            TaskbarSizePercent = s.TaskbarSizePercent, TaskbarDockMagnification = s.TaskbarDockMagnification,
            WallpaperHue = s.WallpaperHue, WallpaperSaturation = s.WallpaperSaturation,
            WallpaperBrightness = s.WallpaperBrightness, WallpaperContrast = s.WallpaperContrast,
            DayClockScalePercent = s.DayClockScalePercent, DayClockLetterSpacing = s.DayClockLetterSpacing,
            PanelOrder = new List<PanelId>(s.PanelOrder ?? new List<PanelId>()),
            PinnedNotchWidgets = new List<string>(s.PinnedNotchWidgets ?? new List<string>()),
            IslandWidgets = new List<string>(s.IslandWidgets ?? new List<string>()),
            WidgetsTabbedMode = s.WidgetsTabbedMode,
            PinnedWidgets = CopyWidgets(s.PinnedWidgets)
        };

        private static List<WidgetPinRecord> CopyWidgets(List<WidgetPinRecord> from)
        {
            var copy = new List<WidgetPinRecord>();
            if (from == null) return copy;
            foreach (WidgetPinRecord w in from)
            {
                if (w == null) continue;
                copy.Add(new WidgetPinRecord
                {
                    Type = w.Type, X = w.X, Y = w.Y, ScalePercent = w.ScalePercent,
                    StyleMode = w.StyleMode, CustomAccentArgb = w.CustomAccentArgb
                });
            }
            return copy;
        }

        /// <summary>Makes a profile active and applies it. Returns "" or a short message.</summary>
        public static string UseProfile(GlobalAppState state, string name)
        {
            AppSettings s = state?.Settings;
            if (s == null) return ErrNotAConfig;
            ConfigProfile p = Find(s, name);
            if (p == null) return ErrProfileGone;
            string error = ApplyText(state, p.Data);
            if (error.Length > 0) return error;
            s.ActiveProfile = p.Name;
            return "";
        }

        public static string RenameProfile(GlobalAppState state, string oldName, string newName)
        {
            AppSettings s = state?.Settings;
            if (s == null) return ErrNotAConfig;
            ConfigProfile p = Find(s, oldName);
            if (p == null) return ErrProfileGone;
            string clean = NormalizeName(newName);
            if (clean.Length == 0) return ErrNameEmpty;
            ConfigProfile other = Find(s, clean);
            if (other != null && !ReferenceEquals(other, p)) return ErrNameUsed;
            p.Name = clean;
            if (string.Equals(s.ActiveProfile, oldName, StringComparison.OrdinalIgnoreCase))
                s.ActiveProfile = clean;
            return "";
        }

        public static void DeleteProfile(GlobalAppState state, string name)
        {
            AppSettings s = state?.Settings;
            if (s?.Profiles == null) return;
            ConfigProfile p = Find(s, name);
            if (p == null) return;
            bool wasActive = string.Equals(s.ActiveProfile, p.Name, StringComparison.OrdinalIgnoreCase);
            s.Profiles.Remove(p);
            if (wasActive) ResetToBuiltIn(state);
        }

        /// <summary>
        /// Removes the active profile and puts the built-in look back. Desktop widgets stay
        /// where they are: their spot is the user's desktop layout, not part of the look.
        /// </summary>
        public static void ResetToBuiltIn(GlobalAppState state)
        {
            AppSettings s = state?.Settings;
            if (s == null) return;
            s.ActiveProfile = "";
            var d = new AppSettings();
            s.Shape = d.Shape;
            s.Edge = d.Edge;
            s.TopEdgeDistanceDip = d.TopEdgeDistanceDip;
            s.CornerRadiusScale = d.CornerRadiusScale;
            s.PillSizePercent = d.PillSizePercent;
            s.OpenSizePercent = d.OpenSizePercent;
            s.AccentColorArgb = d.AccentColorArgb;
            s.MotionSpeed = d.MotionSpeed;
            s.HoverOpenDelaySec = d.HoverOpenDelaySec;
            s.TabScrollSpeed = d.TabScrollSpeed;
            s.NotchAutoHide = d.NotchAutoHide;
            s.IdleNotchLengthPercent = d.IdleNotchLengthPercent;
            s.IdleNotchWidthPercent = d.IdleNotchWidthPercent;
            s.Theme = d.Theme;
            s.GlassBlurRadius = d.GlassBlurRadius;
            s.ProgressBar = d.ProgressBar;
            s.Visualizer = d.Visualizer;
            s.CardBackground = d.CardBackground;
            s.FontIndex = d.FontIndex;
            s.TextScale = d.TextScale;
            s.TabIconSizePercent = d.TabIconSizePercent;
            s.HigherContrast = d.HigherContrast;
            s.ReduceMotion = d.ReduceMotion;
            s.RestingMode = d.RestingMode;
            s.ShowIdleClock = d.ShowIdleClock;
            s.ShowSongTitleInClosedPill = d.ShowSongTitleInClosedPill;
            s.ShowLyricsOnRestingNotch = d.ShowLyricsOnRestingNotch;
            s.SyncThemeToAudioColor = d.SyncThemeToAudioColor;
            s.ShowVoiceWaveBar = d.ShowVoiceWaveBar;
            s.TaskbarSizePercent = d.TaskbarSizePercent;
            s.TaskbarDockMagnification = d.TaskbarDockMagnification;
            s.WallpaperHue = d.WallpaperHue;
            s.WallpaperSaturation = d.WallpaperSaturation;
            s.WallpaperBrightness = d.WallpaperBrightness;
            s.WallpaperContrast = d.WallpaperContrast;
            s.DayClockScalePercent = d.DayClockScalePercent;
            s.DayClockLetterSpacing = d.DayClockLetterSpacing;
            s.PanelOrder = new List<PanelId>(AppSettings.DefaultPanelOrder);
            s.PinnedNotchWidgets = new List<string>();
            s.IslandWidgets = new List<string>(d.IslandWidgets);
            s.WidgetsTabbedMode = d.WidgetsTabbedMode;

            state.QueueTheme(s.Theme);
            state.QueueBlurRadius(s.GlassBlurRadius);
            state.CommitPendingParametersOnRenderTick();
            state.SnapNextGeometryFrame = true;
        }
    }
}
