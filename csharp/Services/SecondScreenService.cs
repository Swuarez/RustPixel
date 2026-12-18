using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Windows.Forms;
using RustPixel.Core;

namespace RustPixel.Services
{
    /// <summary>
    /// Phone-as-a-second-screen transport. The phone polls JPEG frames of one
    /// monitor over the already-pinned deck HTTPS connection and sends pointer
    /// input back. It is disabled unless the user turns it on in Settings.
    /// </summary>
    public static class SecondScreenService
    {
        private const int MaxWidth = 1280;
        private const int JpegQuality = 60;
        private const long IdleReleaseMs = 15000;
        private static readonly object Gate = new();
        private static Bitmap _source;
        private static Size _sourceSize;
        private static Bitmap _scaled;
        private static long _lastFrameMs;
        private static System.Threading.Timer _idleTimer;
        private static readonly ImageCodecInfo JpegEncoder = FindJpegEncoder();

        public static void ReleaseBuffers()
        {
            lock (Gate)
            {
                _source?.Dispose();
                _source = null;
                _sourceSize = Size.Empty;
                _scaled?.Dispose();
                _scaled = null;
                _lastFrameMs = 0;
            }
        }

        private static void ReleaseIfIdle(object _)
        {
            lock (Gate)
            {
                if (_source == null && _scaled == null) return;
                if (_lastFrameMs != 0 && Environment.TickCount64 - _lastFrameMs < IdleReleaseMs) return;
                _source?.Dispose();
                _source = null;
                _sourceSize = Size.Empty;
                _scaled?.Dispose();
                _scaled = null;
                _lastFrameMs = 0;
            }
        }

        public static string GetInfoJson(bool enabled)
        {
            var monitors = new List<object>();
            try
            {
                Screen[] screens = Screen.AllScreens;
                for (int i = 0; i < screens.Length; ++i)
                {
                    Rectangle b = screens[i].Bounds;
                    monitors.Add(new
                    {
                        index = i,
                        name = screens[i].DeviceName,
                        width = b.Width,
                        height = b.Height,
                        primary = screens[i].Primary
                    });
                }
            }
            catch { }
            return System.Text.Json.JsonSerializer.Serialize(new
            {
                enabled,
                monitors,
                frameWidth = MaxWidth,
                maxFps = 25
            });
        }

        public static byte[] CaptureJpeg(int monitorIndex, int quality)
        {
            lock (Gate)
            {
                try
                {
                    Screen[] screens = Screen.AllScreens;
                    if (screens.Length == 0) return null;
                    Rectangle bounds = screens[Math.Clamp(monitorIndex, 0, screens.Length - 1)].Bounds;
                    if (bounds.Width <= 0 || bounds.Height <= 0) return null;

                    int width = Math.Min(MaxWidth, bounds.Width);
                    int height = Math.Max(1, (int)Math.Round(width * (double)bounds.Height / bounds.Width));

                    if (_source == null || _sourceSize != bounds.Size)
                    {
                        _source?.Dispose();
                        _source = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
                        _sourceSize = bounds.Size;
                    }
                    using (Graphics sg = Graphics.FromImage(_source))
                    {
                        sg.CompositingMode = CompositingMode.SourceCopy;
                        sg.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
                    }

                    if (_scaled == null || _scaled.Width != width || _scaled.Height != height)
                    {
                        _scaled?.Dispose();
                        _scaled = new Bitmap(width, height, PixelFormat.Format24bppRgb);
                    }
                    using (Graphics dg = Graphics.FromImage(_scaled))
                    {
                        dg.CompositingMode = CompositingMode.SourceCopy;
                        dg.InterpolationMode = InterpolationMode.Bilinear;
                        dg.PixelOffsetMode = PixelOffsetMode.HighSpeed;
                        dg.DrawImage(_source, 0, 0, width, height);
                    }

                    using var ms = new MemoryStream(96 * 1024);
                    var pars = new EncoderParameters(1);
                    try
                    {
                        pars.Param[0] = new EncoderParameter(
                            System.Drawing.Imaging.Encoder.Quality,
                            (long)Math.Clamp(quality <= 0 ? JpegQuality : quality, 30, 80));
                        _scaled.Save(ms, JpegEncoder, pars);
                    }
                    finally
                    {
                        pars.Dispose();
                    }

                    _lastFrameMs = Environment.TickCount64;
                    _idleTimer ??= new System.Threading.Timer(ReleaseIfIdle, null, IdleReleaseMs, IdleReleaseMs);
                    return ms.ToArray();
                }
                catch
                {
                    return null;
                }
            }
        }

        private static ImageCodecInfo FindJpegEncoder()
        {
            foreach (ImageCodecInfo codec in ImageCodecInfo.GetImageEncoders())
            {
                if (codec.FormatID == ImageFormat.Jpeg.Guid) return codec;
            }
            return null;
        }

        private static Rectangle MonitorBounds(int monitorIndex)
        {
            Screen[] screens = Screen.AllScreens;
            if (screens.Length == 0) return Rectangle.Empty;
            return screens[Math.Clamp(monitorIndex, 0, screens.Length - 1)].Bounds;
        }

        private static float ParseFloat(string text)
        {
            return float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : 0.0f;
        }

        // UDP fast path: PAD|<token>|screen|move|nx|ny|mon
        //                              screen|down|nx|ny|mon
        //                              screen|up|nx|ny|mon
        //                              screen|tap|nx|ny|mon
        //                              screen|scroll|ticks
        public static void HandleUdpInput(GlobalAppState state, string[] parts)
        {
            if (state == null || parts == null || parts.Length < 4) return;
            bool enabled;
            lock (state.SyncRoot) enabled = state.Settings.SecondScreenEnabled;
            if (!enabled) return;

            string action = parts[3];
            if (string.Equals(action, "scroll", StringComparison.OrdinalIgnoreCase))
            {
                int ticks = parts.Length >= 5 ? (int)ParseFloat(parts[4]) : 0;
                HandleInput("scroll", 0, 0, 0, ticks, "");
                return;
            }
            float nx = parts.Length >= 5 ? ParseFloat(parts[4]) : 0.0f;
            float ny = parts.Length >= 6 ? ParseFloat(parts[5]) : 0.0f;
            int monitor = parts.Length >= 7 ? (int)ParseFloat(parts[6]) : 0;
            HandleInput(action, nx, ny, monitor, 0, "");
        }

        public static bool HandleInput(string type, float nx, float ny, int monitor, int scrollTicks, string text)
        {
            if (string.IsNullOrEmpty(type)) return false;
            try
            {
                if (string.Equals(type, "text", StringComparison.OrdinalIgnoreCase))
                {
                    LocalNetworkServers.SendUnicodeTextInput(text ?? "");
                    return true;
                }
                if (string.Equals(type, "scroll", StringComparison.OrdinalIgnoreCase))
                {
                    int ticks = Math.Clamp(scrollTicks, -30, 30);
                    if (ticks != 0) LocalNetworkServers.InjectScreenScroll(ticks);
                    return true;
                }

                Rectangle bounds = MonitorBounds(monitor);
                if (bounds.Width <= 0 || bounds.Height <= 0) return false;
                float cx = Math.Clamp(nx, 0.0f, 1.0f);
                float cy = Math.Clamp(ny, 0.0f, 1.0f);
                int x = bounds.Left + Math.Clamp((int)Math.Round(cx * (bounds.Width - 1)), 0, bounds.Width - 1);
                int y = bounds.Top + Math.Clamp((int)Math.Round(cy * (bounds.Height - 1)), 0, bounds.Height - 1);
                return LocalNetworkServers.InjectScreenPointer(type, x, y);
            }
            catch { return false; }
        }
    }
}
