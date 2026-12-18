using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using RustPixel.Accessibility;
using RustPixel.Core;
using RustPixel.Rendering;
using RustPixel.Services;
using RustPixel.UI;

namespace RustPixel
{
    // --off=<name,...>: a measurement switch. Each name turns one background job
    // off, so a run can say which one costs the CPU. Debug only.
    internal static class Dbg
    {
        private static readonly HashSet<string> _off = new(StringComparer.OrdinalIgnoreCase);
        public static void Add(string name) { if (!string.IsNullOrWhiteSpace(name)) _off.Add(name.Trim()); }
        public static bool Off(string name) => _off.Contains(name);
    }

    internal static partial class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            if (Array.IndexOf(args, "--no-ambience") >= 0) IslandMainForm.NoAmbience = true;
            foreach (string a in args)
                if (a.StartsWith("--off=", StringComparison.OrdinalIgnoreCase))
                    foreach (string n in a.Substring(6).Split(','))
                        Dbg.Add(n);
            // Fast elevated helper path for one-click Deep RAM Clean (no UI, no mutex conflict)
            for (int i = 0; i < args.Length; ++i)
            {
                if (string.Equals(args[i], "--clean-ram", StringComparison.OrdinalIgnoreCase))
                {
                    MemoryOptimizerService.RunCleanSync(MemoryCleanAreas.SmartDefault, protectForeground: false);
                    return 0;
                }
            }

            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // A single bad GDI+/theme frame must never terminate the whole app.
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (_, e) => LogRecoveredException(e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (_, e) => LogRecoveredException(e.ExceptionObject as Exception);

            // Whatever ends this process - a normal quit, a fatal handler or an
            // external kill - the native taskbar must never stay hidden.
            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            {
                try { AuxiliaryWindows.RestoreWindowsNativeTaskbar(); } catch { }
                try { Services.NativeOsd.RestoreAllSystemWide(); } catch { }
            };

            bool forceOnboarding = false;
            string startupConvertPath = null;
            for (int i = 0; i < args.Length; ++i)
            {
                if (args[i] == "--onboarding")
                {
                    forceOnboarding = true;
                    continue;
                }
                if (args[i] == "--convert" && i + 1 < args.Length)
                {
                    startupConvertPath = args[++i];
                    continue;
                }
                if (args[i] == "--wallpaper" && i + 2 < args.Length && int.TryParse(args[i + 1], out int wpParentPid))
                {
                    string wpPath = args[i + 2];
                    try
                    {
                        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
                        Application.EnableVisualStyles();
                        Application.SetCompatibleTextRenderingDefault(false);
                        GlobalAppState wpState = GlobalAppState.Instance;
                        ConfigManager.Load(wpState);
                        wpState.Settings.LiveVideoWallpaperEnabled = true;
                        if (string.IsNullOrWhiteSpace(wpState.Settings.LiveVideoWallpaperPath))
                            wpState.Settings.LiveVideoWallpaperPath = wpPath;

                        // Spawn one hardware WebView2 wallpaper host per connected monitor inside this single RustPixelPlayer process!
                        // Supports both "same video across all monitors" AND per-monitor videos from MonitorVideoWallpapers.
                        Screen[] allScreens = Screen.AllScreens;
                        int screenCount = Math.Max(1, allScreens.Length);
                        var forms = new System.Collections.Generic.List<LiveVideoWallpaperForm>();
                        var perMon = wpState.Settings.MonitorVideoWallpapers ?? new System.Collections.Generic.Dictionary<int, string>();
                        bool hasCustomPerMon = perMon.Count > 0;

                        for (int mi = 0; mi < screenCount; ++mi)
                        {
                            string monVideo = null;
                            if (perMon.TryGetValue(mi, out string assigned))
                                monVideo = assigned;
                            else if (!hasCustomPerMon)
                                monVideo = wpPath;

                            if (string.IsNullOrWhiteSpace(monVideo) || !File.Exists(monVideo)) continue;
                            var f = new LiveVideoWallpaperForm(wpState, mi);
                            f.UpdateSource(monVideo);
                            f.Show();
                            f.StepAndRenderFrame();
                            forms.Add(f);
                        }
                        if (forms.Count == 0)
                        {
                            var f = new LiveVideoWallpaperForm(wpState, 0);
                            f.UpdateSource(wpPath);
                            f.Show();
                            f.StepAndRenderFrame();
                            forms.Add(f);
                        }

                        // Watch parent RustPixel PID — if main app closes or is killed, restore static wallpaper and exit cleanly
                        _ = System.Threading.Tasks.Task.Run(() =>
                        {
                            try
                            {
                                using var p = Process.GetProcessById(wpParentPid);
                                p.WaitForExit();
                            }
                            catch { }
                            try
                            {
                                DesktopLayer.RestoreStaticWallpaper();
                                foreach (var f in forms)
                                {
                                    if (!f.IsDisposed && f.IsHandleCreated)
                                        f.BeginInvoke(new Action(() => { try { f.Close(); } catch { } }));
                                }
                            }
                            catch { }
                            Environment.Exit(0);
                        });
                        Application.Run(new ApplicationContext());
                    }
                    catch (Exception ex)
                    {
                        ConfigManager.LogDiagnostic("live-wallpaper proc error: " + ex.Message);
                    }
                    finally
                    {
                        DesktopLayer.RestoreStaticWallpaper();
                    }
                    return 0;
                }
                if (args[i] == "--watchdog" && i + 1 < args.Length && int.TryParse(args[i + 1], out int parentPid))
                {
                    try
                    {
                        using var proc = Process.GetProcessById(parentPid);
                        proc.WaitForExit();
                    }
                    catch { }
                    DesktopLayer.RestoreStaticWallpaper();
                    AuxiliaryWindows.RestoreWindowsNativeTaskbar();
                    Services.NativeOsd.RestoreAllSystemWide();
                    return 0;
                }
                if (args[i] == "--stocks-test")
                {
                    return RunStocksTest();
                }
                if (args[i] == "--tab-switch-test")
                {
                    return RunTabSwitchTest();
                }
                if (args[i] == "--glass-readability-test")
                {
                    return RunGlassReadabilityTest();
                }
                if (args[i] == "--friends-test")
                {
                    return RunFriendsTest();
                }
                if (args[i] == "--phone-pair-test")
                {
                    return RunPhonePairTest();
                }
                if (args[i] == "--game-detect-test")
                {
                    return RunGameDetectTest();
                }
                if (args[i] == "--self-test")
                {
                    return RunAutomatedSelfTests();
                }
                if (args[i] == "--unit-test")
                {
                    return RunUnitTests();
                }
                if (args[i] == "--tools-test")
                {
                    return RunToolsSelfTests();
                }
                if (args[i] == "--tools-snapshots")
                {
                    string toolsDir = i + 1 < args.Length ? args[i + 1] : Path.Combine(Path.GetTempPath(), "rustpixel-tools-snapshots");
                    return RunToolsSnapshots(toolsDir);
                }
                if (args[i] == "--github-live")
                {
                    return RunGitHubLive(i + 1 < args.Length ? args[i + 1] : "");
                }
                if (args[i] == "--free-ai-test")
                {
                    return RunFreeAiTest(i + 1 < args.Length ? args[i + 1] : "");
                }
                if (args[i] == "--web-test")
                {
                    // Proves the Edge WebView2 runtime + native loader resolve from
                    // wherever this exe lives (root copy included).
                    try
                    {
                        string probeDir = Path.Combine(Path.GetTempPath(), "rustpixel-web-probe");
                        Directory.CreateDirectory(probeDir);
                        var env = Microsoft.Web.WebView2.Core.CoreWebView2Environment
                            .CreateAsync(null, probeDir).GetAwaiter().GetResult();
                        string version = Microsoft.Web.WebView2.Core.CoreWebView2Environment.GetAvailableBrowserVersionString();
                        Console.WriteLine("WEBVIEW_OK " + version);
                        return 0;
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine("WEBVIEW_FAIL " + ex.GetType().Name + ": " + ex.Message);
                        return 1;
                    }
                }
                if (args[i] == "--video-test")
                {
                    return VideoTestClip.Run(i + 1 < args.Length ? args[i + 1] : null);
                }
                if (args[i] == "--video-test-file" && i + 1 < args.Length)
                {
                    return VideoTestClip.Run(args[i + 1], generateClip: false);
                }
                if (args[i] == "--glass-test")
                {
                    string outDir = Path.GetTempPath();
                    using var glass = new SkiaLiquidGlass();
                    using var bLg = new Bitmap(420, 180, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                    using var bCandy = new Bitmap(420, 180, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                    using var bSetBlur = new Bitmap(420, 180, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                    using var bSetCandy = new Bitmap(420, 180, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                    bool ok0, ok14, okCandy, okSb, okSc;
                    double v0, v14;
                    ulong h0, h14;
                    using (var g0 = Graphics.FromImage(bLg))
                    {
                        ok0 = glass.Render(g0, new Rectangle(520, 320, 420, 180), 0, 0, 420, 180, 0.0f, SurfaceTheme.LiquidGlass, 26.0f);
                        v0 = glass.LastVariance; h0 = glass.LastOutputHash;
                        ok14 = glass.Render(g0, new Rectangle(520, 320, 420, 180), 0, 0, 420, 180, 14.0f, SurfaceTheme.LiquidGlass, 26.0f);
                        v14 = glass.LastVariance; h14 = glass.LastOutputHash;
                    }
                    using (var gc = Graphics.FromImage(bCandy))
                        okCandy = glass.Render(gc, new Rectangle(520, 320, 420, 180), 0, 0, 420, 180, 14.0f, SurfaceTheme.CandyGlass, 26.0f);
                    using (var gsb = Graphics.FromImage(bSetBlur))
                        okSb = glass.RenderBlurOnly(gsb, new Rectangle(520, 320, 420, 180), 0, 0, 420, 180, 22.0f, Color.FromArgb(168, 11, 12, 15));
                    using (var gsc = Graphics.FromImage(bSetCandy))
                        okSc = glass.RenderBlurOnly(gsc, new Rectangle(520, 320, 420, 180), 0, 0, 420, 180, 22.0f, Color.FromArgb(162, 58, 18, 46));
                    bLg.Save(Path.Combine(outDir, "skia_lg_r14.png"), System.Drawing.Imaging.ImageFormat.Png);
                    bCandy.Save(Path.Combine(outDir, "skia_candy_r14.png"), System.Drawing.Imaging.ImageFormat.Png);
                    bSetBlur.Save(Path.Combine(outDir, "skia_settings_blur.png"), System.Drawing.Imaging.ImageFormat.Png);
                    bSetCandy.Save(Path.Combine(outDir, "skia_settings_candy.png"), System.Drawing.Imaging.ImageFormat.Png);
                    File.WriteAllText(Path.Combine(outDir, "skia_glass_test.txt"),
                        $"ok0={ok0} v0={v0:F2} h0={h0}\nok14={ok14} v14={v14:F2} h14={h14}\nokCandy={okCandy} okSb={okSb} okSc={okSc}\neffectErr={SkiaLiquidGlass.LastEffectError}\nrenderErr={SkiaLiquidGlass.LastRenderError}\n");
                    return 0;
                }
                if (args[i] == "--uninstall")
                {
                    bool quiet = Array.Exists(args, a => a == "--quiet" || a == "/S");
                    return WindowsAppInstaller.RunCustomUninstaller(quiet);
                }
                if (args[i] == "--install")
                {
                    bool quiet = Array.Exists(args, a => a == "--quiet" || a == "/S");
                    return WindowsAppInstaller.RunInstallToPrograms(quiet);
                }
                if (args[i] == "--render-test")
                {
                    return RenderWidgetPreview(i + 1 < args.Length ? args[i + 1] : "dayclock_preview.png");
                }
                if (args[i] == "--widget-test" && i + 1 < args.Length)
                {
                    return RunWidgetTest(args[i + 1]);
                }
                if (args[i] == "--glass-test" && i + 1 < args.Length)
                {
                    return RunGlassTest(args[i + 1]);
                }
                if (args[i] == "--hud-test")
                {
                    return RunHudSnapshots(i + 1 < args.Length ? args[i + 1] : "hud_snapshots");
                }
                // Dev harness: writes the island, taskbar, toast and menu surfaces for each
                // language plus clipped.txt, so a translation can be checked by eye.
                if (args[i] == "--surface-test")
                {
                    return RunSurfaceSnapshots(i + 1 < args.Length ? args[i + 1] : "surface_snapshots",
                        i + 2 < args.Length ? args[i + 2] : "en,ru,es,fr,de");
                }
                if (args[i] == "--idle-test")
                {
                    int idleSeconds = (i + 1 < args.Length && int.TryParse(args[i + 1], out int parsed))
                        ? Math.Clamp(parsed, 2, 60) : 10;
                    string idleMode = i + 2 < args.Length ? args[i + 2] : "closed";
                    return RunIdleTest(idleSeconds,
                        idleMode.Equals("open", StringComparison.OrdinalIgnoreCase) ||
                        idleMode.Equals("openstill", StringComparison.OrdinalIgnoreCase),
                        idleMode.Equals("openstill", StringComparison.OrdinalIgnoreCase));
                }
                if (args[i] == "--idle-freeze")
                {
                    int freezeSeconds = (i + 1 < args.Length && int.TryParse(args[i + 1], out int fsec))
                        ? Math.Clamp(fsec, 2, 120) : 30;
                    return RunIdleTest(freezeSeconds, forceOpen: true, still: true, freeze: true);
                }
                if (args[i] == "--perf-test")
                {
                    return RunPerfTest(i + 1 < args.Length ? args[i + 1] : "all");
                }
                // Dev harness: adds real files to the File Shelf on a live form and
                // proves the island keeps answering while the shelf changes.
                if (args[i] == "--shelf-test")
                {
                    return RunShelfTest();
                }
                // Dev harness: a drag OUT of the shelf, then back to the notch,
                // must leave the island painting and answering clicks.
                if (args[i] == "--shelf-drag-test")
                {
                    return RunShelfDragTest();
                }
                // Dev harness: the glass shows the whole screen area behind the
                // island, not the window the user last clicked.
                if (args[i] == "--glass-region-test")
                {
                    return RunGlassRegionTest();
                }
                // Dev harness: a modal dialog opened from an island click must stay
                // responsive and close cleanly (GitHub prompt and Discord wizard).
                if (args[i] == "--modal-test")
                {
                    return RunModalDialogFreezeTest();
                }
                if (args[i] == "--qr-test")
                {
                    QrMatrix qr = QrCodeEncoder.Encode(i + 1 < args.Length ? args[i + 1] : "openpixel-deck://pair");
                    var json = new StringBuilder();
                    json.Append("{\"version\":").Append(qr.Version)
                        .Append(",\"mask\":").Append(qr.Mask)
                        .Append(",\"size\":").Append(qr.Size)
                        .Append(",\"rows\":[");
                    for (int y = 0; y < qr.Size; ++y)
                    {
                        if (y > 0) json.Append(',');
                        json.Append('"');
                        for (int x = 0; x < qr.Size; ++x) json.Append(qr.Modules[y, x] ? '1' : '0');
                        json.Append('"');
                    }
                    json.Append("]}");
                    Console.WriteLine(json.ToString());
                    return 0;
                }
                if (args[i] == "--notify" && i + 1 < args.Length)
                {
                    string extraText = (i + 2 < args.Length && !args[i + 2].StartsWith("--")) ? args[i + 2] : "";
                    string rel = $"/notify?title={Uri.EscapeDataString(args[i + 1])}&text={Uri.EscapeDataString(extraText)}";
                    ForwardCliLoopbackCommand(rel);
                    return 0;
                }
                if (args[i] == "--tile" && i + 1 < args.Length)
                {
                    string extraVal = (i + 2 < args.Length && !args[i + 2].StartsWith("--")) ? args[i + 2] : "";
                    string rel = $"/tile?title={Uri.EscapeDataString(args[i + 1])}&value={Uri.EscapeDataString(extraVal)}";
                    ForwardCliLoopbackCommand(rel);
                    return 0;
                }
            }

            // If launched from Downloads/Desktop as a standalone single-file EXE, automatically
            // install into %LOCALAPPDATA%\Programs\RustPixel, register Start Menu + Auto-Startup, and relaunch.
            if (WindowsAppInstaller.TryAutoInstallAndRelaunch(args))
                return 0;

            var state = GlobalAppState.Instance;
            ConfigManager.Load(state);
            WindowsSystemHooks.Initialize(state);

            // Explorer's Shift-only "Convert with RustPixel" verb hands us a file.
            // Try the already-running island before opening our own loopback port,
            // otherwise we would forward the request to ourselves.
            if (!string.IsNullOrWhiteSpace(startupConvertPath) &&
                TryForwardCliLoopbackCommand("/convert?path=" + Uri.EscapeDataString(startupConvertPath)))
            {
                return 0;
            }

            // Start loopback/deck listeners & sync startup registry in background so the notch shows immediately
            _ = Task.Run(() =>
            {
                try { ConfigManager.ApplyLaunchAtStartup(state.Settings.LaunchAtStartup); } catch { }
                try { if (!Dbg.Off("netservers")) LocalNetworkServers.Start(state); } catch { }
            });

            // The updater's apply script leaves this marker only after a clean copy.
            AutoUpdater.ShowInstalledUpdateNotice(state);

            // The widgets page pays a one-time font and path setup. Pay it now, before
            // the island appears, so the first switch to it is never slow.
            try { IslandTabsRenderer.WarmPageCache(state, PanelId.Widgets); } catch { }

            var mainForm = new IslandMainForm(forceOnboarding);
            if (!string.IsNullOrWhiteSpace(startupConvertPath))
            {
                string convertPath = startupConvertPath;
                mainForm.Shown += (_, __) => IslandMainForm.ShowConverterForPath(convertPath);
            }
            Application.Run(mainForm);

            LocalNetworkServers.Stop();
            ConfigManager.SaveAtomic(state);
            return 0;
        }

        private static bool TryForwardCliLoopbackCommand(string relativePathAndQuery)
        {
            var state = GlobalAppState.Instance;
            ConfigManager.Load(state);
            int port = state.Settings.LoopbackApiPort > 0 ? state.Settings.LoopbackApiPort : 47823;
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromMilliseconds(1500) };
                using var resp = http.GetAsync($"http://127.0.0.1:{port}{relativePathAndQuery}").GetAwaiter().GetResult();
                if (resp.IsSuccessStatusCode) return true;
            }
            catch { }
            return false;
        }

        private static void ForwardCliLoopbackCommand(string relativePathAndQuery)
        {
            if (TryForwardCliLoopbackCommand(relativePathAndQuery)) return;
            LocalNetworkServers.HandleLoopbackRequest(GlobalAppState.Instance, relativePathAndQuery, out _);
        }

        private static void LogRecoveredException(Exception ex)
        {
            if (ex == null) return;
            try { AuxiliaryWindows.RestoreWindowsNativeTaskbar(); } catch { }
            try
            {
                File.AppendAllText(ConfigManager.GetDiagnosticLogPath(),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] Recovered UI exception: {ex}\n");
            }
            catch { }
        }

    }
}
