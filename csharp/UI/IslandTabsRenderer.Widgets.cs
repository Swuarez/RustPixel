using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using OpenPixel.Core;
using OpenPixel.Rendering;
using OpenPixel.Services;

namespace OpenPixel.UI
{
    public static partial class IslandTabsRenderer
    {
        // ====================================================================
        // 2x2 Island Widget Slot Renderer (Today, Focus timer, Weather,
        // System stats with sparklines, Clock, To do, Photos, Batteries)
        // ====================================================================
        public static void RenderIslandWidgetSlot(
            LiquidGlassRenderer r, GlobalAppState state, AppSettings s, ThemeSpec theme,
            string widgetId, RectangleF t, Action<WidgetType> onToggleDesktopWidget)
        {
            // Apply the Widgets color picker across all island widgets when customized
            Color widgetPickerCol = Color.FromArgb(s.DayClockAccentColorArgb);
            if (widgetPickerCol.A >= 30 && widgetPickerCol.ToArgb() != Color.White.ToArgb())
            {
                theme = new ThemeSpec
                {
                    Name = theme.Name,
                    Fill = theme.Fill,
                    Edge = theme.Edge,
                    Accent = widgetPickerCol,
                    TextPrimary = theme.IsLight ? theme.TextPrimary : widgetPickerCol,
                    TextMuted = theme.TextMuted,
                    TextFaint = theme.TextFaint,
                    DefaultBar = theme.DefaultBar,
                    IsGlass = theme.IsGlass,
                    IsLight = theme.IsLight
                };
            }

            // Liquid Glass / Acrylic: translucent crystal glass tiles with subtle top specular sheen (never solid black!)
            bool glassTile = theme.IsGlass || s.Theme == SurfaceTheme.Acrylic;
            if (glassTile)
            {
                r.FillRoundedRect(t, 14.0f, Color.FromArgb(30, 255, 255, 255));
                using (var tp = RoundedRectPath(t, 14.0f))
                using (var sheen = new LinearGradientBrush(
                    new RectangleF(t.X, t.Y, t.Width, Math.Max(4.0f, t.Height * 0.55f)),
                    Color.FromArgb(34, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90.0f))
                {
                    Region prevC = r.G.Clip;
                    r.G.SetClip(tp, CombineMode.Intersect);
                    r.G.FillRectangle(sheen, t.X, t.Y, t.Width, t.Height * 0.55f);
                    r.G.Clip = prevC;
                }
                r.DrawRoundedRect(t, 14.0f, Color.FromArgb(66, 255, 255, 255), 1.0f);
            }
            else
            {
                Color tileBg = theme.IsLight ? Color.FromArgb(26, 12, 12, 14) : Color.FromArgb(32, 255, 255, 255);
                r.FillRoundedRect(t, 14.0f, tileBg);
                r.DrawRoundedRect(t, 14.0f, theme.IsLight ? Color.FromArgb(26, 12, 12, 14) : Color.FromArgb(28, 255, 255, 255), 1.0f);
            }

            WidgetType mappedType = widgetId switch
            {
                "dayclock" => WidgetType.DayClock,
                "calendar" => WidgetType.Calendar,
                "focus" => WidgetType.FocusTimer,
                "weather" => WidgetType.MinimalWeather,
                "stats" => WidgetType.PcStats,
                "clock" => WidgetType.WorldClock,
                "todo" => WidgetType.TodoList,
                "photos" => WidgetType.Photos,
                "batteries" => WidgetType.Batteries,
                "nowplaying" => WidgetType.NowPlaying,
                "analogclock" => WidgetType.AnalogClock,
                "flipclock" => WidgetType.FlipClock,
                "netspeed" => WidgetType.NetSpeed,
                "countdown" => WidgetType.Countdown,
                "quote" => WidgetType.DailyQuote,
                "friends" => WidgetType.OnlineFriends,
                _ => WidgetType.DayClock
            };

            // Dedicated top-right desktop-pin toggle button (so clicking inside Calendar/Focus/Todo/etc.
            // interacts with the widget instead of accidentally removing your desktop widget!)
            if (onToggleDesktopWidget != null)
            {
                var pinBtn = new RectangleF(t.Right - 24.0f, t.Y + 6.0f, 18.0f, 18.0f);
                float pinHov = EaseHover(state, $"island-wpin-{widgetId}", r.IsHovered(pinBtn, state.PointerDipX, state.PointerDipY));
                bool isPinned = AuxiliaryWindows.HasDesktopWidget(mappedType);
                if (pinHov > 0.01f || isPinned)
                {
                    r.FillRoundedRect(pinBtn, 6.0f, isPinned
                        ? Color.FromArgb((int)(48 + 30 * pinHov), theme.Accent.R, theme.Accent.G, theme.Accent.B)
                        : Color.FromArgb((int)(24 * pinHov), theme.TextPrimary.R, theme.TextPrimary.G, theme.TextPrimary.B));
                }
                r.DrawLucideIcon("pin", pinBtn.X + 9.0f, pinBtn.Y + 9.0f, 9.5f,
                    isPinned ? theme.Accent : Color.FromArgb((int)(120 + 115 * pinHov), theme.TextMuted.R, theme.TextMuted.G, theme.TextMuted.B), 1.5f);
                r.AddHitRegion($"island-wpin-{widgetId}", pinBtn, () => onToggleDesktopWidget(mappedType));
            }

            switch (widgetId)
            {
                case "dayclock":
                {
                    // Exact custom lined Anurati weekday font + Quicksand date & time matching the home-screen Day Clock
                    DateTime now = DateTime.Now;
                    Color inkCol = Color.FromArgb(s.DayClockAccentColorArgb);
                    if (inkCol.A < 30 || theme.IsLight) inkCol = theme.TextPrimary;
                    string weekday = now.ToString("dddd", System.Globalization.CultureInfo.InvariantCulture).ToUpperInvariant();
                    string dateStr = now.ToString("dd MMMM, yyyy.", System.Globalization.CultureInfo.InvariantCulture).ToUpperInvariant();
                    string timeStr = s.Use24HourClock
                        ? now.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)
                        : now.ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture);
                    if (s.DayClockShowDashes) timeStr = $"- {timeStr} -";

                    float cx = t.X + t.Width * 0.5f;
                    float daySz = Math.Clamp(t.Height * 0.25f, 13.0f, 20.0f);
                    UiFonts.DrawSkiaTrackedText(r.G, useAnurati: true, daySz, weekday, cx, t.Y + 10.0f, 3.0f, inkCol);
                    float dateSz = Math.Clamp(t.Height * 0.13f, 9.0f, 12.0f);
                    UiFonts.DrawSkiaTrackedText(r.G, useAnurati: false, dateSz, dateStr, cx, t.Y + t.Height * 0.46f, 1.0f, Color.FromArgb(210, inkCol.R, inkCol.G, inkCol.B));
                    float timeSz = Math.Clamp(t.Height * 0.14f, 9.5f, 12.5f);
                    UiFonts.DrawSkiaTrackedText(r.G, useAnurati: false, timeSz, timeStr, cx, t.Y + t.Height * 0.69f, 1.0f, inkCol);
                    break;
                }

                case "calendar":
                {
                    DateTime today = DateTime.Today;
                    int week = System.Globalization.ISOWeek.GetWeekOfYear(today);
                    Color accentPill = theme.Accent;

                    if (t.Height >= 115.0f)
                    {
                        // Full-month real calendar view (when pinned to notch top, in tabbed mode, or expanded)
                        DateTime viewMonth = new DateTime(today.Year, today.Month, 1).AddMonths(_calendarMonthOffset);
                        int daysInMonth = DateTime.DaysInMonth(viewMonth.Year, viewMonth.Month);
                        int startDow = (int)viewMonth.DayOfWeek;

                        r.DrawTextStr(viewMonth.ToString("MMMM yyyy"), new RectangleF(t.X + 12, t.Y + 4, t.Width - 128, 20), 11.4f, true, theme.TextPrimary);

                        if (_calendarMonthOffset != 0)
                        {
                            var todayBtn = new RectangleF(t.Right - 104, t.Y + 4, 44, 19);
                            r.FillRoundedRect(todayBtn, 6.0f, Color.FromArgb(34, accentPill.R, accentPill.G, accentPill.B));
                            r.DrawTextStr("Today", todayBtn, 8.0f, true, accentPill, hAlign: StringAlignment.Center);
                            r.AddHitRegion("w-cal-today", todayBtn, () => _calendarMonthOffset = 0);
                        }

                        var prevBtn = new RectangleF(t.Right - 54, t.Y + 4, 22, 19);
                        var nextBtn = new RectangleF(t.Right - 28, t.Y + 4, 22, 19);
                        r.FillRoundedRect(prevBtn, 6.0f, Color.FromArgb(26, theme.TextPrimary.R, theme.TextPrimary.G, theme.TextPrimary.B));
                        r.FillRoundedRect(nextBtn, 6.0f, Color.FromArgb(26, theme.TextPrimary.R, theme.TextPrimary.G, theme.TextPrimary.B));
                        r.DrawTextStr("\u2039", prevBtn, 11.0f, true, theme.TextPrimary, hAlign: StringAlignment.Center);
                        r.DrawTextStr("\u203A", nextBtn, 11.0f, true, theme.TextPrimary, hAlign: StringAlignment.Center);
                        r.AddHitRegion("w-cal-prev", prevBtn, () => _calendarMonthOffset--);
                        r.AddHitRegion("w-cal-next", nextBtn, () => _calendarMonthOffset++);

                        string[] dows = { "Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat" };
                        float gridX = t.X + 8.0f;
                        float colW = (t.Width - 16.0f) / 7.0f;
                        float dowY = t.Y + 26.0f;
                        for (int d = 0; d < 7; ++d)
                        {
                            r.DrawTextStr(dows[d], new RectangleF(gridX + d * colW, dowY, colW, 14), 7.8f, true, theme.TextMuted, hAlign: StringAlignment.Center);
                        }

                        int totalCells = startDow + daysInMonth;
                        int rows = (int)Math.Ceiling(totalCells / 7.0);
                        float gridTop = dowY + 15.0f;
                        float rowH = Math.Min(20.0f, (t.Bottom - gridTop - 4.0f) / Math.Max(4, rows));
                        for (int day = 1; day <= daysInMonth; ++day)
                        {
                            int cell = startDow + (day - 1);
                            int col = cell % 7;
                            int row = cell / 7;
                            var cellR = new RectangleF(gridX + col * colW + 2.0f, gridTop + row * rowH, colW - 4.0f, rowH - 1.5f);
                            bool isToday = viewMonth.Year == today.Year && viewMonth.Month == today.Month && day == today.Day;
                            if (isToday)
                            {
                                r.FillRoundedRect(cellR, 6.0f, accentPill);
                            }
                            r.DrawTextStr(day.ToString(), cellR, 8.6f, isToday,
                                isToday ? ThemeSpec.AdaptiveInkForBackground(accentPill) : theme.TextPrimary,
                                mono: true, hAlign: StringAlignment.Center);
                        }
                        break;
                    }

                    // Compact 2x2 Today tile: always shows real DateTime.Today + "Full" button to open full-month calendar
                    r.DrawTextStr(today.Day.ToString(), new RectangleF(t.X + 10, t.Y + 2, 42, 26), 19.0f, true, theme.TextPrimary);
                    r.DrawTextStr(today.ToString("ddd").ToUpperInvariant(), new RectangleF(t.X + 44, t.Y + 4, 42, 12), 8.2f, true, accentPill);
                    r.DrawTextStr(today.ToString("MMM yyyy").ToUpperInvariant(), new RectangleF(t.X + 44, t.Y + 15, 68, 12), 7.8f, false, theme.TextMuted);

                    float fullW = 34.0f + TranslatedExtra(r, state, "Full", 7.6f, true);
                    var fullBtn = new RectangleF(t.Right - fullW - 8.0f, t.Y + 5, fullW, 16);
                    r.FillRoundedRect(fullBtn, 6.0f, Color.FromArgb(28, theme.TextPrimary.R, theme.TextPrimary.G, theme.TextPrimary.B));
                    r.DrawTextStr("Full", fullBtn, 7.6f, true, theme.TextMuted, hAlign: StringAlignment.Center);
                    r.AddHitRegion("w-cal-full", fullBtn, () =>
                    {
                        _calendarMonthOffset = 0;
                        state.SelectPinnedWidget("calendar");
                    });

                    string[] shortDows = { "S", "M", "T", "W", "T", "F", "S" };
                    int todayDow = (int)today.DayOfWeek;
                    DateTime sunday = today.AddDays(-todayDow);
                    float cColW = (t.Width - 14.0f) / 7.0f;
                    for (int d = 0; d < 7; ++d)
                    {
                        DateTime cellDate = sunday.AddDays(d);
                        float dx = t.X + 7.0f + d * cColW;
                        bool isToday = cellDate.Date == today;
                        var dayBox = new RectangleF(dx + 1, t.Y + 31, cColW - 2, 30);
                        if (isToday)
                        {
                            r.FillRoundedRect(dayBox, 8.0f, accentPill);
                        }
                        Color fg = isToday ? ThemeSpec.AdaptiveInkForBackground(accentPill) : theme.TextMuted;
                        r.DrawTextStr(shortDows[d], new RectangleF(dx, t.Y + 32, cColW, 13), 7.6f, isToday, fg, hAlign: StringAlignment.Center);
                        r.DrawTextStr(cellDate.Day.ToString(), new RectangleF(dx, t.Y + 45, cColW, 14), 8.5f, isToday,
                            isToday ? fg : theme.TextPrimary, mono: true, hAlign: StringAlignment.Center);
                    }
                    break;
                }

                case "focus":
                {
                    // Live interactive Focus timer: circular ring + ticking countdown + editable topic + Play/Pause/Reset/-/+
                    int totalSec = Math.Max(60, state.FocusTimerTotalMin * 60);
                    int remSec = Math.Clamp(state.FocusTimerRemainingSec, 0, totalSec);
                    float frac = Math.Clamp(remSec / (float)totalSec, 0.0f, 1.0f);

                    float ringD = Math.Min(50.0f, t.Height - 16.0f);
                    var ring = new RectangleF(t.X + 10, t.Y + (t.Height - ringD) * 0.5f, ringD, ringD);
                    using (var trackPen = new Pen(Color.FromArgb(48, theme.TextPrimary.R, theme.TextPrimary.G, theme.TextPrimary.B), 2.8f))
                        r.G.DrawEllipse(trackPen, ring);
                    if (frac > 0.005f)
                    {
                        using var progPen = new Pen(theme.Accent, 2.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                        r.G.DrawArc(progPen, ring, -90.0f, 360.0f * frac);
                    }
                    r.DrawTextStr(FormatTimeSec(remSec), ring, 9.6f, true, theme.TextPrimary, mono: true, hAlign: StringAlignment.Center);

                    float tx = ring.Right + 10.0f;
                    string topic = string.IsNullOrWhiteSpace(state.FocusTimerLabel) || state.FocusTimerLabel == "focus"
                        ? "Focus timer" : state.FocusTimerLabel;
                    var topicRect = new RectangleF(tx, t.Y + 6, t.Right - tx - 8, 17);
                    r.DrawTextStr(topic, topicRect, 10.8f, true, theme.TextPrimary);
                    r.AddHitRegion("w-focus-topic", topicRect, () =>
                    {
                        string next = TextPromptForm.Ask(state, "Focus topic", "Label for your focus session:", topic == "Focus timer" ? "" : topic);
                        if (next != null) state.FocusTimerLabel = string.IsNullOrWhiteSpace(next) ? "Focus timer" : next.Trim();
                    });
                    r.DrawTextStr(state.FocusTimerTotalMin + " + " + state.FocusTimerBreakMin + " " + Localization.T("min"),
                        new RectangleF(tx, t.Y + 23, t.Right - tx - 8, 14), 9.0f, false, theme.TextMuted);

                    float btnY = t.Bottom - 16.0f;
                    var playRect = new RectangleF(tx, btnY - 10, 20, 20);
                    r.FillCircle(tx + 10, btnY, 10.0f, theme.TextPrimary);
                    r.DrawLucideIcon(state.FocusTimerRunning ? "pause" : "play", tx + 10.5f, btnY, 8.2f,
                        ThemeSpec.AdaptiveInkForBackground(theme.TextPrimary), 1.5f);
                    r.AddHitRegion("w-focus-play", playRect, () =>
                    {
                        state.FocusTimerRunning = !state.FocusTimerRunning;
                        if (state.FocusTimerRunning && state.FocusTimerRemainingSec <= 0)
                            state.FocusTimerRemainingSec = state.FocusTimerTotalMin * 60;
                    });

                    var resetRect = new RectangleF(tx + 24, btnY - 9, 20, 18);
                    r.FillRoundedRect(resetRect, 6.0f, Color.FromArgb(28, 255, 255, 255));
                    r.DrawTextStr("\u21BA", resetRect, 10.5f, true, theme.TextPrimary, hAlign: StringAlignment.Center);
                    r.AddHitRegion("w-focus-reset", resetRect, () =>
                    {
                        state.FocusTimerRunning = false;
                        state.FocusTimerRemainingSec = state.FocusTimerTotalMin * 60;
                    });

                    var minusRect = new RectangleF(tx + 48, btnY - 9, 22, 18);
                    r.FillRoundedRect(minusRect, 6.0f, Color.FromArgb(32, 255, 255, 255));
                    r.DrawTextStr("\u2212", minusRect, 10.5f, true, theme.TextPrimary, hAlign: StringAlignment.Center);
                    r.AddHitRegion("w-focus-minus", minusRect, () =>
                    {
                        state.FocusTimerTotalMin = Math.Max(5, state.FocusTimerTotalMin - 5);
                        if (!state.FocusTimerRunning) state.FocusTimerRemainingSec = state.FocusTimerTotalMin * 60;
                    });

                    var plusRect = new RectangleF(tx + 74, btnY - 9, 22, 18);
                    r.FillRoundedRect(plusRect, 6.0f, Color.FromArgb(32, 255, 255, 255));
                    r.DrawTextStr("+", plusRect, 10.5f, true, theme.TextPrimary, hAlign: StringAlignment.Center);
                    r.AddHitRegion("w-focus-plus", plusRect, () =>
                    {
                        state.FocusTimerTotalMin = Math.Min(90, state.FocusTimerTotalMin + 5);
                        if (!state.FocusTimerRunning) state.FocusTimerRemainingSec = state.FocusTimerTotalMin * 60;
                    });
                    break;
                }

                case "weather":
                {
                    // Exact match to OpenPixel glass Weather widget: clean Liquid Glass, huge temp + outline cloud, thin divider, Cloudy + H/L
                    r.DrawTextStr($"{s.WeatherTempC}\u00B0", new RectangleF(t.X + 12, t.Y + 4, 78, 34), 24.0f, true, theme.TextPrimary);
                    r.DrawLucideIcon("cloud", t.Right - 24, t.Y + 21, 19.0f, theme.TextPrimary, 1.6f);
                    r.DrawLine(t.X + 12, t.Bottom - 23, t.Right - 12, t.Bottom - 23, Color.FromArgb(32, theme.TextPrimary.R, theme.TextPrimary.G, theme.TextPrimary.B), 1.0f);
                    r.DrawTextStr("Cloudy", new RectangleF(t.X + 12, t.Bottom - 20, t.Width - 94, 17), 9.8f, false, theme.TextMuted);
                    r.DrawTextStr($"H {s.WeatherHighC}\u00B0 L {s.WeatherLowC}\u00B0", new RectangleF(t.Right - 84, t.Bottom - 20, 72, 17), 9.6f, false, theme.TextMuted, hAlign: StringAlignment.Far);
                    break;
                }

                case "stats":
                {
                    // Sleek modern CPU / GPU / RAM telemetry widget (circular rings when full-size, crisp capsule bars in 2x2)
                    float cpu = Math.Clamp(state.Telemetry.CpuPercent, 0, 100);
                    float gpu = Math.Clamp(state.Telemetry.GpuPercent, 0, 100);
                    float ram = Math.Clamp(state.Telemetry.RamPercent, 0, 100);
                    Color cpuCol = Color.FromArgb(255, 56, 189, 248);   // Crisp Sky Blue
                    Color gpuCol = Color.FromArgb(255, 168, 85, 247);   // Crisp Violet
                    Color ramCol = ram >= 82 ? Color.FromArgb(255, 248, 113, 113) : Color.FromArgb(255, 52, 211, 153); // Emerald / Coral

                    string downStr = state.Telemetry.NetDownKbps >= 1024.0f
                        ? $"{state.Telemetry.NetDownKbps / 1024.0f:0.0} MB/s"
                        : (state.Telemetry.NetDownKbps >= 1.0f ? $"{(int)MathF.Round(state.Telemetry.NetDownKbps)} KB/s" : $"{(int)MathF.Round(state.Telemetry.NetDownKbps * 1024)} B/s");
                    string upStr = state.Telemetry.NetUpKbps >= 1024.0f
                        ? $"{state.Telemetry.NetUpKbps / 1024.0f:0.0} MB/s"
                        : (state.Telemetry.NetUpKbps >= 1.0f ? $"{(int)MathF.Round(state.Telemetry.NetUpKbps)} KB/s" : $"{(int)MathF.Round(state.Telemetry.NetUpKbps * 1024)} B/s");

                    if (t.Height >= 115.0f)
                    {
                        var memSnap = MemoryOptimizerService.GetSnapshot(refreshTopApps: false);
                        (string Label, float Pct, string Sub, Color Col)[] rings =
                        {
                            ("CPU", cpu, state.Telemetry.CpuTempC > 0 ? $"{(int)MathF.Round(state.Telemetry.CpuTempC)}\u00B0C" : "Processor", cpuCol),
                            ("GPU", gpu, state.Telemetry.GpuTempC > 0 ? $"{(int)MathF.Round(state.Telemetry.GpuTempC)}\u00B0C" : "Graphics", gpuCol),
                            ("RAM", ram, memSnap.TotalBytes > 0 ? $"{MemoryOptimizerService.FormatBytes(memSnap.UsedBytes)}" : "Memory", ramCol)
                        };

                        float colW = (t.Width - 24.0f) / 3.0f;
                        float ringD = Math.Min(68.0f, colW - 16.0f);
                        float ringY = t.Y + 12.0f;
                        for (int ri = 0; ri < 3; ++ri)
                        {
                            float cx = t.X + 12.0f + ri * colW + colW * 0.5f;
                            var rr = new RectangleF(cx - ringD * 0.5f, ringY, ringD, ringD);
                            using (var bgP = new Pen(Color.FromArgb(30, theme.TextPrimary.R, theme.TextPrimary.G, theme.TextPrimary.B), 6.0f))
                                r.G.DrawArc(bgP, rr, 0, 360);
                            using (var fgP = new Pen(rings[ri].Col, 6.0f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                                r.G.DrawArc(fgP, rr, -90.0f, Math.Max(6.0f, rings[ri].Pct * 3.6f));
                            r.DrawTextStr($"{(int)MathF.Round(rings[ri].Pct)}%", new RectangleF(rr.X, rr.Y + ringD * 0.28f, ringD, 20), 12.5f, true, theme.TextPrimary, hAlign: StringAlignment.Center);
                            r.DrawTextStr(rings[ri].Label, new RectangleF(rr.X, rr.Y + ringD * 0.56f, ringD, 14), 7.8f, true, rings[ri].Col, hAlign: StringAlignment.Center);
                            r.DrawTextStr(rings[ri].Sub, new RectangleF(cx - colW * 0.5f, rr.Bottom + 6.0f, colW, 15), 8.2f, false, theme.TextMuted, hAlign: StringAlignment.Center);
                        }

                        var netBar = new RectangleF(t.X + 12, t.Bottom - 26, t.Width - 24, 20);
                        r.FillRoundedRect(netBar, 7.0f, Color.FromArgb(22, theme.TextPrimary.R, theme.TextPrimary.G, theme.TextPrimary.B));
                        r.DrawTextStr($"\u2193 {downStr}", new RectangleF(netBar.X + 10, netBar.Y, netBar.Width * 0.5f - 10, netBar.Height), 8.4f, true, theme.TextPrimary, mono: true);
                        r.DrawTextStr($"\u2191 {upStr}", new RectangleF(netBar.X + netBar.Width * 0.5f, netBar.Y, netBar.Width * 0.5f - 10, netBar.Height), 8.4f, true, theme.TextMuted, mono: true, hAlign: StringAlignment.Far);
                        break;
                    }

                    // Compact 2x2 tile: clean capsule progress bars (CPU / GPU / RAM) + network footer
                    (string Name, float Pct, string Extra, Color Col)[] rows =
                    {
                        ("CPU", cpu, state.Telemetry.CpuTempC > 0 ? $" {(int)MathF.Round(state.Telemetry.CpuTempC)}\u00B0" : "", cpuCol),
                        ("GPU", gpu, state.Telemetry.GpuTempC > 0 ? $" {(int)MathF.Round(state.Telemetry.GpuTempC)}\u00B0" : "", gpuCol),
                        ("RAM", ram, "", ramCol)
                    };
                    float ry = t.Y + 7.0f;
                    float barX = t.X + 42.0f;
                    float valW = 50.0f;
                    float barW = Math.Max(36.0f, t.Width - 42.0f - valW - 14.0f);
                    for (int ri = 0; ri < 3; ++ri)
                    {
                        r.DrawTextStr(rows[ri].Name, new RectangleF(t.X + 10, ry, 30, 14), 8.0f, true, rows[ri].Col);
                        var track = new RectangleF(barX, ry + 4.5f, barW, 5.0f);
                        r.FillRoundedRect(track, 2.5f, Color.FromArgb(30, theme.TextPrimary.R, theme.TextPrimary.G, theme.TextPrimary.B));
                        float fillW = Math.Max(4.0f, barW * (rows[ri].Pct / 100.0f));
                        r.FillRoundedRect(new RectangleF(track.X, track.Y, fillW, 5.0f), 2.5f, rows[ri].Col);
                        r.DrawTextStr($"{(int)MathF.Round(rows[ri].Pct)}%{rows[ri].Extra}", new RectangleF(t.Right - valW - 8, ry, valW, 14), 8.0f, true, theme.TextPrimary, mono: true, hAlign: StringAlignment.Far);
                        ry += 14.5f;
                    }
                    r.DrawLine(t.X + 10, t.Bottom - 19, t.Right - 10, t.Bottom - 19, Color.FromArgb(24, theme.TextPrimary.R, theme.TextPrimary.G, theme.TextPrimary.B), 1.0f);
                    r.DrawTextStr($"\u2193 {downStr}", new RectangleF(t.X + 10, t.Bottom - 16, (t.Width - 24) * 0.5f, 14), 7.8f, false, theme.TextMuted, mono: true);
                    r.DrawTextStr($"\u2191 {upStr}", new RectangleF(t.X + 12 + (t.Width - 24) * 0.5f, t.Bottom - 16, (t.Width - 24) * 0.5f, 14), 7.8f, false, theme.TextMuted, mono: true, hAlign: StringAlignment.Far);
                    break;
                }

                case "clock":
                {
                    // Exact match to OpenPixel glass Clock widget: "2:54 PM | SAT" over "🌐 London   10:54 PM +8h"
                    DateTime dt = DateTime.Now;
                    Color roseAccent = Color.FromArgb(255, 232, 120, 152);
                    string time = s.Use24HourClock ? dt.ToString("HH:mm") : dt.ToString("h:mm");
                    r.DrawTextStr(time, new RectangleF(t.X + 10, t.Y + 4, 84, 28), 21.0f, true, theme.TextPrimary);
                    if (!s.Use24HourClock)
                        r.DrawTextStr(dt.ToString("tt").ToUpperInvariant(), new RectangleF(t.X + 78, t.Y + 13, 30, 14), 9.0f, false, theme.TextMuted);
                    r.DrawTextStr(dt.ToString("ddd").ToUpperInvariant(), new RectangleF(t.Right - 42, t.Y + 8, 32, 14), 9.6f, true, roseAccent, hAlign: StringAlignment.Far);
                    r.DrawLucideIcon("globe", t.X + 16, t.Bottom - 14, 11.5f, theme.TextMuted);
                    string worldCity = string.IsNullOrWhiteSpace(s.WorldClockCity) ? "London" : s.WorldClockCity;
                    DateTime worldDt = DateTime.UtcNow.AddHours(s.WorldClockOffsetHours);
                    string worldTime = s.Use24HourClock ? worldDt.ToString("HH:mm") : worldDt.ToString("h:mm tt");
                    int diffH = (int)Math.Round((worldDt - dt).TotalHours);
                    string offsetStr = diffH >= 0 ? $"+{diffH}h" : $"{diffH}h";
                    r.DrawTextStr(worldCity, new RectangleF(t.X + 26, t.Bottom - 22, 62, 16), 9.8f, false, theme.TextPrimary);
                    r.DrawTextStr($"{worldTime} {offsetStr}", new RectangleF(t.Right - 96, t.Bottom - 22, 86, 16), 9.2f, false, theme.TextMuted, hAlign: StringAlignment.Far);
                    break;
                }

                case "stocks":
                {
                    StockQuotes.Refresh(state.Settings.StockSymbols, state);
                    r.DrawTextStr("STOCKS", new RectangleF(t.X + 12, t.Y + 6, t.Width - 24, 12), 8.0f, true, theme.TextMuted, mono: true);
                    string sym = (state.Settings.StockSymbols != null && state.Settings.StockSymbols.Count > 0)
                        ? (state.Settings.StockSymbols[0] ?? "").Trim().ToUpperInvariant() : "";
                    if (sym.Length == 0)
                    {
                        r.DrawTextStr("Add a symbol in Settings", new RectangleF(t.X + 12, t.Y + 24, t.Width - 24, 18), 9.6f, false, theme.TextMuted);
                        break;
                    }
                    StockQuotes.TryGet(sym, out StockQuote sq);
                    string sPrice = StockQuotes.FormatPrice(sq);
                    string sChange = StockQuotes.FormatChange(sq);
                    Color sChCol = sq != null && sq.Valid && sq.ChangePercent < 0
                        ? Color.FromArgb(255, 255, 105, 97) : Color.FromArgb(255, 120, 220, 150);
                    r.DrawTextStr(sym, new RectangleF(t.X + 12, t.Y + 18, 74, 16), 9.6f, true, theme.TextMuted, mono: true);
                    r.DrawTextStr(sPrice, new RectangleF(t.X + 12, t.Y + 33, t.Width - 24, 18), 12.0f, true, theme.TextPrimary, mono: true);
                    if (sChange.Length > 0)
                        r.DrawTextStr(sChange, new RectangleF(t.X + 12, t.Y + 33, 78, 18), 8.6f, false, sChCol, mono: true, hAlign: StringAlignment.Far);

                    // Small trend line of today's prices, drawn from the real quote points.
                    if (sq != null && sq.Valid && sq.Spark != null && sq.Spark.Count >= 2)
                    {
                        double lo = double.MaxValue, hi = double.MinValue;
                        foreach (double v in sq.Spark) { if (v < lo) lo = v; if (v > hi) hi = v; }
                        double span = Math.Max(0.0001, hi - lo);
                        float lx = t.Right - 44.0f, lw = 34.0f;
                        float ly = t.Y + 20.0f, lh = 16.0f;
                        float px = 0, py = 0;
                        for (int i = 0; i < sq.Spark.Count; ++i)
                        {
                            float nx = lx + lw * i / Math.Max(1, sq.Spark.Count - 1);
                            float ny = ly + lh - (float)((sq.Spark[i] - lo) / span) * lh;
                            if (i > 0) r.DrawLine(px, py, nx, ny, sChCol, 1.2f);
                            px = nx; py = ny;
                        }
                    }
                    break;
                }

                case "todo":
                {
                    int pending = 0;
                    foreach (var td in state.TodoList) if (!td.Done) pending++;
                    r.DrawTextStr("To do", new RectangleF(t.X + 12, t.Y + 6, 48, 17), 11.4f, true, theme.TextPrimary);
                    if (pending > 0)
                        r.DrawTextStr(pending.ToString(), new RectangleF(t.X + 56, t.Y + 7, 24, 16), 10.6f, false, theme.TextMuted);
                    float plusCx = t.Right - 18, plusCy = t.Y + 15;
                    r.FillCircle(plusCx, plusCy, 10.0f, Color.FromArgb(30, 255, 255, 255));
                    r.DrawLucideIcon("plus", plusCx, plusCy, 10.5f, theme.TextPrimary);
                    r.AddHitRegion("w-todo-add", new RectangleF(plusCx - 12, plusCy - 12, 24, 24), () =>
                    {
                        string task = TextPromptForm.Ask(state, "New task", "Add a to-do item:", "");
                        if (!string.IsNullOrWhiteSpace(task))
                        {
                            state.TodoList.Add(new TodoItem { Text = task.Trim(), Done = false });
                            ConfigManager.FlushPersistentCollectionsIfChanged(state);
                        }
                    });

                    int rowCount = Math.Min(2, state.TodoList.Count);
                    if (rowCount == 0)
                        r.DrawTextStr("Nothing to do. + adds one.", new RectangleF(t.X + 12, t.Y + 28, t.Width - 24, 18), 9.6f, false, theme.TextFaint);
                    for (int i = 0; i < rowCount; ++i)
                    {
                        TodoItem todo = state.TodoList[i];
                        float ty = t.Y + 26 + i * 17;
                        if (todo.Done)
                        {
                            r.FillCircle(t.X + 18, ty + 6, 5.2f, theme.Accent);
                            r.DrawLucideIcon("check", t.X + 18, ty + 6, 7.5f, ThemeSpec.AdaptiveInkForBackground(theme.Accent), 1.8f);
                        }
                        else
                        {
                            r.DrawCircle(t.X + 18, ty + 6, 5.0f, Color.FromArgb(128, theme.TextPrimary.R, theme.TextPrimary.G, theme.TextPrimary.B), 1.2f);
                        }
                        r.DrawTextStr(todo.Text, new RectangleF(t.X + 28, ty - 2, t.Width - 36, 16), 10.0f, false, theme.TextPrimary);
                        int capT = i;
                        r.AddHitRegion($"w-todo-{i}", new RectangleF(t.X + 10, ty - 3, t.Width - 20, 18), () => state.TodoList[capT].Done = !state.TodoList[capT].Done);
                    }
                    break;
                }

                case "photos":
                {
                    r.DrawLucideIcon("image", t.X + 26, t.Y + t.Height * 0.5f, 18.0f, theme.TextMuted);
                    r.DrawTextStr("Photos", new RectangleF(t.X + 44, t.Y + 14, t.Width - 52, 18), 11.0f, true, theme.TextPrimary);
                    r.DrawTextStr("Local gallery", new RectangleF(t.X + 44, t.Y + 32, t.Width - 52, 16), 9.0f, false, theme.TextMuted);
                    break;
                }

                case "friends":
                {
                    OnlineFriendsService.RefreshIfStale(state);
                    int cnt = state.OnlineFriends.Friends.Count;
                    r.FillCircle(t.X + 18, t.Y + 20, 4.5f, cnt > 0 ? Color.FromArgb(255, 48, 209, 88) : theme.TextMuted);
                    r.DrawTextStr($"Friends · {cnt}", new RectangleF(t.X + 28, t.Y + 11, t.Width - 36, 18), 10.6f, true, theme.TextPrimary);
                    if (cnt > 0)
                    {
                        var f0 = state.OnlineFriends.Friends[0];
                        string line = string.IsNullOrWhiteSpace(f0.Activity) ? $"{f0.Name} · {f0.Platform}" : $"{f0.Name} · {f0.Activity}";
                        r.DrawTextStr(line, new RectangleF(t.X + 14, t.Y + 33, t.Width - 24, 16), 9.0f, false, theme.TextMuted);
                    }
                    else
                    {
                        string why = string.IsNullOrWhiteSpace(state.OnlineFriends.StatusNote)
                            ? "Discord · Xbox · Steam" : state.OnlineFriends.StatusNote;
                        r.DrawTextStr(why, new RectangleF(t.X + 14, t.Y + 33, t.Width - 24, 16), 9.0f, false, theme.TextMuted);
                    }
                    break;
                }

                case "batteries":
                {
                    // A desktop PC has no battery, so this tile must not invent one.
                    if (!WindowsSystemHooks.HasBattery)
                    {
                        r.DrawLucideIcon("battery", t.X + 21, t.Y + 34, 16.0f, theme.TextMuted);
                        r.DrawTextStr("No battery on this PC",
                            new RectangleF(t.X + 36, t.Y + 21, t.Width - 48, 18), 9.8f, false, theme.TextMuted);
                        r.DrawTextStr("Battery needs a laptop.",
                            new RectangleF(t.X + 36, t.Y + 38, t.Width - 48, 16), 8.4f, false, theme.TextFaint);
                        break;
                    }
                    r.DrawLucideIcon("battery", t.X + 21, t.Y + 34, 16.0f, theme.TextMuted);
                    r.DrawTextStr("This PC", new RectangleF(t.X + 33, t.Y + 25, 54, 18), 11.5f, false, theme.TextPrimary);
                    int pct = Math.Clamp(state.Telemetry.BatteryPercent, 0, 100);
                    var track = new RectangleF(t.X + 86, t.Y + 31.5f, 38, 5);
                    r.FillRoundedRect(track, 2.5f, Color.FromArgb(36, 255, 255, 255));
                    if (pct > 0)
                        r.FillRoundedRect(new RectangleF(track.X, track.Y, Math.Max(4.0f, track.Width * pct / 100.0f), 5.0f), 2.5f, Color.FromArgb(255, 42, 209, 91));
                    r.DrawTextStr($"{pct}%", new RectangleF(t.Right - 52, t.Y + 25, 44, 18), 11.0f, false, Color.FromArgb(255, 42, 209, 91), mono: true, hAlign: StringAlignment.Far);
                    break;
                }

                case "netspeed":
                {
                    r.DrawTextStr("NETWORK", new RectangleF(t.X + 12, t.Y + 7, t.Width - 24, 13), 8.0f, true, theme.TextMuted);
                    r.DrawTextStr("\u2193 " + FormatRateText(state.Telemetry.NetDownKbps),
                        new RectangleF(t.X + 12, t.Y + 23, t.Width - 24, 20), 12.4f, true, theme.TextPrimary, mono: true);
                    r.DrawTextStr("\u2191 " + FormatRateText(state.Telemetry.NetUpKbps),
                        new RectangleF(t.X + 12, t.Y + 43, t.Width - 24, 17), 10.4f, true, theme.TextMuted, mono: true);
                    break;
                }

                case "countdown":
                {
                    DateTime now = DateTime.Now;
                    string label = "Next weekend";
                    DateTime target = now.Date.AddDays(((int)DayOfWeek.Saturday - (int)now.DayOfWeek + 7) % 7);
                    if (target <= now) target = target.AddDays(7);
                    long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    ReminderItem nextRem = null;
                    foreach (var rem in state.Reminders)
                    {
                        if (!rem.Completed && rem.DueTimestampMs > nowUnix &&
                            (nextRem == null || rem.DueTimestampMs < nextRem.DueTimestampMs))
                            nextRem = rem;
                    }
                    if (nextRem != null)
                    {
                        label = string.IsNullOrWhiteSpace(nextRem.Title) ? "Reminder" : nextRem.Title;
                        target = DateTimeOffset.FromUnixTimeMilliseconds(nextRem.DueTimestampMs).LocalDateTime;
                    }
                    TimeSpan left = target > now ? (target - now) : TimeSpan.Zero;
                    r.DrawTextStr("COUNTDOWN", new RectangleF(t.X + 12, t.Y + 7, t.Width - 24, 13), 8.0f, true, theme.Accent);
                    r.DrawTextStr(left.Days > 0 ? $"{left.Days}d {left.Hours:D2}h {left.Minutes:D2}m" : $"{left.Hours:D2}h {left.Minutes:D2}m {left.Seconds:D2}s",
                        new RectangleF(t.X + 12, t.Y + 23, t.Width - 24, 24), 15.0f, true, theme.TextPrimary, mono: true);
                    r.DrawTextStr(label, new RectangleF(t.X + 12, t.Y + 47, t.Width - 24, 16), 8.6f, false, theme.TextMuted);
                    break;
                }

                case "analogclock":
                {
                    DateTime now = DateTime.Now;
                    float cx = t.X + t.Width * 0.5f;
                    float cy = t.Y + t.Height * 0.5f;
                    float rad = Math.Min(t.Width, t.Height) * 0.42f;
                    r.DrawCircle(cx, cy, rad, Color.FromArgb(80, theme.TextPrimary.R, theme.TextPrimary.G, theme.TextPrimary.B), 1.2f);
                    for (int i = 0; i < 12; ++i)
                    {
                        double a = i * Math.PI / 6.0 - Math.PI / 2.0;
                        float inner = i % 3 == 0 ? rad * 0.80f : rad * 0.88f;
                        r.DrawLine(cx + (float)Math.Cos(a) * inner, cy + (float)Math.Sin(a) * inner,
                                   cx + (float)Math.Cos(a) * rad * 0.95f, cy + (float)Math.Sin(a) * rad * 0.95f,
                                   i % 3 == 0 ? theme.TextPrimary : theme.TextMuted, i % 3 == 0 ? 1.8f : 0.9f);
                    }
                    double hourA = ((now.Hour % 12) + now.Minute / 60.0) * Math.PI / 6.0 - Math.PI / 2.0;
                    double minA = (now.Minute + now.Second / 60.0) * Math.PI / 30.0 - Math.PI / 2.0;
                    double secA = (now.Second + now.Millisecond / 1000.0) * Math.PI / 30.0 - Math.PI / 2.0;
                    r.DrawLine(cx, cy, cx + (float)Math.Cos(hourA) * rad * 0.50f, cy + (float)Math.Sin(hourA) * rad * 0.50f, theme.TextPrimary, 3.4f);
                    r.DrawLine(cx, cy, cx + (float)Math.Cos(minA) * rad * 0.72f, cy + (float)Math.Sin(minA) * rad * 0.72f, theme.TextPrimary, 2.2f);
                    r.DrawLine(cx, cy, cx + (float)Math.Cos(secA) * rad * 0.82f, cy + (float)Math.Sin(secA) * rad * 0.82f,
                        Color.FromArgb(255, 255, 69, 58), 1.2f);
                    r.FillCircle(cx, cy, 2.6f, Color.FromArgb(255, 255, 69, 58));
                    break;
                }

                case "flipclock":
                {
                    DateTime now = DateTime.Now;
                    string clockText = state.Settings.Use24HourClock ? now.ToString("HH:mm") : now.ToString("h:mm tt");
                    r.DrawTextStr(clockText, new RectangleF(t.X + 12, t.Y + 16, t.Width - 24, 32), 24.0f, true, theme.TextPrimary, mono: true);
                    r.DrawTextStr(now.ToString("ddd, d MMM").ToUpperInvariant(),
                        new RectangleF(t.X + 12, t.Y + 47, t.Width - 24, 16), 8.6f, true, theme.TextMuted);
                    break;
                }

                case "nowplaying":
                {
                    string title = string.IsNullOrWhiteSpace(state.Media.Title) ? "Nothing playing" : state.Media.Title;
                    string artist = string.IsNullOrWhiteSpace(state.Media.Artist) ? "Open a player to start" : state.Media.Artist;
                    r.DrawLucideIcon(state.Media.IsPlaying ? "pause" : "play", t.X + 20, t.Y + 20, 12.0f, theme.Accent);
                    r.DrawTextStr(title, new RectangleF(t.X + 36, t.Y + 12, t.Width - 48, 19), 10.6f, true, theme.TextPrimary);
                    r.DrawTextStr(artist, new RectangleF(t.X + 36, t.Y + 31, t.Width - 48, 17), 8.8f, false, theme.TextMuted);
                    if (state.Media.HasSession && state.Media.DurationSec > 1.0)
                    {
                        float prog = Math.Clamp((float)(state.Media.PositionSec / state.Media.DurationSec), 0f, 1f);
                        var bar = new RectangleF(t.X + 12, t.Bottom - 12, t.Width - 24, 3);
                        r.FillRoundedRect(bar, 1.5f, Color.FromArgb(34, 255, 255, 255));
                        r.FillRoundedRect(new RectangleF(bar.X, bar.Y, Math.Max(2.0f, bar.Width * prog), bar.Height), 1.5f, theme.Accent);
                    }
                    break;
                }

                case "quote":
                {
                    string q = DesktopWidgetForm.CuratedQuotes[DateTime.Now.DayOfYear % DesktopWidgetForm.CuratedQuotes.Length];
                    r.DrawTextStr("\u201C", new RectangleF(t.X + 10, t.Y + 2, 20, 24), 20.0f, true, theme.Accent);
                    r.DrawTextStr(q, new RectangleF(t.X + 12, t.Y + 20, t.Width - 24, t.Height - 30),
                        10.2f, true, theme.TextPrimary, vAlign: StringAlignment.Center, noWrap: false);
                    break;
                }

                default:
                {
                    // Never fall back to a battery tile: a widget without its own content
                    // must not pretend to be a different widget.
                    r.DrawTextStr("Widget", new RectangleF(t.X + 12, t.Y + t.Height * 0.5f - 10, t.Width - 24, 20),
                        10.4f, true, theme.TextMuted, hAlign: StringAlignment.Center);
                    break;
                }
            }
        }

        // Same wording as the desktop Network widget, so the two never disagree.
        internal static string FormatRateText(float kbps)
        {
            if (kbps >= 1024.0f) return $"{kbps / 1024.0f:0.0} MB/s";
            if (kbps <= 0.01f) return "0 KB/s";
            return $"{kbps:0} KB/s";
        }

        private static readonly float[] SparkBuf = new float[20];

        private static void DrawStatSparkRow(
            LiquidGlassRenderer r, string label, string series, string pctText, string tempText,
            float x, float y, float w, float norm01, Color lineCol, bool fillArea, ThemeSpec theme)
        {
            r.DrawTextStr(label, new RectangleF(x, y, 30, 14), 8.6f, false, theme.TextMuted, mono: true);
            float gx = x + 34.0f;
            float gw = Math.Max(30.0f, w - 100.0f);
            float gy = y + 11.0f;
            float gh = 9.0f;

            int samples = Math.Min(SparkBuf.Length, TelemetryHistory.Count);
            PointF[] pts;
            if (samples >= 2)
            {
                TelemetryHistory.Copy(series, SparkBuf);
                pts = new PointF[samples];
                for (int i = 0; i < samples; ++i)
                {
                    float frac = Math.Clamp(SparkBuf[i] / 100.0f, 0.03f, 1.0f);
                    float px = gx + gw * i / (samples - 1);
                    pts[i] = new PointF(px, gy - frac * gh);
                }
            }
            else
            {
                float peakY = gy - Math.Clamp(norm01, 0.05f, 1.0f) * gh;
                pts = new[] { new PointF(gx, peakY), new PointF(gx + gw, peakY) };
            }

            if (fillArea && pts.Length >= 2)
            {
                var poly = new PointF[pts.Length + 2];
                poly[0] = new PointF(gx, gy + 1);
                Array.Copy(pts, 0, poly, 1, pts.Length);
                poly[^1] = new PointF(gx + gw, gy + 1);
                using var fillBrush = new SolidBrush(Color.FromArgb(54, lineCol.R, lineCol.G, lineCol.B));
                r.G.FillPolygon(fillBrush, poly);
            }
            using (var pen = new Pen(lineCol, 1.45f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                r.G.DrawLines(pen, pts);
            r.FillCircle(pts[^1].X, pts[^1].Y, 2.0f, lineCol);

            r.DrawTextStr(pctText, new RectangleF(x + w - 64, y, 34, 14), 8.8f, true, theme.TextPrimary, mono: true, hAlign: StringAlignment.Far);
            if (!string.IsNullOrEmpty(tempText))
                r.DrawTextStr(tempText, new RectangleF(x + w - 28, y, 28, 14), 8.8f, false, theme.TextMuted, mono: true, hAlign: StringAlignment.Far);
        }
    }
}
