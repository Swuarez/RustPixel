using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Windows.Forms;
using RustPixel.Rendering;

namespace RustPixel.Accessibility
{
    /// <summary>
    /// Accessible names and roles for custom-drawn hit regions. Every region gets
    /// a readable name and a role even when its creator did not pass one, so UI
    /// Automation and screen readers never see unnamed controls.
    /// </summary>
    public static class AccessibleLabels
    {
        private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase)
        {
            // Island: top bar and music
            ["tab-settings"] = "Settings",
            ["tab-stop-rec"] = "Stop screen recording",
            ["top-mic-dot"] = "Microphone status",
            ["top-vc-pill"] = "Discord voice channel",
            ["m-prev"] = "Previous track",
            ["m-play"] = "Play or pause",
            ["m-next"] = "Next track",
            ["m-vol"] = "Volume",
            ["m-mute"] = "Mute output",
            ["m-loop"] = "Repeat track",
            ["m-pal"] = "Visual palette",
            ["music-lyrics"] = "Lyrics",
            ["music-lyrics-fs"] = "Fullscreen lyrics",
            ["music-scrub"] = "Seek track",

            // Island: banners and widgets
            ["otp-copy"] = "Copy verification code",
            ["rem-snooze"] = "Snooze reminder",
            ["rem-done"] = "Complete reminder",
            ["rec-stop"] = "Stop recording",
            ["pill-mic-mute"] = "Mute microphone",
            ["pill-mic-dismiss"] = "Dismiss microphone banner",
            ["w-bell"] = "Reminders",
            ["w-mode-grid"] = "Widget grid layout",
            ["w-mode-tabs"] = "Widget tab layout",
            ["w-cal-today"] = "Today",
            ["w-cal-prev"] = "Previous month",
            ["w-cal-next"] = "Next month",
            ["w-cal-full"] = "Open calendar",
            ["w-focus-play"] = "Start or pause focus timer",
            ["w-focus-reset"] = "Reset focus timer",
            ["w-focus-minus"] = "Decrease focus duration",
            ["w-focus-plus"] = "Increase focus duration",
            ["w-focus-topic"] = "Change focus task",
            ["w-todo-add"] = "Add to-do",

            // Island: panels
            ["deck-to-web"] = "Show Deck in browser",
            ["deck-turn-on"] = "Turn on Phone Deck",
            ["deck-turn-off"] = "Turn off Phone Deck",
            ["deck-toggle"] = "Toggle Phone Deck",
            ["deck-add-phone"] = "Pair a phone",
            ["deck-qr"] = "Show pairing QR code",
            ["deck-newcode"] = "Generate new pairing code",
            ["deck-getapp"] = "Get the Android app",
            ["web-add"] = "Add web app",
            ["web-to-deck"] = "Show Phone Deck",
            ["notif-clear"] = "Clear notifications",
            ["chat-toggle"] = "Start or stop stream chat",
            ["shelf-copy"] = "Copy selected file",
            ["shelf-phone"] = "Send file to phone",
            ["shelf-clr"] = "Clear shelf",
            ["shelf-next"] = "Next shelf page",
            ["clip-clear"] = "Clear clipboard history",
            ["clip-next"] = "Next clipboard page",
            ["rem-cancel"] = "Cancel reminder",
            ["rem-save"] = "Save reminder",
            ["rem-add"] = "Add reminder",
            ["rem-back"] = "Back",
            ["calls-mic"] = "Mute microphone",
            ["calls-cam"] = "Open Camera",
            ["mem-clean"] = "Clean memory",
            ["mem-deep"] = "Deep clean memory",
            ["mem-auto"] = "Toggle automatic memory cleaning",
            ["stor-scan"] = "Scan storage",
            ["stor-clean"] = "Clean storage",
            ["c-snap-back"] = "Back to controls",
            ["c-snap-en"] = "Enable Easy Snap",
            ["c-snap-mon-en"] = "Enable Easy Snap on this monitor",
            ["c-snap-prev"] = "Preview snap layout",
            ["c-snap-open"] = "Easy Snap settings",
            ["c-mix-open"] = "Audio mixer",
            ["c-mix-back"] = "Back to controls",

            // Settings
            ["settings-maximize"] = "Maximize or restore settings",
            ["settings-close"] = "Close settings",
            ["settings-search-focus"] = "Search settings",
            ["settings-search-clear"] = "Clear search",
            ["set-join-discord"] = "Join RustPixel Discord",
            ["settings-scrollbar"] = "Scroll settings",
            ["gen-lang"] = "Language",
            ["about-ver"] = "Version and update channel",
            ["wp-choose"] = "Choose desktop wallpaper",
            ["cfg-name"] = "Config name",
            ["cfg-paste"] = "Config text to paste",
            ["cfg-rename-field"] = "Rename profile",
            ["preview-pill-click"] = "Open island preview",
            ["preview-media-previous"] = "Previous preview track",
            ["preview-media-toggle"] = "Play or pause preview",
            ["preview-media-next"] = "Next preview track",
            ["preview-media-seek"] = "Seek preview track",
            ["appearance-preview-resting"] = "Show resting island preview",
            ["appearance-preview-open"] = "Show open island preview",
            ["accent-theme"] = "Sync accent to audio",

            // Quick Start, Onboarding and compact popups
            ["qs-clear"] = "Clear search",
            ["qs-calc"] = "Copy result",
            ["qs-actions-btn"] = "Show actions",
            ["qs-primary-btn"] = "Run selected item",
            ["btn-primary"] = "Next",
            ["btn-back"] = "Back",
            ["lang-pill"] = "Language",
            ["close"] = "Close",
            ["wn-close"] = "Close",
            ["wn-ok"] = "Continue",
            ["qr-close"] = "Close phone transfer",
            ["qr-mode-files"] = "Files and PC",
            ["qr-mode-android"] = "Android app",
            ["qr-mode-ios"] = "iOS app",
            ["qr-preview-ios"] = "Preview iOS app in browser",
            ["qr-refresh-code"] = "Generate new pairing code",
            ["qr-clip-toggle"] = "Share copied text with phone",
            ["qr-pick-files"] = "Pick files from PC",
            ["qr-done"] = "Done",
            ["ql-close"] = "Close preview",
            ["ql-open"] = "Open file",
            ["ql-vid-toggle"] = "Play or pause video",

            // Desktop widgets
            ["dw-sz-minus"] = "Decrease widget size",
            ["dw-sz-plus"] = "Increase widget size",
            ["dc-seek"] = "Seek track",
            ["dw-np-seek"] = "Seek track",
            ["dc-prev"] = "Previous track",
            ["dc-play"] = "Play or pause",
            ["dc-next"] = "Next track",
            ["dc-bin"] = "Open Recycle Bin",
            ["todo-add"] = "Add to-do",
            ["photo-next"] = "Next photo",
            ["focus-rename"] = "Rename focus task",
            ["focus-toggle"] = "Start or pause focus timer",
            ["focus-minus"] = "Decrease focus duration",
            ["focus-plus"] = "Increase focus duration",
            ["focus-reset"] = "Reset focus timer",
            ["stocks-refresh"] = "Refresh stocks",
            ["dw-vin-prev"] = "Previous track",
            ["dw-vin-play"] = "Play or pause",
            ["dw-vin-next"] = "Next track",
            ["dw-alb-prev"] = "Previous track",
            ["dw-alb-play"] = "Play or pause",
            ["dw-alb-next"] = "Next track",
            ["dw-np-prev"] = "Previous track",
            ["dw-np-play"] = "Play or pause",
            ["dw-np-next"] = "Next track",
            ["dw-friends-keys"] = "Online friends API keys",
            ["dw-friends-refresh"] = "Refresh online friends",
            ["dw-quote-next"] = "Next quote",
            ["tile-cycle"] = "Next tile",
            ["dc-sp-minus"] = "Decrease letter spacing",
            ["dc-sp-plus"] = "Increase letter spacing",
            ["wm-lock"] = "Lock widgets in place",

            // Taskbar and Start menu
            ["tb-start"] = "Start",
            ["tb-media-toggle"] = "Play or pause media",
            ["tb-overflow"] = "Show or hide hidden tray icons",
            ["tb-network"] = "Network and quick settings",
            ["tb-volume"] = "Volume and quick settings",
            ["tb-battery"] = "Battery and quick settings",
            ["tb-clock"] = "Clock and notifications",
            ["tb-bell"] = "Notifications and calendar",
            ["tb-showdesktop"] = "Show desktop",
        };

        private static readonly Dictionary<string, AccessibleRole> Roles = new(StringComparer.OrdinalIgnoreCase)
        {
            ["settings-search-focus"] = AccessibleRole.Text,
            ["cfg-name"] = AccessibleRole.Text,
            ["cfg-paste"] = AccessibleRole.Text,
            ["cfg-rename-field"] = AccessibleRole.Text,
            ["settings-scrollbar"] = AccessibleRole.Slider,
            ["m-vol"] = AccessibleRole.Slider,
            ["music-scrub"] = AccessibleRole.Slider,
            ["preview-media-seek"] = AccessibleRole.Slider,
            ["m-mute"] = AccessibleRole.CheckButton,
            ["m-loop"] = AccessibleRole.CheckButton,
            ["w-mode-grid"] = AccessibleRole.RadioButton,
            ["w-mode-tabs"] = AccessibleRole.RadioButton,
            ["dc-seek"] = AccessibleRole.Slider,
            ["dw-np-seek"] = AccessibleRole.Slider,
            ["wm-lock"] = AccessibleRole.CheckButton,
        };

        private static readonly Dictionary<string, string> Widgets = new(StringComparer.OrdinalIgnoreCase)
        {
            ["dayclock"] = "Day clock",
            ["clock"] = "Clock",
            ["minimalclock"] = "Minimal clock",
            ["analogclock"] = "Analog clock",
            ["flipclock"] = "Flip clock",
            ["calendar"] = "Today",
            ["focus"] = "Focus timer",
            ["weather"] = "Weather",
            ["stats"] = "System stats",
            ["todo"] = "To do",
            ["worldclock"] = "World clock",
            ["lyrics"] = "Live lyrics",
            ["vinylplayer"] = "Vinyl player",
            ["albumcard"] = "Album cover",
            ["lyricscard"] = "Live lyrics",
            ["nowplaying"] = "Now Playing",
            ["photos"] = "Photos",
            ["batteries"] = "Batteries",
            ["netspeed"] = "Net speed",
            ["countdown"] = "Countdown",
            ["quote"] = "Daily quote",
            ["stocks"] = "Stocks",
        };

        public static string WidgetName(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return "Widget";
            string key = id.Trim();
            return Widgets.TryGetValue(key, out string name) ? name : Humanize(key);
        }

        public static string NameFor(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return "Control";
            string key = id.Trim();
            if (Names.TryGetValue(key, out string exact)) return exact;
            if (key.StartsWith("btn-", StringComparison.OrdinalIgnoreCase) && key.Length > 4)
                return key.Substring(4);
            if (key.StartsWith("pinw-", StringComparison.OrdinalIgnoreCase))
                return "Pinned widget: " + WidgetName(key.Substring(5));
            if (key.StartsWith("wcard-", StringComparison.OrdinalIgnoreCase))
                return WidgetName(key.Substring(6));
            if (key.StartsWith("wpin-", StringComparison.OrdinalIgnoreCase))
                return "Pin " + WidgetName(key.Substring(5)) + " to notch";
            if (key.StartsWith("island-wpin-", StringComparison.OrdinalIgnoreCase))
                return "Toggle desktop widget " + WidgetName(key.Substring(12));
            if (key.StartsWith("wtab-", StringComparison.OrdinalIgnoreCase) && int.TryParse(key.AsSpan(5), out int tab))
                return "Widget tab " + (tab + 1).ToString();
            if (key.StartsWith("tab-", StringComparison.OrdinalIgnoreCase) && int.TryParse(key.AsSpan(4), out int tabIdx))
                return "Tab " + (tabIdx + 1).ToString();
            if (key.StartsWith("cat-", StringComparison.OrdinalIgnoreCase) && int.TryParse(key.AsSpan(4), out int cat))
                return "Category " + (cat + 1).ToString();
            if (key.StartsWith("sres-", StringComparison.OrdinalIgnoreCase) && int.TryParse(key.AsSpan(5), out int res))
                return "Search result " + res;
            if (key.StartsWith("qs-row-", StringComparison.OrdinalIgnoreCase) && int.TryParse(key.AsSpan(7), out int qsRow))
                return "Result " + (qsRow + 1).ToString();
            if (key.StartsWith("qs-act-", StringComparison.OrdinalIgnoreCase) && int.TryParse(key.AsSpan(7), out int qsAct))
                return "Action " + (qsAct + 1).ToString();
            if (key.StartsWith("wp-card-", StringComparison.OrdinalIgnoreCase) && int.TryParse(key.AsSpan(8), out int wpCard))
                return "Wallpaper " + (wpCard + 1).ToString();
            if (key.StartsWith("step-", StringComparison.OrdinalIgnoreCase) && int.TryParse(key.AsSpan(5), out int onbStep))
                return "Onboarding step " + (onbStep + 1).ToString();
            if (key.StartsWith("lang-opt-", StringComparison.OrdinalIgnoreCase) && int.TryParse(key.AsSpan(9), out int langOpt))
                return "Language option " + (langOpt + 1).ToString();
            if (key.StartsWith("todo-", StringComparison.OrdinalIgnoreCase) && int.TryParse(key.AsSpan(5), out int todoIdx))
                return "To-do item " + (todoIdx + 1).ToString();
            if (key.StartsWith("dw-friends-flt-", StringComparison.OrdinalIgnoreCase) && int.TryParse(key.AsSpan(16), out int flt))
                return "Friends filter " + (flt + 1).ToString();
            if (key.StartsWith("wm-sc-", StringComparison.OrdinalIgnoreCase) && int.TryParse(key.AsSpan(6), out int wmScale))
                return "Widget size " + wmScale + "%";
            if (key.StartsWith("wm-st-", StringComparison.OrdinalIgnoreCase) && int.TryParse(key.AsSpan(6), out int wmStyle))
                return "Widget surface style " + (wmStyle + 1).ToString();
            if (key.StartsWith("wm-disp-", StringComparison.OrdinalIgnoreCase) && int.TryParse(key.AsSpan(8), out int wmDisp))
                return "Show widget on display " + (wmDisp + 1).ToString();
            if (key.StartsWith("tb-p-", StringComparison.OrdinalIgnoreCase) && int.TryParse(key.AsSpan(5), out int tbApp))
                return "Taskbar app " + (tbApp + 1).ToString();
            if (key.StartsWith("tb-tray-", StringComparison.OrdinalIgnoreCase) && int.TryParse(key.AsSpan(8), out int tbTray))
                return "Tray icon " + (tbTray + 1).ToString();
            if (key.StartsWith("start-", StringComparison.OrdinalIgnoreCase) && int.TryParse(key.AsSpan(6), out int startApp))
                return "Start menu app " + (startApp + 1).ToString();
            if (key.StartsWith("notif-open-", StringComparison.OrdinalIgnoreCase))
                return "Open notification " + key.Substring(11);
            if (key.StartsWith("clip-row-", StringComparison.OrdinalIgnoreCase))
                return "Clipboard item " + key.Substring(9);
            if (key.StartsWith("clip-pin-", StringComparison.OrdinalIgnoreCase))
                return "Pin clipboard item " + key.Substring(9);
            if (key.StartsWith("clip-c-", StringComparison.OrdinalIgnoreCase))
                return "Clipboard filter " + key.Substring(7);
            if (key.StartsWith("shelf-", StringComparison.OrdinalIgnoreCase) && IsDigits(key.AsSpan(6)))
                return "Shelf file " + (int.Parse(key.AsSpan(6)) + 1).ToString();
            if (key.StartsWith("shelf-rm-", StringComparison.OrdinalIgnoreCase))
                return "Remove shelf file " + key.Substring(9);
            if (key.StartsWith("web-", StringComparison.OrdinalIgnoreCase) && IsDigits(key.AsSpan(4)))
                return "Web app " + key.Substring(4);
            if (key.StartsWith("web-del-", StringComparison.OrdinalIgnoreCase))
                return "Remove web app " + key.Substring(8);
            if (key.StartsWith("lyr-seek-", StringComparison.OrdinalIgnoreCase))
                return "Jump to lyric line " + key.Substring(9);
            if (key.StartsWith("rem-p-", StringComparison.OrdinalIgnoreCase))
                return "Remind in " + key.Substring(6) + " minutes";
            if (key.StartsWith("rem-del-", StringComparison.OrdinalIgnoreCase))
                return "Delete reminder " + key.Substring(8);
            if (key.StartsWith("accent-color-", StringComparison.OrdinalIgnoreCase))
                return "Accent colour " + key.Substring(13);
            if (key.StartsWith("thm-", StringComparison.OrdinalIgnoreCase))
                return "Theme " + key.Substring(4);
            if (key.StartsWith("fnt-", StringComparison.OrdinalIgnoreCase))
                return "Font " + key.Substring(4);
            if (key.StartsWith("es-preset-", StringComparison.OrdinalIgnoreCase))
                return "Snap layout " + key.Substring(10);
            if (key.StartsWith("es-sc-", StringComparison.OrdinalIgnoreCase))
                return "Snap shortcut " + key.Substring(6);
            if (key.StartsWith("es-mon-", StringComparison.OrdinalIgnoreCase))
                return "Snap monitor " + key.Substring(7);
            if (key.StartsWith("c-snap-p-", StringComparison.OrdinalIgnoreCase))
                return "Snap layout preset " + key.Substring(9);
            if (key.StartsWith("c-snap-sc-", StringComparison.OrdinalIgnoreCase))
                return "Snap shortcut " + key.Substring(10);
            if (key.StartsWith("c-snap-mon-", StringComparison.OrdinalIgnoreCase))
                return "Snap monitor " + key.Substring(11);
            if (key.StartsWith("c-mix-m-", StringComparison.OrdinalIgnoreCase))
                return "Mute app " + key.Substring(8);
            if (key.StartsWith("c-mix-s-", StringComparison.OrdinalIgnoreCase))
                return "App volume " + key.Substring(8);
            if (key.StartsWith("c-t-", StringComparison.OrdinalIgnoreCase))
                return "Toggle " + Humanize(key.Substring(4));
            if (key.StartsWith("c-pwr-", StringComparison.OrdinalIgnoreCase))
                return "Power mode " + key.Substring(6);
            if (key.StartsWith("l-cap-", StringComparison.OrdinalIgnoreCase))
                return "Capture " + key.Substring(6);
            if (key.StartsWith("l-slot-", StringComparison.OrdinalIgnoreCase))
                return "Launcher slot " + key.Substring(7);
            if (key.StartsWith("l-shot-", StringComparison.OrdinalIgnoreCase))
                return "Screenshot " + key.Substring(7);
            if (key.StartsWith("w-todo-", StringComparison.OrdinalIgnoreCase))
                return "Toggle to-do " + key.Substring(7);
            if (key.StartsWith("ftog-", StringComparison.OrdinalIgnoreCase) || key.StartsWith("trow-", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("tcard-", StringComparison.OrdinalIgnoreCase) || key.StartsWith("mod-tog-", StringComparison.OrdinalIgnoreCase))
            {
                int dash = key.IndexOf('-');
                return Humanize(key.Substring(dash + 1));
            }
            if (key.StartsWith("sld-", StringComparison.OrdinalIgnoreCase) || key.StartsWith("fsld-", StringComparison.OrdinalIgnoreCase))
                return Humanize(key.Substring(key.IndexOf('-') + 1));
            if (key.StartsWith("seg-", StringComparison.OrdinalIgnoreCase))
            {
                int last = key.LastIndexOf('-');
                return last > 4 ? Humanize(key.Substring(4, last - 4)) : Humanize(key.Substring(4));
            }
            if (key.StartsWith("hk-", StringComparison.OrdinalIgnoreCase) && int.TryParse(key.AsSpan(3), out int hk))
                return "Shortcut " + (hk + 1).ToString();
            if (key.StartsWith("mod-up-", StringComparison.OrdinalIgnoreCase)) return "Move module up";
            if (key.StartsWith("mod-dn-", StringComparison.OrdinalIgnoreCase)) return "Move module down";
            if (key.StartsWith("trim-", StringComparison.OrdinalIgnoreCase)) return "Trim memory for " + Humanize(key.Substring(5));
            return Humanize(key);
        }

        public static AccessibleRole RoleFor(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return AccessibleRole.PushButton;
            string key = id.Trim();
            if (Roles.TryGetValue(key, out AccessibleRole exact)) return exact;
            if (key.StartsWith("tab-", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("pinw-", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("wtab-", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("cat-", StringComparison.OrdinalIgnoreCase))
                return AccessibleRole.PageTab;
            if (key.StartsWith("sld-", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("fsld-", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("c-mix-s-", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("preview-media-seek", StringComparison.OrdinalIgnoreCase))
                return AccessibleRole.Slider;
            if (key.StartsWith("ftog-", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("trow-", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("tcard-", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("mod-tog-", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("es-sc-", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("es-mon-", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("es-preset-", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("c-t-", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("c-snap-", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("wpin-", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("w-mode-", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("l-cap-", StringComparison.OrdinalIgnoreCase))
                return AccessibleRole.CheckButton;
            if (key.StartsWith("seg-", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("thm-", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("fnt-", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("accent-color-", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("c-pwr-", StringComparison.OrdinalIgnoreCase))
                return AccessibleRole.RadioButton;
            if (key.StartsWith("sres-", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("qs-row-", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("qs-act-", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("wp-card-", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("lang-opt-", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("start-", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("notif-open-", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("clip-row-", StringComparison.OrdinalIgnoreCase) ||
                (key.StartsWith("shelf-", StringComparison.OrdinalIgnoreCase) && IsDigits(key.AsSpan(6))) ||
                (key.StartsWith("web-", StringComparison.OrdinalIgnoreCase) && IsDigits(key.AsSpan(4))))
                return AccessibleRole.ListItem;
            if (key.StartsWith("step-", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("qr-mode-", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("wm-sc-", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("wm-st-", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("wm-disp-", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("dw-friends-flt-", StringComparison.OrdinalIgnoreCase))
                return AccessibleRole.RadioButton;
            if (key.StartsWith("todo-", StringComparison.OrdinalIgnoreCase))
                return AccessibleRole.CheckButton;
            if (key.StartsWith("ql-vid-toggle", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("qr-clip-toggle", StringComparison.OrdinalIgnoreCase))
                return AccessibleRole.CheckButton;
            return AccessibleRole.PushButton;
        }

        public static string Humanize(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return "Control";
            string s = id.Trim();
            if (s.StartsWith("btn-", StringComparison.OrdinalIgnoreCase) && s.Length > 4)
                return s.Substring(4).Trim();
            s = s.Replace('-', ' ').Replace('_', ' ');
            var sb = new StringBuilder(s.Length + 8);
            for (int i = 0; i < s.Length; ++i)
            {
                char c = s[i];
                if (i > 0 && char.IsUpper(c) &&
                    (char.IsLower(s[i - 1]) || (i + 1 < s.Length && char.IsLower(s[i + 1]))))
                    sb.Append(' ');
                sb.Append(c);
            }
            string result = sb.ToString();
            while (result.Contains("  ", StringComparison.Ordinal)) result = result.Replace("  ", " ");
            result = result.Trim();
            if (result.Length == 0) return "Control";
            // Split alpha/digit tokens such as "tab 3" stays readable already.
            return char.ToUpperInvariant(result[0]) + result.Substring(1);
        }

        private static bool IsDigits(ReadOnlySpan<char> span)
        {
            if (span.Length == 0) return false;
            for (int i = 0; i < span.Length; ++i)
                if (!char.IsDigit(span[i])) return false;
            return true;
        }
    }

    /// <summary>Pure keyboard focus order over the painted hit regions.</summary>
    public static class KeyboardFocus
    {
        public static bool IsFocusable(HitRegion region)
        {
            return region != null &&
                   !string.IsNullOrEmpty(region.Id) &&
                   region.IsActionable &&
                   region.Rect.Width > 0.5f &&
                   region.Rect.Height > 0.5f &&
                   region.AccessibleRole != AccessibleRole.StaticText;
        }

        public static List<HitRegion> Focusable(IReadOnlyList<HitRegion> regions)
        {
            var list = new List<HitRegion>();
            if (regions == null) return list;
            var indexById = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < regions.Count; ++i)
            {
                HitRegion region = regions[i];
                if (!IsFocusable(region)) continue;
                if (indexById.TryGetValue(region.Id, out int existing))
                {
                    // A later region with the same id is the topmost one.
                    list[existing] = region;
                }
                else
                {
                    indexById[region.Id] = list.Count;
                    list.Add(region);
                }
            }
            return list;
        }

        public static string FirstFocusable(IReadOnlyList<HitRegion> regions)
        {
            List<HitRegion> list = Focusable(regions);
            return list.Count > 0 ? list[0].Id : "";
        }

        public static string Move(string currentId, IReadOnlyList<HitRegion> regions, bool forward)
        {
            List<HitRegion> list = Focusable(regions);
            if (list.Count == 0) return "";
            int current = -1;
            if (!string.IsNullOrEmpty(currentId))
            {
                for (int i = list.Count - 1; i >= 0; --i)
                {
                    if (string.Equals(list[i].Id, currentId, StringComparison.Ordinal)) { current = i; break; }
                }
            }
            if (current < 0) return forward ? list[0].Id : list[list.Count - 1].Id;
            int next = (current + (forward ? 1 : -1) + list.Count) % list.Count;
            return list[next].Id;
        }

        // Spatial arrow navigation between focusable controls. Returns empty when
        // nothing lies in that direction.
        public static string Directional(string currentId, IReadOnlyList<HitRegion> regions, int dx, int dy)
        {
            if (string.IsNullOrEmpty(currentId) || (dx == 0 && dy == 0)) return "";
            List<HitRegion> list = Focusable(regions);
            HitRegion origin = null;
            for (int i = list.Count - 1; i >= 0; --i)
            {
                if (string.Equals(list[i].Id, currentId, StringComparison.Ordinal)) { origin = list[i]; break; }
            }
            if (origin == null) return "";
            float ox = origin.Rect.X + origin.Rect.Width * 0.5f;
            float oy = origin.Rect.Y + origin.Rect.Height * 0.5f;
            string bestId = "";
            float bestScore = float.MaxValue;
            foreach (HitRegion candidate in list)
            {
                if (candidate == origin || string.Equals(candidate.Id, origin.Id, StringComparison.Ordinal)) continue;
                float cx = candidate.Rect.X + candidate.Rect.Width * 0.5f;
                float cy = candidate.Rect.Y + candidate.Rect.Height * 0.5f;
                float vx = cx - ox;
                float vy = cy - oy;
                float primary = vx * dx + vy * dy;
                if (primary <= 1.0f) continue;
                float perpendicular = MathF.Abs(vx * dy - vy * dx);
                // A slight overlap on the perpendicular axis beats a long detour.
                float score = primary + perpendicular * 2.25f;
                if (score < bestScore)
                {
                    bestScore = score;
                    bestId = candidate.Id;
                }
            }
            return bestId;
        }
    }

    /// <summary>
    /// Window-level accessible object for the borderless custom-drawn windows.
    /// Children are the actionable hit regions of the last painted frame, with
    /// names/roles for UIA and default actions that run the same code as a click.
    /// </summary>
    public sealed class GlassFormAccessibleObject : Control.ControlAccessibleObject
    {
        private readonly Control _owner;
        private readonly Func<IReadOnlyList<HitRegion>> _regionsProvider;
        private readonly Func<string> _focusedIdProvider;
        private readonly Func<float> _dipScaleProvider;
        private readonly Action<string> _focusRequest;
        private readonly string _defaultName;

        public GlassFormAccessibleObject(Control owner, string defaultName,
            Func<IReadOnlyList<HitRegion>> regionsProvider, Func<string> focusedIdProvider,
            Func<float> dipScaleProvider, Action<string> focusRequest = null)
            : base(owner)
        {
            _owner = owner;
            _defaultName = defaultName ?? "RustPixel";
            _regionsProvider = regionsProvider;
            _focusedIdProvider = focusedIdProvider;
            _dipScaleProvider = dipScaleProvider;
            _focusRequest = focusRequest;
        }

        public override string Name
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(_owner?.AccessibleName)) return _owner.AccessibleName;
                if (!string.IsNullOrWhiteSpace(_owner?.Text)) return _owner.Text;
                return _defaultName;
            }
            set
            {
                try { if (_owner != null) _owner.AccessibleName = value; } catch { }
            }
        }

        public override AccessibleRole Role => AccessibleRole.Window;

        public override string Description =>
            !string.IsNullOrWhiteSpace(_owner?.AccessibleDescription) ? _owner.AccessibleDescription : "";

        internal List<HitRegion> Snapshot()
        {
            try
            {
                IReadOnlyList<HitRegion> raw = _regionsProvider?.Invoke();
                return KeyboardFocus.Focusable(raw);
            }
            catch
            {
                return new List<HitRegion>();
            }
        }

        public override int GetChildCount() => Snapshot().Count;

        public override AccessibleObject GetChild(int index)
        {
            List<HitRegion> list = Snapshot();
            if (index < 0 || index >= list.Count) return null;
            return new HitRegionAccessibleObject(this, _owner, list, index, _dipScaleProvider, _focusedIdProvider, _focusRequest);
        }

        public override AccessibleObject GetFocused()
        {
            string id = "";
            try { id = _focusedIdProvider?.Invoke() ?? ""; } catch { }
            if (string.IsNullOrEmpty(id)) return null;
            List<HitRegion> list = Snapshot();
            for (int i = 0; i < list.Count; ++i)
            {
                if (string.Equals(list[i].Id, id, StringComparison.Ordinal))
                    return new HitRegionAccessibleObject(this, _owner, list, i, _dipScaleProvider, _focusedIdProvider, _focusRequest);
            }
            return null;
        }

        public override AccessibleObject GetSelected() => GetFocused();

        public override AccessibleObject Navigate(AccessibleNavigation navdir)
        {
            List<HitRegion> list = Snapshot();
            if (list.Count == 0) return null;
            switch (navdir)
            {
                case AccessibleNavigation.FirstChild:
                    return new HitRegionAccessibleObject(this, _owner, list, 0, _dipScaleProvider, _focusedIdProvider, _focusRequest);
                case AccessibleNavigation.LastChild:
                    return new HitRegionAccessibleObject(this, _owner, list, list.Count - 1, _dipScaleProvider, _focusedIdProvider, _focusRequest);
                default:
                    return base.Navigate(navdir);
            }
        }
    }

    internal sealed class HitRegionAccessibleObject : AccessibleObject
    {
        private readonly GlassFormAccessibleObject _parent;
        private readonly Control _owner;
        private readonly IReadOnlyList<HitRegion> _regions;
        private readonly int _index;
        private readonly Func<float> _dipScale;
        private readonly Func<string> _focusedId;
        private readonly Action<string> _focusRequest;

        public HitRegionAccessibleObject(GlassFormAccessibleObject parent, Control owner, IReadOnlyList<HitRegion> regions,
            int index, Func<float> dipScale, Func<string> focusedId, Action<string> focusRequest)
        {
            _parent = parent;
            _owner = owner;
            _regions = regions;
            _index = index;
            _dipScale = dipScale;
            _focusedId = focusedId;
            _focusRequest = focusRequest;
        }

        private HitRegion Region => _regions[_index];

        public override string Name
        {
            get
            {
                string name = Region.AccessibleName;
                return !string.IsNullOrWhiteSpace(name) ? name : AccessibleLabels.NameFor(Region.Id);
            }
            set { }
        }

        public override AccessibleRole Role =>
            Region.AccessibleRole == AccessibleRole.Default ? AccessibleRole.PushButton : Region.AccessibleRole;

        public override string Description => Region.AccessibleDescription ?? "";

        public override string DefaultAction =>
            Role == AccessibleRole.Slider ? "Adjust" : Role == AccessibleRole.CheckButton ? "Toggle" : "Press";

        public override string KeyboardShortcut =>
            Role == AccessibleRole.PushButton ? "Enter" : "";

        public override string Value
        {
            get
            {
                if (Region.SliderValue.HasValue)
                    return $"{MathF.Round(Math.Clamp(Region.SliderValue.Value, 0.0f, 1.0f) * 100.0f)}%";
                if (Region.ToggleState.HasValue) return Region.ToggleState.Value ? "On" : "Off";
                return "";
            }
            set { }
        }

        public override AccessibleStates State
        {
            get
            {
                AccessibleStates state = AccessibleStates.Focusable | AccessibleStates.Selectable;
                string focused = "";
                try { focused = _focusedId?.Invoke() ?? ""; } catch { }
                if (string.Equals(focused, Region.Id, StringComparison.Ordinal))
                    state |= AccessibleStates.Focused | AccessibleStates.Selected;
                if (Region.ToggleState.HasValue)
                {
                    if (Region.ToggleState.Value) state |= AccessibleStates.Checked;
                    else state |= AccessibleStates.None;
                }
                return state;
            }
        }

        public override Rectangle Bounds
        {
            get
            {
                try
                {
                    if (_owner == null || _owner.IsDisposed) return Rectangle.Empty;
                    float scale = Math.Max(0.1f, _dipScale?.Invoke() ?? 1.0f);
                    Point origin = _owner.PointToScreen(Point.Empty);
                    RectangleF r = Region.Rect;
                    return new Rectangle(
                        origin.X + (int)MathF.Round(r.X * scale),
                        origin.Y + (int)MathF.Round(r.Y * scale),
                        Math.Max(1, (int)MathF.Round(r.Width * scale)),
                        Math.Max(1, (int)MathF.Round(r.Height * scale)));
                }
                catch
                {
                    return Rectangle.Empty;
                }
            }
        }

        public override AccessibleObject Parent => _parent;

        public override void DoDefaultAction()
        {
            HitRegion region = Region;
            if (region.OnClick == null) return;
            RunOnOwner(() => { try { region.OnClick(); } catch { } });
        }

        public override void Select(AccessibleSelection flags)
        {
            if ((flags & (AccessibleSelection.TakeFocus | AccessibleSelection.TakeSelection)) == 0) return;
            RunOnOwner(() => { try { _focusRequest?.Invoke(Region.Id); } catch { } });
        }

        public override AccessibleObject Navigate(AccessibleNavigation navdir)
        {
            switch (navdir)
            {
                case AccessibleNavigation.Next:
                    return _index + 1 < _regions.Count ? _parent.GetChild(_index + 1) : null;
                case AccessibleNavigation.Previous:
                    return _index > 0 ? _parent.GetChild(_index - 1) : null;
                case AccessibleNavigation.FirstChild:
                    return _parent.GetChild(0);
                case AccessibleNavigation.LastChild:
                    return _parent.GetChild(_regions.Count - 1);
                case AccessibleNavigation.Up:
                case AccessibleNavigation.Down:
                case AccessibleNavigation.Left:
                case AccessibleNavigation.Right:
                    return _parent;
                default:
                    return base.Navigate(navdir);
            }
        }

        private void RunOnOwner(Action action)
        {
            try
            {
                if (_owner == null || _owner.IsDisposed) return;
                if (_owner.IsHandleCreated && _owner.InvokeRequired) _owner.BeginInvoke(action);
                else action();
            }
            catch { }
        }
    }
}
