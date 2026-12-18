using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Management;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using RustPixel.Core;
using RustPixel.Rendering;
using Windows.ApplicationModel;
using Windows.Devices.Radios;
using Windows.Graphics.Imaging;
using Windows.Media.Control;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace RustPixel.Services
{
    public static partial class WindowsSystemHooks
    {
        // ====================================================================
        // Real WinRT SMTC Media Session + Artwork + Store Icons + LRCLIB Lyrics
        // ====================================================================
        private static void InitializeSmtcAsync(GlobalAppState state)
        {
            if (_smtcInitialized) return;
            _smtcInitialized = true;
            _ = Task.Run(async () =>
            {
                try
                {
                    var mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                    lock (MediaLock) _smtcManager = mgr;
                    if (mgr != null)
                    {
                        mgr.SessionsChanged += (_, _) => _ = RefreshSmtcAsync(state);
                        mgr.CurrentSessionChanged += (_, _) => _ = RefreshSmtcAsync(state);
                        await RefreshSmtcAsync(state).ConfigureAwait(false);
                    }
                }
                catch { }
            });
        }

        public static void PollRealMediaSession(GlobalAppState state)
        {
            // --off=media: measurement switch so --idle-test can measure a quiet
            // desktop even while another app is playing audio.
            if (RustPixel.Dbg.Off("media"))
            {
                SetIdleMediaState(state);
                return;
            }
            if (!_smtcInitialized) InitializeSmtcAsync(state);
            _ = RefreshSmtcAsync(state);
        }

        private static bool IsMusicAppExcluded(GlobalAppState state, string aumid)
        {
            if (string.IsNullOrWhiteSpace(aumid)) return false;
            lock (state.SyncRoot)
            {
                foreach (string ex in state.Settings.ExcludedMusicApps)
                {
                    if (string.IsNullOrWhiteSpace(ex)) continue;
                    string stem = Path.GetFileNameWithoutExtension(ex);
                    if (aumid.Contains(ex, StringComparison.OrdinalIgnoreCase) ||
                        (!string.IsNullOrEmpty(stem) && aumid.Contains(stem, StringComparison.OrdinalIgnoreCase)))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static async Task RefreshSmtcAsync(GlobalAppState state)
        {
            if (RustPixel.Dbg.Off("media"))
            {
                SetIdleMediaState(state);
                return;
            }
            GlobalSystemMediaTransportControlsSessionManager mgr;
            lock (MediaLock) mgr = _smtcManager;
            if (mgr == null)
            {
                try
                {
                    mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                    lock (MediaLock) _smtcManager = mgr;
                }
                catch { return; }
            }
            if (mgr == null) return;

            try
            {
                GlobalSystemMediaTransportControlsSession chosen = null;
                var current = mgr.GetCurrentSession();
                if (current != null && !IsMusicAppExcluded(state, current.SourceAppUserModelId))
                {
                    chosen = current;
                }
                else
                {
                    var sessions = mgr.GetSessions();
                    GlobalSystemMediaTransportControlsSession firstValid = null;
                    foreach (var sess in sessions)
                    {
                        if (sess == null || IsMusicAppExcluded(state, sess.SourceAppUserModelId)) continue;
                        firstValid ??= sess;
                        try
                        {
                            if (sess.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                            {
                                chosen = sess;
                                break;
                            }
                        }
                        catch { }
                    }
                    chosen ??= firstValid;
                }

                lock (MediaLock)
                {
                    _activeSmtcSession = chosen;
                    if (!ReferenceEquals(_subscribedSmtcSession, chosen))
                    {
                        if (_subscribedSmtcSession != null)
                        {
                            try
                            {
                                if (_playbackChangedHandler != null) _subscribedSmtcSession.PlaybackInfoChanged -= _playbackChangedHandler;
                                if (_propsChangedHandler != null) _subscribedSmtcSession.MediaPropertiesChanged -= _propsChangedHandler;
                                if (_timelineChangedHandler != null) _subscribedSmtcSession.TimelinePropertiesChanged -= _timelineChangedHandler;
                            }
                            catch { }
                        }
                        _subscribedSmtcSession = chosen;
                        if (chosen != null)
                        {
                            _playbackChangedHandler = (_, _) => _ = RefreshSmtcAsync(state);
                            _propsChangedHandler = (_, _) => _ = RefreshSmtcAsync(state);
                            _timelineChangedHandler = (_, _) => _ = RefreshSmtcAsync(state);
                            try
                            {
                                chosen.PlaybackInfoChanged += _playbackChangedHandler;
                                chosen.MediaPropertiesChanged += _propsChangedHandler;
                                chosen.TimelinePropertiesChanged += _timelineChangedHandler;
                            }
                            catch { }
                        }
                    }
                }

                if (state.Settings.DemoMusicMockup)
                {
                    ApplyDemoMusicMockup(state);
                    return;
                }

                if (chosen == null)
                {
                    SetIdleMediaState(state);
                    return;
                }

                var props = await chosen.TryGetMediaPropertiesAsync();
                var playback = chosen.GetPlaybackInfo();
                var timeline = chosen.GetTimelineProperties();

                string title = props?.Title?.Trim() ?? "";
                string artist = props?.Artist?.Trim() ?? "";
                string album = props?.AlbumTitle?.Trim() ?? "";
                string aumid = chosen.SourceAppUserModelId ?? "";
                bool isPlaying = playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

                if (string.IsNullOrEmpty(title) && string.IsNullOrEmpty(artist))
                {
                    SetIdleMediaState(state);
                    return;
                }

                double durSec = 0.0;
                double posSec = 0.0;
                if (timeline != null)
                {
                    durSec = Math.Max(0.0, (timeline.EndTime - timeline.StartTime).TotalSeconds);
                    double basePos = Math.Max(0.0, (timeline.Position - timeline.StartTime).TotalSeconds);
                    if (isPlaying && timeline.LastUpdatedTime != default)
                    {
                        basePos += Math.Max(0.0, (DateTimeOffset.UtcNow - timeline.LastUpdatedTime).TotalSeconds);
                    }
                    if (durSec > 0.1)
                    {
                        posSec = Math.Clamp(basePos, 0.0, durSec);
                    }
                    else
                    {
                        durSec = 0.0; // Never fabricate duration!
                        posSec = basePos > 0.0 ? basePos : Math.Max(0.0, (DateTimeOffset.UtcNow - _unknownDurTrackStartUtc).TotalSeconds);
                    }
                }

                string trackKey = $"{aumid}|{title}|{artist}";
                bool trackChanged;
                bool sourceAppChanged;
                bool playStateChanged;
                lock (state.SyncRoot)
                {
                    sourceAppChanged = state.Media.SourceAppId != aumid;
                    trackChanged = state.Media.Title != title || state.Media.Artist != artist || sourceAppChanged;
                    playStateChanged = !state.Media.HasSession || state.Media.IsPlaying != isPlaying;
                }
                if (trackChanged)
                {
                    _unknownDurTrackStartUtc = DateTimeOffset.UtcNow;
                    if (durSec <= 0.0) posSec = 0.0;
                }

                Bitmap newArt = null;
                Color domCol = Color.Empty;
                Color secCol = Color.Empty;
                if (_cachedMediaArtKey != trackKey && props?.Thumbnail != null)
                {
                    newArt = await DecodeThumbnailBitmapAsync(props.Thumbnail).ConfigureAwait(false);
                    if (newArt != null)
                    {
                        ExtractAlbumColors(newArt, out domCol, out secCol);
                    }
                    _cachedMediaArtKey = trackKey;
                }

                string friendlyAppName = null;
                Bitmap appIconBmp = null;
                if (_cachedAppIconId != aumid)
                {
                    (friendlyAppName, appIconBmp) = await ResolveSourceAppDisplayAsync(aumid).ConfigureAwait(false);
                    _cachedAppIconId = aumid;
                }

                lock (state.SyncRoot)
                {
                    state.Media.HasSession = true;
                    state.Media.IsPlaying = isPlaying;
                    state.Media.Title = title;
                    state.Media.Artist = artist;
                    state.Media.Album = album;
                    state.Media.SourceAppId = aumid;
                    if (!string.IsNullOrEmpty(friendlyAppName)) state.Media.SourceAppName = friendlyAppName;
                    else if (string.IsNullOrEmpty(state.Media.SourceAppName)) state.Media.SourceAppName = DeriveFriendlyNameFromAumid(aumid);

                    if (appIconBmp != null)
                    {
                        var oldIcon = state.Media.SourceAppIcon;
                        state.Media.SourceAppIcon = appIconBmp;
                        oldIcon?.Dispose();
                    }
                    else if (sourceAppChanged)
                    {
                        // Never leave a previous player's icon on a new source that
                        // has no resolvable artwork; the card will use its music glyph.
                        var oldIcon = state.Media.SourceAppIcon;
                        state.Media.SourceAppIcon = null;
                        oldIcon?.Dispose();
                    }

                    state.Media.DurationSec = durSec;
                    // Smooth anti-jitter SMTC sync. A stale provider poll repeats its old
                    // position; that must never pull the smooth clock backwards, or the
                    // lyric highlight jumps to the next line and back. Only a provider
                    // value lower than its own previous report is a real backward seek.
                    double prevPos = state.Media.PositionSec;
                    double deltaPos = posSec - prevPos;
                    if (ShouldSnapMediaPosition(trackChanged, isPlaying, prevPos, posSec, _lastRawSmtcPos, state.Media.DurationSec))
                    {
                        state.Media.PositionSec = posSec;
                    }
                    else if (deltaPos > 0.25)
                    {
                        state.Media.PositionSec = prevPos + deltaPos * 0.35;
                    }
                    _lastRawSmtcPos = posSec;
                    state.PlaySpring.SetTarget(isPlaying ? 100.0f : 0.0f, state.Settings.ReduceMotion);

                    if (newArt != null)
                    {
                        var oldArt = state.Media.AlbumArt;
                        state.Media.AlbumArt = newArt;
                        oldArt?.Dispose();
                        state.Media.DominantColor = domCol;
                        state.Media.SecondaryColor = secCol;
                    }
                    else if (trackChanged && props?.Thumbnail == null)
                    {
                        var oldArt = state.Media.AlbumArt;
                        state.Media.AlbumArt = null;
                        oldArt?.Dispose();
                        state.Media.DominantColor = Color.FromArgb(255, 78, 179, 255);
                        state.Media.SecondaryColor = Color.FromArgb(255, 26, 122, 240);
                    }

                    if (trackChanged)
                    {
                        state.FlipSpring.Snap(0.0f);
                        state.FlipSpring.SetTarget(100.0f, state.Settings.ReduceMotion);
                        state.Media.Lyrics.Clear();
                        state.Media.ActiveLyricIndex = -1;
                        state.Media.LyricsTrackKey = "";
                    }

                    UpdateActiveLyricIndexLocked(state);
                }

                if (trackChanged || playStateChanged || newArt != null)
                {
                    NotifyUiWake();
                }

                if (!string.IsNullOrEmpty(title))
                {
                    string currentLyricsKey;
                    lock (state.SyncRoot) currentLyricsKey = state.Media.LyricsTrackKey;
                    if (currentLyricsKey != trackKey)
                    {
                        StartFetchLyricsAsync(state, trackKey, title, artist, album, durSec);
                    }
                }
            }
            catch { }
        }

        private static Bitmap CreateDemoBotanicalCover()
        {
            var bmp = new Bitmap(256, 256, PixelFormat.Format32bppPArgb);
            using var g = Graphics.FromImage(bmp);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var bg = new System.Drawing.Drawing2D.LinearGradientBrush(
                new Rectangle(0, 0, 256, 256),
                Color.FromArgb(255, 18, 56, 40),
                Color.FromArgb(255, 10, 34, 24), 45.0f))
            {
                g.FillRectangle(bg, 0, 0, 256, 256);
            }

            void DrawFlower(float cx, float cy, float petalR, Color petalCol, Color centerCol)
            {
                using var pBr = new SolidBrush(petalCol);
                for (int i = 0; i < 6; ++i)
                {
                    float ang = i * (MathF.PI / 3.0f);
                    float px = cx + MathF.Cos(ang) * (petalR * 0.92f);
                    float py = cy + MathF.Sin(ang) * (petalR * 0.92f);
                    g.FillEllipse(pBr, px - petalR * 0.58f, py - petalR * 0.58f, petalR * 1.16f, petalR * 1.16f);
                }
                using var cBr = new SolidBrush(centerCol);
                g.FillEllipse(cBr, cx - petalR * 0.42f, cy - petalR * 0.42f, petalR * 0.84f, petalR * 0.84f);
            }

            // Matches the reference's signature green botanical "Static Bloom" artwork
            DrawFlower(86, 86, 26, Color.FromArgb(255, 174, 232, 136), Color.FromArgb(255, 16, 46, 34));
            DrawFlower(176, 78, 25, Color.FromArgb(255, 250, 230, 118), Color.FromArgb(255, 16, 46, 34));
            DrawFlower(68, 174, 24, Color.FromArgb(255, 116, 214, 152), Color.FromArgb(255, 16, 46, 34));
            DrawFlower(132, 156, 27, Color.FromArgb(255, 92, 198, 146), Color.FromArgb(255, 16, 46, 34));
            DrawFlower(194, 178, 25, Color.FromArgb(255, 220, 244, 152), Color.FromArgb(255, 16, 46, 34));
            return bmp;
        }

        public static void ApplyDemoMusicMockup(GlobalAppState state)
        {
            if (state == null) return;
            lock (state.SyncRoot)
            {
                if (!state.Settings.DemoMusicMockup)
                {
                    if (state.Media.Title == "Static Bloom" && state.Media.Artist == "Juno Vale")
                    {
                        state.Media.HasSession = false;
                        state.Media.IsPlaying = false;
                        state.Media.Title = "";
                        state.Media.Artist = "";
                        var old = state.Media.AlbumArt;
                        state.Media.AlbumArt = null;
                        old?.Dispose();
                    }
                    return;
                }

                bool needArt = state.Media.AlbumArt == null || state.Media.Title != "Static Bloom";
                state.Media.HasSession = true;
                state.Media.IsPlaying = true;
                state.Media.Title = "Static Bloom";
                state.Media.Artist = "Juno Vale";
                state.Media.Album = "Static Bloom";
                state.Media.SourceAppName = "Spotify";
                state.Media.DurationSec = 231.0;
                state.Media.PositionSec = 122.0;
                state.Media.DominantColor = Color.FromArgb(255, 58, 186, 128);
                state.Media.SecondaryColor = Color.FromArgb(255, 18, 62, 46);
                state.PlaySpring.SetTarget(100.0f, state.Settings.ReduceMotion);
                if (needArt)
                {
                    var old = state.Media.AlbumArt;
                    state.Media.AlbumArt = CreateDemoBotanicalCover();
                    old?.Dispose();
                }
            }
            NotifyUiWake();
        }

        private static void SetIdleMediaState(GlobalAppState state)
        {
            if (state.Settings.DemoMusicMockup)
            {
                ApplyDemoMusicMockup(state);
                return;
            }
            _cachedMediaArtKey = "";
            bool wasActive;
            lock (state.SyncRoot)
            {
                wasActive = state.Media.HasSession || state.Media.IsPlaying;
                state.Media.HasSession = false;
                state.Media.IsPlaying = false;
                state.Media.Title = "";
                state.Media.Artist = "";
                state.Media.Album = "";
                state.Media.SourceAppId = "";
                state.Media.SourceAppName = "";
                state.Media.PositionSec = 0.0;
                state.Media.DurationSec = 0.0;
                state.Media.Lyrics.Clear();
                state.Media.ActiveLyricIndex = -1;
                state.Media.LyricsTrackKey = "";
                state.Media.LyricsFetching = false;
                var oldArt = state.Media.AlbumArt;
                state.Media.AlbumArt = null;
                oldArt?.Dispose();
                var oldIcon = state.Media.SourceAppIcon;
                state.Media.SourceAppIcon = null;
                oldIcon?.Dispose();
                _cachedAppIconId = "";
                state.PlaySpring.SetTarget(0.0f, state.Settings.ReduceMotion);
            }
            if (wasActive) NotifyUiWake();
        }

        private static async Task<Bitmap> DecodeThumbnailBitmapAsync(IRandomAccessStreamReference thumbRef)
        {
            try
            {
                using IRandomAccessStreamWithContentType stream = await thumbRef.OpenReadAsync();
                using Stream netStream = stream.AsStreamForRead();
                using var ms = new MemoryStream();
                await netStream.CopyToAsync(ms).ConfigureAwait(false);
                ms.Position = 0;
                using var src = new Bitmap(ms);
                return new Bitmap(src.Width, src.Height, PixelFormat.Format32bppArgb)
                    .Also(dst => { using var g = Graphics.FromImage(dst); g.DrawImage(src, 0, 0, dst.Width, dst.Height); });
            }
            catch { return null; }
        }

        private static T Also<T>(this T obj, Action<T> act) { act(obj); return obj; }

        private static unsafe void ExtractAlbumColors(Bitmap bmp, out Color dominant, out Color secondary)
        {
            dominant = Color.FromArgb(255, 78, 179, 255);
            secondary = Color.FromArgb(255, 26, 122, 240);
            try
            {
                using var small = new Bitmap(24, 24, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(small))
                {
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
                    g.DrawImage(bmp, 0, 0, 24, 24);
                }
                BitmapData bd = small.LockBits(new Rectangle(0, 0, 24, 24), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    var buckets = new Dictionary<int, (int weight, long r, long g, long b)>();
                    long sumR = 0, sumG = 0, sumB = 0, count = 0;
                    byte* ptr = (byte*)bd.Scan0;
                    for (int y = 0; y < 24; ++y)
                    {
                        byte* row = ptr + y * bd.Stride;
                        for (int x = 0; x < 24; ++x)
                        {
                            int b = row[x * 4 + 0];
                            int g = row[x * 4 + 1];
                            int r = row[x * 4 + 2];
                            sumR += r; sumG += g; sumB += b; count++;

                            int max = Math.Max(r, Math.Max(g, b));
                            int min = Math.Min(r, Math.Min(g, b));
                            int sat = max - min;
                            int lum = (r * 299 + g * 587 + b * 114) / 1000;
                            if (lum < 22 || lum > 240) continue;

                            int w = 1 + (sat * 4) / 255;
                            int key = ((r >> 5) << 6) | ((g >> 5) << 3) | (b >> 5);
                            if (buckets.TryGetValue(key, out var acc))
                                buckets[key] = (acc.weight + w, acc.r + r * w, acc.g + g * w, acc.b + b * w);
                            else
                                buckets[key] = (w, r * w, g * w, b * w);
                        }
                    }

                    if (buckets.Count > 0)
                    {
                        var sorted = new List<(int weight, Color col)>(buckets.Count);
                        foreach (var kv in buckets.Values)
                        {
                            sorted.Add((kv.weight, Color.FromArgb(255, (int)(kv.r / kv.weight), (int)(kv.g / kv.weight), (int)(kv.b / kv.weight))));
                        }
                        sorted.Sort((a, b) => b.weight.CompareTo(a.weight));
                        dominant = sorted[0].col;
                        secondary = sorted.Count > 1 ? sorted[1].col : ControlPaint.Dark(dominant, 0.25f);
                    }
                    else if (count > 0)
                    {
                        dominant = Color.FromArgb(255, (int)(sumR / count), (int)(sumG / count), (int)(sumB / count));
                        secondary = ControlPaint.Dark(dominant, 0.2f);
                    }
                }
                finally { small.UnlockBits(bd); }
            }
            catch { }
        }

        private static string DeriveFriendlyNameFromAumid(string aumid)
        {
            if (string.IsNullOrWhiteSpace(aumid)) return "";
            if (aumid.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                return Path.GetFileNameWithoutExtension(aumid);
            int bang = aumid.IndexOf('!');
            string pkg = bang > 0 ? aumid.Substring(0, bang) : aumid;
            int under = pkg.IndexOf('_');
            if (under > 0) pkg = pkg.Substring(0, under);
            int dot = pkg.LastIndexOf('.');
            if (dot >= 0 && dot + 1 < pkg.Length) pkg = pkg.Substring(dot + 1);
            return pkg;
        }

        private static async Task<(string name, Bitmap icon)> ResolveSourceAppDisplayAsync(string aumid)
        {
            if (string.IsNullOrWhiteSpace(aumid)) return ("", null);
            try
            {
                if (aumid.Contains('!'))
                {
                    var info = AppInfo.GetFromAppUserModelId(aumid);
                    if (info != null)
                    {
                        string name = info.DisplayInfo?.DisplayName ?? DeriveFriendlyNameFromAumid(aumid);
                        Bitmap bmp = null;
                        try
                        {
                            var logoRef = info.DisplayInfo?.GetLogo(new Windows.Foundation.Size(48, 48));
                            if (logoRef != null) bmp = await DecodeThumbnailBitmapAsync(logoRef).ConfigureAwait(false);
                        }
                        catch { }
                        return (name, bmp);
                    }
                }
            }
            catch { }

            try
            {
                string stem = Path.GetFileNameWithoutExtension(aumid);
                if (!string.IsNullOrEmpty(stem))
                {
                    var procs = Process.GetProcessesByName(stem);
                    foreach (var p in procs)
                    {
                        try
                        {
                            string path = p.MainModule?.FileName;
                            if (!string.IsNullOrEmpty(path) && File.Exists(path))
                            {
                                string desc = FileVersionInfo.GetVersionInfo(path).FileDescription;
                                using Icon ic = Icon.ExtractAssociatedIcon(path);
                                return (string.IsNullOrWhiteSpace(desc) ? stem : desc.Trim(), ic?.ToBitmap());
                            }
                        }
                        catch { }
                        finally { p.Dispose(); }
                    }
                }
            }
            catch { }

            return (DeriveFriendlyNameFromAumid(aumid), null);
        }

        private static void StartFetchLyricsAsync(GlobalAppState state, string trackKey, string title, string artist, string album, double durationSec)
        {
            CancellationTokenSource nextCts;
            lock (MediaLock)
            {
                _lyricsCts?.Cancel();
                _lyricsCts?.Dispose();
                _lyricsCts = new CancellationTokenSource();
                nextCts = _lyricsCts;
            }
            lock (state.SyncRoot)
            {
                state.Media.LyricsTrackKey = trackKey;
                state.Media.LyricsFetching = true;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    // Clean Spotify / YouTube / YouTube Music titles & artists for high-hit synced lyrics lookup
                    string cleanTitle = CleanMediaTitleForLyrics(title);
                    string cleanArtist = CleanMediaArtistForLyrics(artist);
                    if (cleanTitle.Contains(" - ") && (string.IsNullOrWhiteSpace(cleanArtist) || cleanArtist.Contains("VEVO", StringComparison.OrdinalIgnoreCase) || cleanArtist.Contains("Topic", StringComparison.OrdinalIgnoreCase)))
                    {
                        var parts = cleanTitle.Split(" - ", 2, StringSplitOptions.TrimEntries);
                        if (parts.Length == 2 && parts[0].Length > 0 && parts[1].Length > 0)
                        {
                            cleanArtist = parts[0];
                            cleanTitle = parts[1];
                        }
                    }

                    List<LyricLine> parsed = null;
                    // 1. Try exact LRCLIB /api/get first
                    var url = new StringBuilder("https://lrclib.net/api/get?track_name=");
                    url.Append(Uri.EscapeDataString(cleanTitle));
                    if (!string.IsNullOrWhiteSpace(cleanArtist)) url.Append("&artist_name=").Append(Uri.EscapeDataString(cleanArtist));
                    if (!string.IsNullOrWhiteSpace(album)) url.Append("&album_name=").Append(Uri.EscapeDataString(album));
                    if (durationSec > 1.0) url.Append("&duration=").Append((int)Math.Round(durationSec));

                    using (var resp = await SharedHttp.GetAsync(url.ToString(), nextCts.Token).ConfigureAwait(false))
                    {
                        if (resp.IsSuccessStatusCode)
                        {
                            string json = await resp.Content.ReadAsStringAsync(nextCts.Token).ConfigureAwait(false);
                            using var doc = JsonDocument.Parse(json);
                            parsed = ExtractLyricsFromLrcLibObject(doc.RootElement);
                        }
                    }

                    // 2. Fallback to LRCLIB /api/search (handles YouTube Music, remixes, channel names, slight duration diffs)
                    if (parsed == null || parsed.Count == 0)
                    {
                        string query = string.IsNullOrWhiteSpace(cleanArtist) ? cleanTitle : $"{cleanArtist} {cleanTitle}";
                        string searchUrl = "https://lrclib.net/api/search?q=" + Uri.EscapeDataString(query);
                        using var sResp = await SharedHttp.GetAsync(searchUrl, nextCts.Token).ConfigureAwait(false);
                        if (sResp.IsSuccessStatusCode)
                        {
                            string sJson = await sResp.Content.ReadAsStringAsync(nextCts.Token).ConfigureAwait(false);
                            using var sDoc = JsonDocument.Parse(sJson);
                            if (sDoc.RootElement.ValueKind == JsonValueKind.Array)
                            {
                                List<LyricLine> plainFallback = null;
                                foreach (var item in sDoc.RootElement.EnumerateArray())
                                {
                                    if (item.TryGetProperty("syncedLyrics", out var sProp) && sProp.ValueKind == JsonValueKind.String)
                                    {
                                        string synced = sProp.GetString();
                                        if (!string.IsNullOrWhiteSpace(synced))
                                        {
                                            parsed = ParseLrcLyrics(synced);
                                            if (parsed.Count > 0) break;
                                        }
                                    }
                                    if (plainFallback == null && item.TryGetProperty("plainLyrics", out var pProp) && pProp.ValueKind == JsonValueKind.String)
                                    {
                                        var pl = ParsePlainLyrics(pProp.GetString());
                                        if (pl.Count > 0) plainFallback = pl;
                                    }
                                }
                                if ((parsed == null || parsed.Count == 0) && plainFallback != null)
                                    parsed = plainFallback;
                            }
                        }
                    }

                    lock (state.SyncRoot)
                    {
                        if (state.Media.LyricsTrackKey == trackKey)
                        {
                            state.Media.Lyrics.Clear();
                            if (parsed != null) state.Media.Lyrics.AddRange(parsed);
                            state.Media.LyricsFetching = false;
                            UpdateActiveLyricIndexLocked(state);
                        }
                    }
                }
                catch
                {
                    lock (state.SyncRoot) state.Media.LyricsFetching = false;
                }
            }, nextCts.Token);
        }

        private static List<LyricLine> ExtractLyricsFromLrcLibObject(JsonElement el)
        {
            string synced = el.TryGetProperty("syncedLyrics", out var sProp) && sProp.ValueKind == JsonValueKind.String
                ? sProp.GetString() : null;
            string plain = el.TryGetProperty("plainLyrics", out var pProp) && pProp.ValueKind == JsonValueKind.String
                ? pProp.GetString() : null;
            return !string.IsNullOrWhiteSpace(synced) ? ParseLrcLyrics(synced) : ParsePlainLyrics(plain);
        }

        private static string CleanMediaTitleForLyrics(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string s = Regex.Replace(raw, @"\s*[\(\[](?:official\s*(?:music\s*)?video|official\s*audio|lyric(?:s)?\s*video|lyrics|audio|hd|4k|mv|visualizer|live)[\)\]]", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\s*[\(\[](?:feat\.?|ft\.?)[^\)\]]*[\)\]]", "", RegexOptions.IgnoreCase);
            return s.Trim();
        }

        private static string CleanMediaArtistForLyrics(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string s = Regex.Replace(raw, @"\s*-\s*Topic$", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"VEVO$", "", RegexOptions.IgnoreCase);
            return s.Trim();
        }

        private static readonly Regex LrcTagRegex = new(@"\[(\d{1,3}):(\d{2})(?:[\.:](\d{1,3}))?\]", RegexOptions.Compiled);

        public static List<LyricLine> ParseLrcLyrics(string lrcText)
        {
            var list = new List<LyricLine>();
            if (string.IsNullOrWhiteSpace(lrcText)) return list;
            foreach (string rawLine in lrcText.Split('\n'))
            {
                string line = rawLine.Trim();
                if (string.IsNullOrEmpty(line)) continue;
                var matches = LrcTagRegex.Matches(line);
                if (matches.Count == 0) continue;
                string lyricText = LrcTagRegex.Replace(line, "").Trim();
                if (string.IsNullOrEmpty(lyricText)) lyricText = "♪";
                foreach (Match m in matches)
                {
                    if (!int.TryParse(m.Groups[1].Value, out int min)) continue;
                    if (!int.TryParse(m.Groups[2].Value, out int sec)) continue;
                    double frac = 0.0;
                    if (m.Groups[3].Success)
                    {
                        string fStr = m.Groups[3].Value;
                        if (double.TryParse(fStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out double fVal))
                            frac = fVal / Math.Pow(10.0, fStr.Length);
                    }
                    list.Add(new LyricLine { TimestampSec = min * 60.0 + sec + frac, Text = lyricText });
                }
            }
            list.Sort((a, b) => a.TimestampSec.CompareTo(b.TimestampSec));
            return list;
        }

        private static List<LyricLine> ParsePlainLyrics(string plainText)
        {
            var list = new List<LyricLine>();
            if (string.IsNullOrWhiteSpace(plainText)) return list;
            foreach (string rawLine in plainText.Split('\n'))
            {
                string line = rawLine.Trim();
                if (!string.IsNullOrEmpty(line))
                    list.Add(new LyricLine { TimestampSec = -1.0, Text = line });
            }
            return list;
        }

        private static double _lastRawSmtcPos = -1.0;
        private static long _lastMediaClockAdvanceMs;

        /// <summary>Marks that the high-frequency render loop advanced the song clock.</summary>
        public static void NoteMediaClockAdvance()
            => Interlocked.Exchange(ref _lastMediaClockAdvanceMs, Environment.TickCount64);

        /// <summary>True when the render loop is paused and the 1 Hz fallback must advance the song clock.</summary>
        public static bool MediaClockIsStale()
            => Environment.TickCount64 - Interlocked.Read(ref _lastMediaClockAdvanceMs) > 900;

        /// <summary>
        /// The one place that advances the smooth playback clock. Called per frame
        /// while rendering, or once per second when the render loop is paused.
        /// </summary>
        public static void AdvanceMediaClockLocked(GlobalAppState state, double seconds)
        {
            if (state == null || !state.Media.HasSession || !state.Media.IsPlaying) return;
            state.Media.PositionSec += seconds;
            if (state.Media.DurationSec > 0.1)
            {
                state.Media.PositionSec = Math.Min(state.Media.PositionSec, state.Media.DurationSec);
            }
            NoteMediaClockAdvance();
            UpdateActiveLyricIndexLocked(state);
        }

        /// <summary>
        /// True when a raw media-session position should replace the smooth clock.
        /// A stale provider repeats its old value and must not pull the clock back;
        /// only a raw value lower than the previous report is a real backward seek.
        /// </summary>
        public static bool ShouldSnapMediaPosition(bool trackChanged, bool isPlaying, double previousPos,
            double rawPos, double lastRawPos, double durationSec)
        {
            if (trackChanged || !isPlaying || previousPos <= 0.05) return true;
            bool providerWentBack = lastRawPos >= 0.0 && rawPos < lastRawPos - 0.75;
            bool loopWrap = durationSec > 0.1 && rawPos < 1.0 && previousPos > durationSec - 3.0;
            return providerWentBack || loopWrap || rawPos - previousPos > 2.2;
        }

        public static void UpdateActiveLyricIndexLocked(GlobalAppState state)
        {
            var lyrics = state.Media.Lyrics;
            if (lyrics.Count == 0) { state.Media.ActiveLyricIndex = -1; return; }
            // +0.18s visual lead matches Spotify's live highlight cadence precisely
            double pos = state.Media.PositionSec + 0.18;
            int active = -1;
            for (int i = 0; i < lyrics.Count; ++i)
            {
                if (lyrics[i].TimestampSec >= 0.0 && pos >= lyrics[i].TimestampSec)
                    active = i;
                else if (lyrics[i].TimestampSec > pos)
                    break;
            }
            state.Media.ActiveLyricIndex = active;
        }

        public static void MediaTogglePlayPause(GlobalAppState state)
        {
            GlobalSystemMediaTransportControlsSession sess;
            lock (MediaLock) sess = _activeSmtcSession;

            lock (state.SyncRoot)
            {
                if (!state.Media.HasSession) return;
                state.Media.IsPlaying = !state.Media.IsPlaying;
                state.PlaySpring.SetTarget(state.Media.IsPlaying ? 100.0f : 0.0f, state.Settings.ReduceMotion);
            }
            NotifyUiWake();
            if (sess == null) return;
            _ = Task.Run(async () =>
            {
                try { await sess.TryTogglePlayPauseAsync(); } catch { }
                await RefreshSmtcAsync(state).ConfigureAwait(false);
            });
        }

        public static void MediaNextTrack(GlobalAppState state)
        {
            GlobalSystemMediaTransportControlsSession sess;
            lock (MediaLock) sess = _activeSmtcSession;
            if (sess == null) return;

            _ = Task.Run(async () =>
            {
                try { await sess.TrySkipNextAsync(); } catch { }
                await Task.Delay(180).ConfigureAwait(false);
                await RefreshSmtcAsync(state).ConfigureAwait(false);
            });
        }

        public static void MediaPreviousTrack(GlobalAppState state)
        {
            GlobalSystemMediaTransportControlsSession sess;
            lock (MediaLock) sess = _activeSmtcSession;
            if (sess == null) return;

            _ = Task.Run(async () =>
            {
                try { await sess.TrySkipPreviousAsync(); } catch { }
                await Task.Delay(180).ConfigureAwait(false);
                await RefreshSmtcAsync(state).ConfigureAwait(false);
            });
        }

        public static void SeekMediaPosition(GlobalAppState state, double positionSec)
        {
            double clamped = Math.Max(0.0, positionSec);
            lock (state.SyncRoot)
            {
                if (state.Media.DurationSec > 0.1) clamped = Math.Clamp(clamped, 0.0, state.Media.DurationSec);
                state.Media.PositionSec = clamped;
                UpdateActiveLyricIndexLocked(state);
            }
            GlobalSystemMediaTransportControlsSession sess;
            lock (MediaLock) sess = _activeSmtcSession;
            if (sess == null) return;

            _ = Task.Run(async () =>
            {
                try
                {
                    var tl = sess.GetTimelineProperties();
                    long targetTicks = (tl?.StartTime.Ticks ?? 0L) + TimeSpan.FromSeconds(clamped).Ticks;
                    await sess.TryChangePlaybackPositionAsync(targetTicks);
                }
                catch { }
            });
        }
    }
}
