using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace RustPixel.Services
{
    // Fetches and caches real website favicons (YouTube Music, YouTube, Spotify,
    // and any custom URL added by the user) on a background thread with disk caching.
    public static class FaviconCache
    {
        private static readonly HttpClient Http = CreateClient();
        private static readonly ConcurrentDictionary<string, Bitmap?> Mem = new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, byte> InFlight = new(StringComparer.OrdinalIgnoreCase);

        private static HttpClient CreateClient()
        {
            var c = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 RustPixel");
            return c;
        }

        private static string GetCacheDir() => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RustPixel", "favicons");

        private static string NormalizeKey(string url, out string fullUrl, out string host)
        {
            fullUrl = (url ?? "").Trim();
            host = "";
            if (string.IsNullOrEmpty(fullUrl)) return "";
            if (!fullUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !fullUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                fullUrl = "https://" + fullUrl;
            }
            if (Uri.TryCreate(fullUrl, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
            {
                host = uri.Host.ToLowerInvariant();
                return host;
            }
            return "";
        }

        private static string SafeFileName(string host)
            => Regex.Replace(host, @"[^a-z0-9\.-]", "_") + ".png";

        public static Bitmap? TryGetOrFetch(string url)
        {
            string key = NormalizeKey(url, out string fullUrl, out string host);
            if (string.IsNullOrEmpty(key)) return null;

            if (Mem.TryGetValue(key, out Bitmap? cached))
                return cached;

            // Check disk cache synchronously (fast, tiny ~2-5 KB PNG)
            string filePath = Path.Combine(GetCacheDir(), SafeFileName(key));
            if (File.Exists(filePath))
            {
                Bitmap? loaded = LoadDetachedBitmap(filePath);
                if (loaded != null)
                {
                    Mem[key] = loaded;
                    return loaded;
                }
            }

            // Kick off async download once per host
            if (InFlight.TryAdd(key, 1))
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        Bitmap? bmp = await DownloadFaviconAsync(fullUrl, host).ConfigureAwait(false);
                        if (bmp != null)
                        {
                            try
                            {
                                string dir = GetCacheDir();
                                Directory.CreateDirectory(dir);
                                bmp.Save(filePath, ImageFormat.Png);
                            }
                            catch { }
                            Mem[key] = bmp;
                            WindowsSystemHooks.RequestUiWake();
                        }
                        else
                        {
                            Mem[key] = null; // Avoid retrying dead hosts every frame
                        }
                    }
                    catch
                    {
                        Mem[key] = null;
                    }
                    finally
                    {
                        InFlight.TryRemove(key, out _);
                    }
                });
            }
            return null;
        }

        private static async Task<Bitmap?> DownloadFaviconAsync(string fullUrl, string host)
        {
            string[] candidates =
            {
                $"https://www.google.com/s2/favicons?sz=64&domain_url={Uri.EscapeDataString(fullUrl)}",
                $"https://www.google.com/s2/favicons?sz=64&domain={Uri.EscapeDataString(host)}",
                $"https://{host}/favicon.ico"
            };

            foreach (string endpoint in candidates)
            {
                try
                {
                    using var resp = await Http.GetAsync(endpoint).ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode) continue;
                    byte[] data = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    if (data == null || data.Length < 64) continue;
                    Bitmap? parsed = DecodeToNormalized64(data);
                    if (parsed != null) return parsed;
                }
                catch { }
            }
            return null;
        }

        private static Bitmap? LoadDetachedBitmap(string path)
        {
            try
            {
                byte[] bytes = File.ReadAllBytes(path);
                return DecodeToNormalized64(bytes);
            }
            catch { return null; }
        }

        private static Bitmap? DecodeToNormalized64(byte[] bytes)
        {
            try
            {
                using var ms = new MemoryStream(bytes);
                using var raw = Image.FromStream(ms);
                if (raw.Width < 8 || raw.Height < 8) return null;
                var bmp = new Bitmap(48, 48, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(raw, 0, 0, 48, 48);
                }
                return bmp;
            }
            catch
            {
                // Fallback for .ico files
                try
                {
                    using var ms = new MemoryStream(bytes);
                    using var ico = new Icon(ms, 48, 48);
                    return ico.ToBitmap();
                }
                catch { return null; }
            }
        }
    }
}
