using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace RustPixel.Core
{
    /// <summary>
    /// Display-language lookup for the Windows app. English is the source language and
    /// stays the default, so an unchanged install reads exactly as before. Russian comes
    /// from Timur Korzhavin's translation (see Localization.Russian.cs).
    ///
    /// Every string that reaches a text renderer passes through <see cref="T"/>, which
    /// reads the live settings value. A language change therefore shows on the next
    /// repaint, with no restart. English text with no Russian entry stays English and is
    /// written to %TEMP%\rustpixel_untranslated.txt so it can be sent to the translator.
    /// </summary>
    internal static partial class Localization
    {
        public const string EnglishCode = "en";
        public const string RussianCode = "ru";
        public const string SpanishCode = "es";
        public const string FrenchCode = "fr";
        public const string GermanCode = "de";

        /// <summary>Codes offered in Settings, in display order.</summary>
        public static readonly (string Code, string Label)[] LanguageOptions =
        {
            (EnglishCode, "English"),
            (RussianCode, "Русский"),
            (SpanishCode, "Español"),
            (FrenchCode, "Français"),
            (GermanCode, "Deutsch")
        };

        // Shorter Russian wording where the full sentence does not fit one line.
        private static readonly Dictionary<string, string> RussianOverrides = new(StringComparer.Ordinal)
        {
            ["Live interactive preview — click pill, play, skip, scrub, or change theme."] =
                "Предпросмотр: нажмите капсулу, играйте.",
            ["RustPixel {0} Settings"] = "Настройки RustPixel {0}",
            // Island labels that run past their fixed tile, segment or pill.
            ["Click to mute"] = "Без звука",
            ["Check camera"] = "Камера",
            ["Night light"] = "Ночной",
            ["Balanced"] = "Баланс",
            ["Perf"] = "Макс.",
            ["Full"] = "Всё",
            ["Tabs"] = "Вклад.",
            ["Focus timer"] = "Таймер",
            ["Add"] = "Нов.",
            ["Fill"] = "Залить",
            ["Fit"] = "Ровно",
            ["FIT"] = "Размер",
            ["Center"] = "Центр",
            ["Span"] = "Весь",
            ["Tile"] = "Плитка",
            ["Span"] = "Всё",
            ["Off"] = "Нет",
            ["Send to phone"] = "На телефон",
            ["Folder"] = "Папка",
            ["Mic"] = "Микр.",
            ["Recent captures"] = "Недавние",
            ["Speakers (Default)"] = "Динамики",
            ["Live microphone level & audio device checks."] = "Уровень микрофона и проверка звука.",
            ["Send to phone"] = "На телефон",
            ["Download app"] = "Скачать",
            ["Download the app"] = "Скачать",
            ["Скачать приложение"] = "Скачать",
            ["Less"] = "Скрыть",
            ["More"] = "Ещё",
            ["Clear chat"] = "Сброс",
            ["Clear"] = "Сброс",
            ["TOP MEMORY APPS"] = "ПО ПАМЯТИ",
            ["Working Sets · Standby · Modified · File Cache · Combine"] = "Наборы · Резерв · Измен. · Кэш",
            ["Temp, crash logs & shader cache only · Cookies & files safe"] = "Только временные файлы и кэш шейдеров.",
            ["When off, nothing installs until you press a button below. The version menu is locked while this is on."] = "Выкл. Установка вручную.",
            ["Supports PowerShell & CMD, cd navigation, and scrollable history."] = "PowerShell и CMD, cd, история.",
            ["PNG, JPG, WebP, BMP, GIF or PDF · drop it anywhere on the island"] = "PNG, JPG, WebP, BMP, GIF или PDF · тащите сюда",
            ["Click a thumbnail to set it. Stills replace live video."] = "Нажмите миниатюру, чтобы выбрать.",
            // Island cards that Timur's table left in English.
            ["Ready to optimize"] = "Готово к очистке",
            ["Clean RAM"] = "Очистить ОЗУ",
            ["Clean Temp"] = "Очистить",
            ["Scan"] = "Скан",
            ["Storage Optimizer"] = "Оптимизатор",
            ["Bring to front"] = "Вперёд",
            ["End task"] = "Завершить",
            ["Copy URL"] = "URL",
            ["Choose"] = "Выбрать",
            ["Convert"] = "Конверт.",
            ["Drop files here"] = "Сюда",
            ["Ask your AI…"] = "Спросите ИИ…",
            ["Desktop Picker"] = "Выбор обоев",
            ["Focus"] = "Фокус",
            ["Battery"] = "Батарея",
            ["AI usage"] = "ИИ",
            ["BY MODEL"] = "ПО МОДЕЛЯМ",
            ["ALL-TIME"] = "ВСЕГО",
            ["Deep"] = "Глубоко",
            ["Close all windows ({0})"] = "Закрыть все ({0})",
            ["Connect Discord (1-time setup)"] = "Подключить Discord",
            ["Chat overlay is stopped."] = "Чат остановлен.",
            ["Ask Freebuff"] = "Спросить Freebuff",
            ["AI Assistant"] = "ИИ-помощник",
            ["Active in Mic muted"] = "Микрофон выкл.",
            ["Active safe"] = "Безопасно",
            ["Hearing you"] = "Слышу вас",
            // Storage card, built from parts.
            ["free"] = "свободно",
            ["reclaimable"] = "можно вернуть",
            ["files"] = "файлов",
            ["temp files"] = "файлов",
            ["Freed"] = "Освобождено",
            ["Already clean · No unused temp files"] = "Уже чисто · Нет временных файлов",
            ["Storage is clean"] = "Хранилище чисто",
            ["Scanning…"] = "Скан…",
            ["Cleaning…"] = "Очистка…",
            ["ON"] = "Да",
            ["OFF"] = "Нет",
            ["Less"] = "Скрыть",
            ["More"] = "Ещё",
            ["Trim"] = "Очистить",
            ["Full"] = "Всё",
            ["Get the app"] = "Скачать",
            ["Keep RAM low"] = "RAM низко",
            ["Off until you turn it on. Allow each phone directly here."] = "Выкл. Включайте телефоны здесь.",
            // Island labels Timur's table left in English.
            ["All"] = "Все",
            ["Images"] = "Фото",
            ["Live"] = "В эфире",
            ["Open Portal"] = "Открыть",
            ["Open folder"] = "Открыть",
            ["Original size"] = "Оригинал",
            ["Output folder"] = "Вывод",
            ["Record"] = "Запись",
            ["Repos"] = "Репо",
            ["Run"] = "Запуск",
            ["Screenshot"] = "Снимок",
            ["See Screen"] = "Экран",
            ["Send"] = "Отпр.",
            ["Setup & Connect"] = "Настройка",
            ["Snip"] = "Фрагмент",
            ["Snippets"] = "Фрагменты",
            ["Sound"] = "Звук",
            ["Sync"] = "Синхр.",
            ["Text"] = "Текст",
            ["User"] = "Проф.",
            ["Voice, from the notch"] = "Голос из выреза",
            ["total in"] = "всего в",
            ["today"] = "сегодня",
            ["day streak"] = "дней подряд",
            ["longest"] = "рекорд",
            ["Updated"] = "Обновлено",
            ["m ago"] = " м назад",
            ["repos"] = "репо",
            ["min"] = "мин",
            // Settings window.
            ["Album art, song name, artist and play/pause matching your theme or song gradient."] = "Обложка, название, артист и плей под тему.",
            ["Always"] = "Всегда",
            ["Analog clock"] = "Аналог.",
            ["Auto-update latest features"] = "Автообновление",
            ["Clock"] = "Часы",
            ["Custom date"] = "Своя дата",
            ["Download latest version"] = "Скачать версию",
            ["Flip clock"] = "Флип-часы",
            ["Focus Center"] = "Центр фокуса",
            ["Glass"] = "Стекло",
            ["Left + Stack"] = "Слева + столка",
            ["Net speed"] = "Скорость",
            ["Next Weekend"] = "Выходные",
            ["On restores the tab you were last viewing; off always opens onto Music."] = "Открывает последнюю вкладку.",
            ["Open / close island"] = "Открыть / закрыть",
            ["Pick .exe"] = "Выбрать .exe",
            ["Play / pause media"] = "Плей / пауза",
            ["Play a track to sync lyrics"] = "Трек для текста",
            ["Play music to spin"] = "Музыка для вращения",
            ["Right-Click"] = "Правый клик",
            ["Second screen (phone as an extra display)"] = "Второй экран (телефон)",
            ["Show a brief toast when a physical USB device is plugged in or removed"] = "Уведомление при подключении USB",
            ["Show live microphone animation on the resting notch (click X on the pill to dismiss)"] = "Анимация микрофона на чёлке",
            ["Stack + Right"] = "Столка + справа",
            ["System stats"] = "Система",
            ["USB device popups"] = "Уведомления USB",
            ["Weather"] = "Погода",
            ["+ Add app"] = "+ Приложение",
            ["Candy glass"] = "Стекло candy",
            ["Clipboard history"] = "История",
            ["Clock timestamps in notifications"] = "Время в уведомлениях",
            ["Each screen's own apps"] = "Приложения по экранам",
            ["Enable Quick Start"] = "Включить быстрый старт",
            ["Enable game overlay"] = "Включить оверлей",
            ["General"] = "Общие",
            ["Global Ctrl+Alt+M mute notice"] = "Уведомление Ctrl+Alt+M",
            ["Higher contrast"] = "Больше контраста",
            ["Live recording timer while OBS records"] = "Таймер записи OBS",
            ["Mode"] = "Режим",
            ["Movable stream chat drawer"] = "Чат стрима",
            ["Mute microphone"] = "Выключить микро",
            ["New notifications appear in the island and stay in one list"] = "Уведомления идут в островок",
            ["Normal"] = "Обычно",
            ["Notch"] = "Чёлка",
            ["Notice duration"] = "Длительность",
            ["Notifications in the island"] = "Уведомления в островке",
            ["OBS recording pill"] = "Пилюля OBS",
            ["On every screen"] = "На всех экранах",
            ["Quick Start launcher"] = "Быстрый старт",
            ["Red microphone banner in the top notch"] = "Красная полоса микро",
            ["Reduce motion"] = "Меньше движения",
            ["Sakura"] = "Сакура",
            ["Screen color picker"] = "Пипетка цвета",
            ["Show volume level in the island popup"] = "Громкость в островке",
            ["Slim strip"] = "Полоса",
            ["Snap transitions without spring bounce"] = "Переходы без пружины",
            ["Strip background"] = "Фон полосы",
            ["Stronger borders and adaptive ink (adjust Font size in Appearance)"] = "Сильные рамки и адаптивный цвет",
            ["Top voice waveform bar"] = "Волна голоса сверху",
            ["Volume in the island"] = "Громкость в островке",
            ["Accent"] = "Акцент",
            ["Batteries"] = "Батареи",
            ["Graphite"] = "Графит",
            ["Photos"] = "Фото",
            ["Surface"] = "Поверхность",
            ["Theme"] = "Тема",
            ["Countdown"] = "Отсчёт",
            ["Notifications"] = "Уведомления",
            ["Microphone (Live Level)"] = "Микрофон (уровень)",
            ["Ready for calls"] = "Готово"
        };

        // Second lookup that ignores case, so an upper-case section header such as
        // "GENERAL" still finds "General".
        private static readonly Dictionary<string, string> RussianLoose = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, string> SpanishLoose = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, string> FrenchLoose = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, string> GermanLoose = new(StringComparer.OrdinalIgnoreCase);

        static Localization()
        {
            foreach (var pair in Russian) RussianLoose[pair.Key] = pair.Value;
            foreach (var pair in Spanish) SpanishLoose[pair.Key] = pair.Value;
            foreach (var pair in French) FrenchLoose[pair.Key] = pair.Value;
            foreach (var pair in German) GermanLoose[pair.Key] = pair.Value;
        }

        private static readonly object Sync = new();
        private static readonly HashSet<string> MissingSeen = new(StringComparer.Ordinal);
        private static long _lastFlushTicks;
        private static string _lastWritten = "";

        /// <summary>Raised after the display language changes.</summary>
        public static event Action LanguageChanged;

        /// <summary>The active display language, always one of the offered codes.</summary>
        public static string ActiveCode => Normalize(CurrentConfiguredCode);

        public static bool IsRussian => string.Equals(ActiveCode, RussianCode, StringComparison.Ordinal);

        public static bool IsEnglish => string.Equals(ActiveCode, EnglishCode, StringComparison.Ordinal);

        /// <summary>Number of English strings that have a Russian translation.</summary>
        public static int RussianStringCount => Russian.Count;

        public static string MissingTextLogPath => Path.Combine(Path.GetTempPath(), "rustpixel_untranslated.txt");

        private static string CurrentConfiguredCode
        {
            get
            {
                try { return GlobalAppState.Instance?.Settings?.Language; }
                catch { return EnglishCode; }
            }
        }

        /// <summary>Maps any stored value (including a legacy "system") to a supported code.</summary>
        public static string Normalize(string code)
        {
            if (!string.IsNullOrWhiteSpace(code))
            {
                string trimmed = code.Trim();
                foreach (var opt in LanguageOptions)
                    if (string.Equals(opt.Code, trimmed, StringComparison.OrdinalIgnoreCase)) return opt.Code;
            }
            return EnglishCode;
        }

        /// <summary>
        /// Returns the display text for an English UI string. English is returned
        /// untouched when English is active, when the lookup misses, or when the text is
        /// already translated.
        /// </summary>
        public static string T(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            string code = ActiveCode;
            if (string.Equals(code, EnglishCode, StringComparison.Ordinal)) return text;
            Dictionary<string, string> table = TableFor(code);
            Dictionary<string, string> loose = LooseFor(code);
            if (table == null) return text;
            if (string.Equals(code, RussianCode, StringComparison.Ordinal) &&
                RussianOverrides.TryGetValue(text, out string shorter) && !string.IsNullOrEmpty(shorter))
                return shorter;
            if (table.TryGetValue(text, out string translated) && !string.IsNullOrEmpty(translated)) return translated;
            if (ConfigsTable.TryGetValue(code + "\u001f" + text, out translated) && !string.IsNullOrEmpty(translated)) return translated;
            if (loose != null && loose.TryGetValue(text, out translated) && !string.IsNullOrEmpty(translated)) return translated;
            NoteMissing(text);
            return text;
        }

        private static Dictionary<string, string> TableFor(string code)
        {
            switch (code)
            {
                case RussianCode: return Russian;
                case SpanishCode: return Spanish;
                case FrenchCode: return French;
                case GermanCode: return German;
                default: return null;
            }
        }

        private static Dictionary<string, string> LooseFor(string code)
        {
            switch (code)
            {
                case RussianCode: return RussianLoose;
                case SpanishCode: return SpanishLoose;
                case FrenchCode: return FrenchLoose;
                case GermanCode: return GermanLoose;
                default: return null;
            }
        }

        /// <summary>Translates a composite label such as "Installed v0.5.151" by its verb part.</summary>
        public static string TPre(string text, string englishPrefix, string russianPrefix)
        {
            if (!IsRussian) return text;
            if (text != null && englishPrefix != null && text.StartsWith(englishPrefix, StringComparison.Ordinal))
                return russianPrefix + text.Substring(englishPrefix.Length);
            return T(text);
        }

        /// <summary>Changes the display language, persists nothing, and asks open windows to repaint.</summary>
        public static void NotifyLanguageChanged()
        {
            FlushMissing();
            LanguageChanged?.Invoke();
        }

        // ----------------------------------------------------------------
        // Missing-text log: one deduplicated, sorted list per session.
        // ----------------------------------------------------------------

        private static void NoteMissing(string text)
        {
            if (!LooksLikeUiText(text)) return;
            lock (Sync)
            {
                if (!MissingSeen.Add(text)) return;
                long now = Environment.TickCount64;
                if (now - _lastFlushTicks < 400) return;
                _lastFlushTicks = now;
                WriteMissingLocked();
            }
        }

        /// <summary>Writes the missing-text list now. Safe to call at any time.</summary>
        public static void FlushMissing()
        {
            lock (Sync) WriteMissingLocked();
        }

        private static void WriteMissingLocked()
        {
            if (MissingSeen.Count == 0) return;
            try
            {
                var lines = new List<string>(MissingSeen);
                lines.Sort(StringComparer.Ordinal);
                var sb = new StringBuilder();
                foreach (string line in lines) sb.Append(line.Replace("\r", " ").Replace("\n", "\\n")).Append('\n');
                string body = sb.ToString();
                if (string.Equals(body, _lastWritten, StringComparison.Ordinal)) return;
                _lastWritten = body;
                var outText = new StringBuilder();
                outText.Append("# RustPixel: English text with no translation yet for ").Append(ActiveCode).Append(".\n");
                outText.Append("# ").Append(lines.Count).Append(lines.Count == 1 ? " string.\n" : " strings.\n");
                outText.Append(body);
                File.WriteAllText(MissingTextLogPath, outText.ToString(), new UTF8Encoding(true));
            }
            catch { }
        }

        /// <summary>
        /// Keeps the log to real UI text: no clocks, percentages, paths, URLs or text
        /// that is already Russian.
        /// </summary>
        private static bool LooksLikeUiText(string text)
        {
            string t = text.Trim();
            if (t.Length < 2 || t.Length > 200) return false;
            bool hasLetter = false, hasDigit = false;
            foreach (char c in t)
            {
                if (c >= '\u0400' && c <= '\u04FF') return false;
                if (char.IsLetter(c)) hasLetter = true;
                else if (char.IsDigit(c)) hasDigit = true;
            }
            if (!hasLetter) return false;
            if (hasDigit && t.IndexOf(' ') < 0) return false;
            // Values such as "3:42 AM", "0 KB/s" or "6d 13h 17m" are data, not UI text.
            if (hasDigit)
            {
                bool hasWord = false;
                int run = 0;
                bool lower = false;
                foreach (char c in t)
                {
                    if (char.IsLetter(c))
                    {
                        run++;
                        if (char.IsLower(c)) lower = true;
                    }
                    else
                    {
                        if (run >= 3 && lower) hasWord = true;
                        run = 0;
                        lower = false;
                    }
                }
                if (run >= 3 && lower) hasWord = true;
                if (!hasWord) return false;
            }
            if (t[0] == '#') return false;                     // #FFFFFF
            if (t.Length <= 3) return false;                   // AM, PM, Hz
            if (t.IndexOf('\\') >= 0) return false;
            if (t.IndexOf("://", StringComparison.Ordinal) >= 0) return false;
            if (t.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }
    }
}
