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
        /// <summary>
        /// Always returns a high-contrast slider color for the Music tab: the user's Settings accent color
        /// (blue, orange, red, etc.) if chosen and bright enough, otherwise crisp White — never dark album art.
        /// </summary>
        private static Color ResolveMusicSliderColor(GlobalAppState state, ThemeSpec theme)
        {
            if (state.Settings.AccentColorArgb != 0)
            {
                Color c = Color.FromArgb(255, Color.FromArgb(state.Settings.AccentColorArgb));
                float lum = (0.2126f * c.R + 0.7152f * c.G + 0.0722f * c.B) / 255.0f;
                if (lum >= 0.26f) return c;
            }
            return Color.FromArgb(255, 248, 248, 250);
        }

        private static void RenderProgressBar(
            LiquidGlassRenderer r, GlobalAppState state,
            float barLeft, float barY, float barWidth, float progress01, ThemeSpec theme, float timeSec)
        {
            progress01 = Math.Clamp(progress01, 0.0f, 1.0f);
            var barBox = new RectangleF(barLeft, barY - 7.5f, barWidth, 15.0f);
            r.AddHitRegion("music-scrub", new RectangleF(barLeft, barY - 8.0f, barWidth, 16.0f), null,
                normX => state.Media.PositionSec = normX * Math.Max(1.0, state.Media.DurationSec),
                accessibleName: "Seek track", accessibleRole: AccessibleRole.Slider, sliderValue: progress01);

            float head = barLeft + barWidth * progress01;
            float playT = Math.Clamp(state.PlaySpring.Value / 100.0f, 0.0f, 1.0f);
            bool playing = state.Media.IsPlaying;
            bool reduced = state.Settings.ReduceMotion;
            float sec = reduced ? 0.0f : timeSec;
            float hover = EaseHover(state, "music-bar", r.IsHovered(barBox, state.PointerDipX, state.PointerDipY));
            // Never let dark album art hide the slider: always use crisp White or the user's Settings accent color!
            Color strong = ResolveMusicSliderColor(state, theme);
            Color paper = theme.TextPrimary;
            Color white15 = Color.FromArgb(46, 255, 255, 255);

            switch (state.Settings.ProgressBar)
            {
                case OpenPixel.Core.ProgressBarStyle.Simple:
                {
                    float h = 4.0f + 4.0f * hover;
                    r.FillRoundedRect(new RectangleF(barLeft, barY - h * 0.5f, barWidth, h), h * 0.5f, white15);
                    if (progress01 > 0.0f)
                        r.FillRoundedRect(new RectangleF(barLeft, barY - h * 0.5f, Math.Max(h, head - barLeft), h), h * 0.5f, strong);
                    break;
                }
                case OpenPixel.Core.ProgressBarStyle.Pixels:
                {
                    float step = 4.5f, px = 3.0f;
                    int n = (int)MathF.Floor(barWidth / step) + 1, headK = -1, headStack = 1;
                    float hx = r.IsHovered(barBox, state.PointerDipX, state.PointerDipY) ? state.PointerDipX - barLeft : -1.0f;
                    for (int k = 0; k < n; ++k)
                    {
                        float x = barLeft + k * step, cx = x + px * 0.5f;
                        bool lit = cx <= head;
                        float near = hx >= 0.0f ? MathF.Exp(-MathF.Pow((cx - barLeft - hx) / 15.0f, 2.0f)) * hover : 0.0f;
                        int stack = 1 + (int)MathF.Round(near * 2.4f);
                        if (lit && cx + step > head) { headK = k; headStack = stack; continue; }
                        float lvl = lit
                            ? 0.62f + 0.38f * (0.5f + 0.5f * MathF.Sin(sec * 5.0f - k * 0.45f)) * playT + 0.2f * (1.0f - playT)
                            : 0.17f + near * 0.3f;
                        using var pxBrush = new SolidBrush(lit
                            ? Color.FromArgb((int)(Math.Min(1.0f, lvl) * 255 * r.Opacity), strong.R, strong.G, strong.B)
                            : Color.FromArgb((int)(Math.Min(1.0f, lvl) * 255 * r.Opacity), 255, 255, 255));
                        for (int p = 0; p < stack; ++p)
                            r.G.FillRectangle(pxBrush, x, barY + px * 0.5f - px - p * (px + 1.5f), px, px);
                    }
                    if (headK >= 0)
                    {
                        float hx2 = barLeft + headK * step - 0.5f;
                        using var headBrush = new SolidBrush(Color.FromArgb((int)(255 * r.Opacity), paper.R, paper.G, paper.B));
                        for (int q = 0; q < headStack; ++q)
                            r.G.FillRectangle(headBrush, hx2, barY + 2.0f - 4.0f - q * 4.5f, 4.0f, 4.0f);
                    }
                    break;
                }
                case OpenPixel.Core.ProgressBarStyle.Comet:
                {
                    float ch = 3.0f + 3.0f * hover;
                    r.FillRoundedRect(new RectangleF(barLeft, barY - ch * 0.5f, barWidth, ch), ch * 0.5f, Color.FromArgb(31, 255, 255, 255));
                    if (head > barLeft + 1.0f)
                    {
                        using var grad = new LinearGradientBrush(new RectangleF(barLeft, barY - ch * 0.5f, Math.Max(1.0f, head - barLeft), ch),
                            Color.FromArgb(20, strong.R, strong.G, strong.B), strong, 0f);
                        grad.InterpolationColors = new ColorBlend
                        {
                            Colors = new[] { Color.FromArgb(20, strong.R, strong.G, strong.B),
                                             Color.FromArgb(143, strong.R, strong.G, strong.B), strong },
                            Positions = new[] { 0.0f, 0.75f, 1.0f }
                        };
                        using var cometPath = RoundedRectPath(new RectangleF(barLeft, barY - ch * 0.5f, head - barLeft, ch), ch * 0.5f);
                        r.G.FillPath(grad, cometPath);
                    }
                    float beat = reduced ? 0.0f : MathF.Pow(MathF.Max(0.0f, MathF.Sin(sec * MathF.PI * 2.0f)), 10.0f) * playT;
                    using var headBrush = new SolidBrush(paper);
                    r.G.FillEllipse(headBrush, head - (3.4f + 1.6f * hover) * (1.0f + 0.3f * beat),
                        barY - (3.4f + 1.6f * hover) * (1.0f + 0.3f * beat),
                        (3.4f + 1.6f * hover) * (1.0f + 0.3f * beat) * 2.0f,
                        (3.4f + 1.6f * hover) * (1.0f + 0.3f * beat) * 2.0f);
                    break;
                }
                case OpenPixel.Core.ProgressBarStyle.SongShape:
                {
                    float[] bars = SongShapeBars(state.Media.HasSession ? state.Media.Title : "OpenPixel");
                    int cnt = bars.Length;
                    float st = barWidth / cnt, bw = Math.Max(1.6f, st - 1.4f);
                    float reach = r.IsHovered(barBox, state.PointerDipX, state.PointerDipY) ? state.PointerDipX : -1.0f;
                    for (int b = 0; b < cnt; ++b)
                    {
                        float bcx = barLeft + b * st + bw * 0.5f;
                        float bounce = reduced ? 0.0f
                            : Math.Max(0.0f, 1.0f - MathF.Abs(bcx - head) / 9.0f) * 0.4f * MathF.Abs(MathF.Sin(sec * 9.0f + b)) * playT;
                        float bh = Math.Max(2.2f, (bars[b] + bounce) * (12.0f + 4.0f * hover));
                        Color col = bcx <= head ? strong
                            : (bcx <= reach ? Color.FromArgb(112, strong.R, strong.G, strong.B) : Color.FromArgb(56, 255, 255, 255));
                        r.FillRoundedRect(new RectangleF(barLeft + b * st, barY - bh * 0.5f, bw, bh), bw * 0.5f, col);
                    }
                    break;
                }
                case OpenPixel.Core.ProgressBarStyle.Hearts:
                {
                    int n2 = Math.Max(2, (int)MathF.Floor(barWidth / 11.0f));
                    float gap = barWidth / (n2 - 1);
                    int hi = (int)MathF.Round(progress01 * (n2 - 1));
                    for (int j = 0; j < n2; ++j)
                    {
                        float hx = barLeft + j * gap;
                        if (j == hi)
                        {
                            float bt = 1.0f + 0.18f * MathF.Max(0.0f, MathF.Sin(sec * 7.5f)) * playT;
                            r.DrawLucideIcon("heart-filled", hx, barY, (7.5f + 3.0f) * bt, paper);
                            continue;
                        }
                        bool played = j < hi;
                        if (played)
                            r.DrawLucideIcon("heart-filled", hx, barY + MathF.Sin(sec * 4.0f - j * 0.5f) * 1.4f * playT, 7.5f, strong);
                        else
                            r.DrawLucideIcon("heart", hx, barY, 7.5f, white15);
                    }
                    break;
                }
                default:
                {
                    float lw = 2.6f + 1.4f * hover, amp = 2.8f * playT;
                    using var pen = new Pen(strong, lw) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
                    if (head + 7.0f < barLeft + barWidth)
                    {
                        using var tailPen = new Pen(Color.FromArgb(46, paper.R, paper.G, paper.B), lw)
                        { StartCap = LineCap.Round, EndCap = LineCap.Round };
                        r.G.DrawLine(tailPen, head + 7.0f, barY, barLeft + barWidth, barY);
                    }
                    if (head > barLeft + 1.0f)
                    {
                        var pts = new List<PointF>();
                        for (float wx = barLeft; wx <= head; wx += 0.75f)
                        {
                            float tp = Math.Min(1.0f, (head - wx) / 10.0f);
                            float wy = barY + MathF.Sin((wx - barLeft) / 20.0f * MathF.PI * 2.0f - sec * 4.4f) * amp * tp;
                            pts.Add(new PointF(wx, wy));
                        }
                        if (pts.Count > 1) r.G.DrawLines(pen, pts.ToArray());
                    }
                    float hh = 11.0f + 3.0f * hover, hw = 3.4f + hover;
                    r.FillRoundedRect(new RectangleF(head - hw * 0.5f, barY - hh * 0.5f, hw, hh), 2.0f, paper);
                    break;
                }
            }
        }

        // The demo's play/pause glyph morph and its solid skip triangles.
        private static readonly float[][][] PauseGlyph =
        {
            new[] { new[] { 6.0f, 4.5f }, new[] { 10.5f, 4.5f }, new[] { 10.5f, 19.5f }, new[] { 6.0f, 19.5f } },
            new[] { new[] { 13.5f, 4.5f }, new[] { 18.0f, 4.5f }, new[] { 18.0f, 19.5f }, new[] { 13.5f, 19.5f } }
        };
        private static readonly float[][][] PlayGlyph =
        {
            new[] { new[] { 6.5f, 3.8f }, new[] { 13.0f, 7.9f }, new[] { 13.0f, 16.1f }, new[] { 6.5f, 20.2f } },
            new[] { new[] { 13.0f, 7.9f }, new[] { 20.0f, 12.0f }, new[] { 20.0f, 12.0f }, new[] { 13.0f, 16.1f } }
        };

        private static void DrawPlayPauseGlyph(LiquidGlassRenderer r, float cx, float cy, float size, Color color, float morph01)
        {
            float e = morph01 * morph01 * (3.0f - 2.0f * morph01), k = size / 24.0f;
            using var path = new GraphicsPath();
            for (int sh = 0; sh < 2; ++sh)
            {
                for (int i = 0; i < 4; ++i)
                {
                    float px = PauseGlyph[sh][i][0], py = PauseGlyph[sh][i][1];
                    float qx = PlayGlyph[sh][i][0], qy = PlayGlyph[sh][i][1];
                    float x = cx + (px + (qx - px) * e - 12.0f) * k;
                    float y = cy + (py + (qy - py) * e - 12.0f) * k;
                    if (i == 0) { path.StartFigure(); path.AddLine(x, y, x, y); }
                    else path.AddLine(path.GetLastPoint(), new PointF(x, y));
                }
                path.CloseFigure();
            }
            using var brush = new SolidBrush(color);
            using var pen = new Pen(color, 1.2f * k) { LineJoin = LineJoin.Round };
            r.G.FillPath(brush, path);
            r.G.DrawPath(pen, path);
        }

        private static void DrawSolidSkip(LiquidGlassRenderer r, float cx, float cy, float size, Color color, bool back)
        {
            float k = size / 24.0f;
            using var brush = new SolidBrush(color);
            using var pen = new Pen(color, 1.2f * k) { LineJoin = LineJoin.Round };
            float ox = cx - size * 0.5f, oy = cy - size * 0.5f;
            var a = back
                ? new[] { new PointF(11, 12), new PointF(20, 5.5f), new PointF(20, 18.5f) }
                : new[] { new PointF(13, 12), new PointF(4, 5.5f), new PointF(4, 18.5f) };
            var b = back
                ? new[] { new PointF(2.5f, 12), new PointF(11, 5.5f), new PointF(11, 18.5f) }
                : new[] { new PointF(21.5f, 12), new PointF(13, 5.5f), new PointF(13, 18.5f) };
            foreach (var tri in new[] { a, b })
            {
                var pts = new PointF[3];
                for (int i = 0; i < 3; ++i) pts[i] = new PointF(ox + tri[i].X * k, oy + tri[i].Y * k);
                r.G.FillPolygon(brush, pts);
                r.G.DrawPolygon(pen, pts);
            }
        }

        private static GraphicsPath RoundedRectPath(RectangleF rect, float radius)
        {
            var path = new GraphicsPath();
            float d = Math.Max(0.1f, Math.Min(radius, Math.Min(rect.Width, rect.Height) * 0.5f)) * 2.0f;
            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private static float[] SongShapeBars(string seed)
        {
            uint x = 7;
            foreach (char ch in seed) x = (uint)((int)x * 31 + ch);
            Func<float> next = () =>
            {
                x = (uint)((int)x * 1664525 + 1013904223);
                return x / 4294967296.0f;
            };
            var bars = new float[96];
            float v = 0.5f;
            for (int k = 0; k < 96; ++k)
            {
                v = Math.Min(1.0f, Math.Max(0.15f, v + (next() - 0.5f) * 0.45f));
                float env = Math.Min(1.0f, Math.Min((k + 2) / 10.0f, (96 - k) / 8.0f + 0.2f));
                bars[k] = Math.Max(0.14f, v * (0.6f + 0.4f * next()) * env);
            }
            return bars;
        }
    }
}
