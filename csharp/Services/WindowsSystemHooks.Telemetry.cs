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
        // 10 Hz Hardware Telemetry (PDH GPU, DWM FPS), Sensors & Muted-Mic Notice
        // ====================================================================
        private static void InitializePdhGpuCounter()
        {
            lock (TelemetryLock)
            {
                if (_pdhInitialized) return;
                _pdhInitialized = true;
                try
                {
                    if (PdhOpenQueryW(null, IntPtr.Zero, out IntPtr q) == 0 && q != IntPtr.Zero)
                    {
                        if (PdhAddEnglishCounterW(q, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out IntPtr c) == 0 && c != IntPtr.Zero)
                        {
                            PdhCollectQueryData(q);
                            _pdhQuery = q;
                            _pdhGpuCounter = c;
                        }
                        else
                        {
                            PdhCloseQuery(q);
                        }
                    }
                }
                catch { }
            }
        }

        private static bool TryReadRealGpuUtilization(out float gpuPct)
        {
            gpuPct = 0.0f;
            lock (TelemetryLock)
            {
                if (_pdhQuery == IntPtr.Zero || _pdhGpuCounter == IntPtr.Zero) return false;
                try
                {
                    if (PdhCollectQueryData(_pdhQuery) != 0) return false;
                    uint bufSize = 0;
                    uint itemCount = 0;
                    uint status = PdhGetFormattedCounterArrayW(_pdhGpuCounter, PDH_FMT_DOUBLE, ref bufSize, ref itemCount, IntPtr.Zero);
                    const uint PDH_MORE_DATA = 0x800007D2;
                    if (status != PDH_MORE_DATA && status != 0) return false;
                    if (bufSize == 0 || itemCount == 0) return false;

                    IntPtr buf = Marshal.AllocHGlobal((int)bufSize);
                    try
                    {
                        status = PdhGetFormattedCounterArrayW(_pdhGpuCounter, PDH_FMT_DOUBLE, ref bufSize, ref itemCount, buf);
                        if (status != 0 || itemCount == 0) return false;

                        var engineSums = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                        int itemSize = Marshal.SizeOf<PDH_FMT_COUNTERVALUE_ITEM_DOUBLE>();
                        int validSamples = 0;

                        for (uint i = 0; i < itemCount; ++i)
                        {
                            IntPtr itemPtr = IntPtr.Add(buf, (int)(i * itemSize));
                            var item = Marshal.PtrToStructure<PDH_FMT_COUNTERVALUE_ITEM_DOUBLE>(itemPtr);
                            if (item.FmtValue.CStatus != 0 && item.FmtValue.CStatus != 1) continue;
                            string name = item.szName != IntPtr.Zero ? (Marshal.PtrToStringUni(item.szName) ?? "") : "";
                            string bucket = ExtractGpuEngineBucket(name);
                            double val = Math.Max(0.0, item.FmtValue.doubleValue);
                            if (engineSums.TryGetValue(bucket, out double acc)) engineSums[bucket] = acc + val;
                            else engineSums[bucket] = val;
                            validSamples++;
                        }

                        if (validSamples == 0) return false;
                        double maxEngine = 0.0;
                        foreach (double sum in engineSums.Values)
                        {
                            if (sum > maxEngine) maxEngine = sum;
                        }
                        gpuPct = Math.Clamp((float)maxEngine, 0.0f, 100.0f);
                        return true;
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(buf);
                    }
                }
                catch { return false; }
            }
        }

        private static string ExtractGpuEngineBucket(string instanceName)
        {
            if (string.IsNullOrEmpty(instanceName)) return "default";
            int luidIdx = instanceName.IndexOf("luid_", StringComparison.OrdinalIgnoreCase);
            int engIdx = instanceName.IndexOf("engtype_", StringComparison.OrdinalIgnoreCase);
            string luidPart = luidIdx >= 0 ? instanceName.Substring(luidIdx, Math.Min(28, instanceName.Length - luidIdx)) : "luid0";
            string engPart = engIdx >= 0 ? instanceName.Substring(engIdx) : "eng";
            return luidPart + "|" + engPart;
        }

        private static void MeasureDwmFps(long nowMs, ref float fps, ref bool fpsAvailable)
        {
            try
            {
                var timing = new DWM_TIMING_INFO { cbSize = Marshal.SizeOf<DWM_TIMING_INFO>() };
                if (DwmGetCompositionTimingInfo(IntPtr.Zero, ref timing) != 0)
                {
                    fpsAvailable = false;
                    fps = 0.0f;
                    return;
                }

                if (_prevDwmTickMs == 0)
                {
                    _prevDwmFramesDisplayed = timing.cFramesDisplayed;
                    _prevDwmFramesPresented = timing.cFramesComplete;
                    _prevDwmTickMs = nowMs;
                    fpsAvailable = false;
                    fps = 0.0f;
                    return;
                }

                double dtSec = (nowMs - _prevDwmTickMs) / 1000.0;
                if (dtSec < 0.25) return;

                ulong dDisp = timing.cFramesDisplayed >= _prevDwmFramesDisplayed ? timing.cFramesDisplayed - _prevDwmFramesDisplayed : 0;
                ulong dPres = timing.cFramesComplete >= _prevDwmFramesPresented ? timing.cFramesComplete - _prevDwmFramesPresented : 0;
                ulong delta = dDisp > 0 ? dDisp : dPres;

                _prevDwmFramesDisplayed = timing.cFramesDisplayed;
                _prevDwmFramesPresented = timing.cFramesComplete;
                _prevDwmTickMs = nowMs;

                if (delta > 0)
                {
                    float measured = (float)(delta / dtSec);
                    if (measured >= 0.5f && measured <= 1000.0f)
                    {
                        fps = MathF.Round(measured * 10.0f) / 10.0f;
                        fpsAvailable = true;
                        _lastDwmProgressMs = nowMs;
                        return;
                    }
                }

                if (_lastDwmProgressMs == 0 || (nowMs - _lastDwmProgressMs) > 1500)
                {
                    fpsAvailable = false;
                    fps = 0.0f;
                }
            }
            catch
            {
                fpsAvailable = false;
                fps = 0.0f;
            }
        }

        // A game in the user's gaming allow list always counts as a game. The defaults
        // already cover the common titles, including Minecraft's javaw.exe.
        private static readonly HashSet<string> BuiltInGameExes = new(StringComparer.OrdinalIgnoreCase)
        {
            "minecraft.windows.exe", "robloxplayerbeta.exe", "cs2.exe", "csgo.exe",
            "valorant-win64-shipping.exe", "fortniteclient-win64-shipping.exe", "r5apex.exe",
            "gta5.exe", "gtav.exe", "overwatch.exe", "league of legends.exe", "dota2.exe",
            "rocketleague.exe", "eldenring.exe", "cyberpunk2077.exe", "terraria.exe",
            "geometrydash.exe", "osu!.exe", "genshinimpact.exe", "starrail.exe",
            "destiny2.exe", "cod.exe", "modernwarfare.exe", "helldivers2.exe",
            "baldursgate3.exe", "bg3.exe", "bg3_dx11.exe", "marvel-win64-shipping.exe",
            "deadbydaylight-win64-shipping.exe", "rustclient.exe", "tarkov.exe",
            "escapefromtarkov.exe", "warframe.x64.exe", "pubg.exe", "tslgame.exe"
        };

        // Strict game decision. True only for a known game exe (built-in list, the
        // user's allow list, Minecraft under javaw) or for a real fullscreen
        // exclusive 3D surface that covers the whole monitor. When the app is not
        // a known game and Windows does not report exclusive D3D fullscreen, the
        // answer is "no game". A browser, Explorer, a chat app or Office therefore
        // never counts, and neither does an app the user marked "not a game".
        public static bool DecideFullscreenGame(
            GlobalAppState state, string exeName, IntPtr hwnd,
            bool exclusiveD3dFullscreen, bool coversFullMonitor, bool zoomed)
        {
            if (IsGameBlocked(state, exeName)) return false;
            if (IsKnownNonGameDesktopApp(exeName)) return false;
            // A known game exe is a game in any window state.
            if (IsKnownGameWindow(state, exeName, hwnd)) return true;
            // An unknown app counts only as real fullscreen exclusive 3D.
            return exclusiveD3dFullscreen && coversFullMonitor && !zoomed;
        }

        // True when the user marked this app as "not a game".
        public static bool IsGameBlocked(GlobalAppState state, string appName)
        {
            if (state == null || string.IsNullOrWhiteSpace(appName)) return false;
            string exe = Path.GetFileName(appName.Trim());
            lock (state.SyncRoot)
            {
                var rules = state.Settings.GameRulesBlockList;
                if (rules == null) return false;
                foreach (string rule in rules)
                {
                    if (string.IsNullOrWhiteSpace(rule)) continue;
                    if (string.Equals(Path.GetFileName(rule.Trim()), exe, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            return false;
        }

        // The app that has focus now, as "<name>.exe". The settings action uses it
        // to mark the app in front as "not a game".
        public static string GetForegroundExeName()
        {
            IntPtr hwnd = Win32Layered.GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return "";
            Win32Layered.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return "";
            try
            {
                using var proc = Process.GetProcessById((int)pid);
                return proc.ProcessName + ".exe";
            }
            catch { return ""; }
        }

        public static bool IsKnownGameWindow(GlobalAppState state, string exeName, IntPtr hwnd)
        {
            if (IsGameBlocked(state, exeName)) return false;
            // A Java app is only a game when its title names a game launcher, because
            // the default allow list names javaw.exe for Minecraft.
            if (IsGameAllowlisted(state, exeName) &&
                !Path.GetFileName(exeName.Trim()).Equals("javaw.exe", StringComparison.OrdinalIgnoreCase) &&
                !Path.GetFileName(exeName.Trim()).Equals("java.exe", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.IsNullOrWhiteSpace(exeName)) return false;
            string exe = Path.GetFileName(exeName.Trim());
            if (BuiltInGameExes.Contains(exe)) return true;

            // Minecraft Java / Lunar / Badlion / Feather / Prism run under javaw.exe or java.exe
            if (exe.Equals("javaw.exe", StringComparison.OrdinalIgnoreCase) ||
                exe.Equals("java.exe", StringComparison.OrdinalIgnoreCase))
            {
                if (hwnd != IntPtr.Zero)
                {
                    var sb = new StringBuilder(160);
                    if (GetWindowTextW(hwnd, sb, sb.Capacity) > 0)
                    {
                        string title = sb.ToString();
                        if (title.Contains("Minecraft", StringComparison.OrdinalIgnoreCase) ||
                            title.Contains("Lunar Client", StringComparison.OrdinalIgnoreCase) ||
                            title.Contains("Badlion", StringComparison.OrdinalIgnoreCase) ||
                            title.Contains("Feather", StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                }
            }
            return false;
        }

        public static bool IsGameAllowlisted(GlobalAppState state, string appName)
        {
            if (string.IsNullOrWhiteSpace(appName)) return false;
            string exe = Path.GetFileName(appName.Trim());
            lock (state.SyncRoot)
            {
                var rules = state.Settings.GameRulesAllowList;
                if (rules == null) return false;
                foreach (string rule in rules)
                {
                    if (string.IsNullOrWhiteSpace(rule)) continue;
                    if (string.Equals(Path.GetFileName(rule.Trim()), exe, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            return false;
        }

        private static void ResetPresentFps()
        {
            lock (PresentFpsLock)
            {
                if (_presentFpsPid == 0 && _presentFpsProcess == IntPtr.Zero) return;
                if (_presentFpsProcess != IntPtr.Zero)
                {
                    try { CloseHandle(_presentFpsProcess); } catch { }
                    _presentFpsProcess = IntPtr.Zero;
                }
                _presentFpsPid = 0;
                _presentFpsTickMs = 0;
                _presentFpsLastProgressMs = 0;
                _presentFpsFrames = 0;
                _presentFpsValue = 0.0f;
                _presentFpsAvailable = false;
                PresentQueryInvalid.Clear();
            }
        }

        // Real FPS: the kernel's per-process VidPn-source present count. This advances
        // for D3D, OpenGL and Vulkan presents even when DWM composition is bypassed by
        // exclusive fullscreen / independent flip (where DWM's own counters stay at 0).
        private static bool MeasurePresentFps(int pid, long nowMs, ref float fps, ref bool available)
        {
            if (pid <= 0) return false;
            lock (PresentFpsLock)
            {
                if (_presentFpsPid != (uint)pid || _presentFpsProcess == IntPtr.Zero)
                {
                    if (_presentFpsProcess != IntPtr.Zero)
                    {
                        try { CloseHandle(_presentFpsProcess); } catch { }
                        _presentFpsProcess = IntPtr.Zero;
                    }
                    _presentFpsProcess = OpenProcess(0x0400 /* PROCESS_QUERY_INFORMATION */, false, pid);
                    if (_presentFpsProcess == IntPtr.Zero) return false;
                    _presentFpsPid = (uint)pid;
                    _presentFpsTickMs = 0;
                    _presentFpsLastProgressMs = 0;
                    _presentFpsFrames = 0;
                    _presentFpsValue = 0.0f;
                    _presentFpsAvailable = false;
                    PresentQueryInvalid.Clear();
                }

                var luids = GetAdapterLuids(nowMs);
                if (luids.Count == 0) return false;

                ulong total = 0;
                int validSources = 0;
                foreach (LUID luid in luids)
                {
                    for (int source = 0; source < 4; source++)
                    {
                        string key = luid.HighPart.ToString("X8") + ":" + luid.LowPart.ToString("X8") + ":" + source;
                        if (PresentQueryInvalid.Contains(key)) continue;
                        if (QueryPresentFrames(luid, source, _presentFpsProcess, out uint frames) != 0)
                        {
                            PresentQueryInvalid.Add(key);
                            continue;
                        }
                        validSources++;
                        total += frames;
                    }
                }
                if (validSources == 0) return false;

                if (_presentFpsTickMs == 0)
                {
                    _presentFpsTickMs = nowMs;
                    _presentFpsFrames = total;
                    fps = _presentFpsValue;
                    available = _presentFpsAvailable;
                    return true;
                }

                double dtSec = (nowMs - _presentFpsTickMs) / 1000.0;
                if (dtSec >= 0.25)
                {
                    ulong delta = total >= _presentFpsFrames ? total - _presentFpsFrames : 0;
                    _presentFpsFrames = total;
                    _presentFpsTickMs = nowMs;

                    if (delta > 0)
                    {
                        float measured = (float)(delta / dtSec);
                        if (measured >= 0.5f && measured <= 2000.0f)
                        {
                            _presentFpsValue = _presentFpsValue <= 0.0f
                                ? measured
                                : _presentFpsValue * 0.6f + measured * 0.4f;
                            _presentFpsAvailable = true;
                            _presentFpsLastProgressMs = nowMs;
                        }
                    }
                    else if (_presentFpsLastProgressMs > 0 && nowMs - _presentFpsLastProgressMs > 2000)
                    {
                        // A paused/loading game stops presenting: show "--", never a stale number.
                        _presentFpsAvailable = false;
                    }
                }

                fps = _presentFpsValue;
                available = _presentFpsAvailable;
                return true;
            }
        }

        private static int QueryPresentFrames(LUID luid, int sourceId, IntPtr hProcess, out uint frames)
        {
            byte[] buf = PresentStatsBuffer;
            // D3DKMT_QUERYSTATISTICS is a versioned, partly reserved struct. Writing the
            // source id at every possible 4-byte offset keeps the query valid wherever
            // this Windows build keeps QueryProcessVidPnSource.VidPnSourceId, without
            // depending on a private copy of the struct definition.
            uint source = (uint)sourceId;
            for (int off = 20; off + 4 <= buf.Length; off += 4)
                BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(off), source);
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0), 8); // D3DKMT_QUERYSTATISTICS_PROCESS_VIDPNSOURCE
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4), luid.LowPart);
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(8), luid.HighPart);
            // hProcess sits at 16 in the natural layout and at 12 in the packed one;
            // writing both keeps this working across the two ABIs.
            ulong handle = (ulong)hProcess.ToInt64();
            BinaryPrimitives.WriteUInt64LittleEndian(buf.AsSpan(12), handle);
            BinaryPrimitives.WriteUInt64LittleEndian(buf.AsSpan(16), handle);
            int status = D3DKMTQueryStatistics(buf);
            // ProcessVidPnSourceInformation.Frame is the first field of the result union.
            frames = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(24));
            return status;
        }

        private static List<LUID> GetAdapterLuids(long nowMs)
        {
            if (AdapterLuids.Count > 0 && nowMs - _adapterLuidsTickMs < 60000) return AdapterLuids;

            var found = new List<LUID>();
            IntPtr factory = IntPtr.Zero;
            try
            {
                Guid iid = new("770aae78-f26f-4dba-a829-253c83d1b387"); // IDXGIFactory1
                if (CreateDXGIFactory1(ref iid, out factory) == 0 && factory != IntPtr.Zero)
                {
                    var enumAdapters = GetComInterfaceDelegate<EnumAdapters1Delegate>(factory, 12);
                    for (uint i = 0; i < 16; i++)
                    {
                        if (enumAdapters(factory, i, out IntPtr adapter) != 0 || adapter == IntPtr.Zero) break;
                        try
                        {
                            IntPtr desc = Marshal.AllocHGlobal(512);
                            try
                            {
                                if (GetComInterfaceDelegate<GetDesc1Delegate>(adapter, 10)(adapter, desc) == 0)
                                {
                                    var info = Marshal.PtrToStructure<DXGI_ADAPTER_DESC1>(desc);
                                    // Skip the Basic Render / software adapter; it never drives a game.
                                    if ((info.Flags & 2u) == 0) found.Add(info.AdapterLuid);
                                }
                            }
                            finally { Marshal.FreeHGlobal(desc); }
                        }
                        finally { ReleaseComPointer(adapter); }
                    }
                }
            }
            catch { }
            finally { if (factory != IntPtr.Zero) ReleaseComPointer(factory); }

            if (found.Count > 0)
            {
                AdapterLuids.Clear();
                AdapterLuids.AddRange(found);
                _adapterLuidsTickMs = nowMs;
                // A display change can make a previously rejected source valid again.
                PresentQueryInvalid.Clear();
            }
            return AdapterLuids;
        }

        private static T GetComInterfaceDelegate<T>(IntPtr obj, int vtableIndex) where T : Delegate
        {
            IntPtr vtable = Marshal.ReadIntPtr(obj);
            IntPtr fn = Marshal.ReadIntPtr(vtable, vtableIndex * IntPtr.Size);
            return Marshal.GetDelegateForFunctionPointer<T>(fn);
        }

        private static void ReleaseComPointer(IntPtr obj)
        {
            try { GetComInterfaceDelegate<ReleaseDelegate>(obj, 2)(obj); } catch { }
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);

        // WDA_EXCLUDEFROMCAPTURE (Windows 10 2004 and later): the window is left
        // out of every screen copy, so the glass can read the real desktop without
        // seeing the island itself.
        private const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;

        public static bool ExcludeFromCapture(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            try
            {
                if (!SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE)) return false;
                SkiaLiquidGlass.CaptureExclusionOk = true;
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// Hides every window of this app from screen capture, then switches the
        /// backdrop to a single copy of the screen. If the OS refuses, the backdrop
        /// keeps the per-window pictures, which already skip our own windows.
        /// </summary>
        public static void ExcludeOwnWindowsFromCapture()
        {
            try
            {
                foreach (System.Windows.Forms.Form form in System.Windows.Forms.Application.OpenForms)
                {
                    try
                    {
                        if (form != null && form.IsHandleCreated) ExcludeFromCapture(form.Handle);
                    }
                    catch { }
                }
            }
            catch { }
            // Never enable desktop BitBlt ScreenCopy for the notch: Windows does not reliably exclude
            // layered windows from BitBlt, which caused the notch to capture and re-blur itself
            // (runaway lighting feedback loop + ghosting outgoing tabs like Music -> Browser).
            SkiaLiquidGlass.ScreenCopyEnabled = false;
        }

        // Which parts of the sensor tick are on screen right now. A part that is
        // not on screen is not measured: the audio meter, the network counters and
        // the privacy dots are the expensive parts, and none of them is visible on
        // a still island.
        public static bool WantMicMeter;
        public static bool WantNetwork;
        public static bool WantCapabilityProbe;
        public static long PowerReadCount, CapabilityProbeCount, NetReadCount, MicMeterCount;
        private static long _lastPowerReadMs;
        private static bool _powerCacheValid;
        private static System.Windows.Forms.PowerStatus _powerCache;

        public static void Tick10HzTelemetryAndSensors(GlobalAppState state)
        {
            IslandMainForm.TagJobThread("telemetry");
            long nowMs = ConfigManager.GetTickMs();

            // Keep audio baseline & quick toggles in sync even if callbacks miss
            // anything. These are COM/device reads, so they run at 1 Hz while the
            // cheap local sensors still run at the caller's tick rate.
            if (nowMs - _lastAudioSyncMs >= 1000)
            {
                _lastAudioSyncMs = nowMs;
                if (!CoreAudioInterop.HasActiveVolumeCallback) SyncSystemAudioState(state, allowPopup: true);
                SyncSystemTogglesIfChanged(state);
            }

            // Refresh brightness in the background if target MonitorIndex changed or periodically every 5s
            // (dropped if a slider write is in flight so UI never stalls and slider never snaps back).
            int curMonIdx;
            lock (state.SyncRoot) curMonIdx = state.Settings.MonitorIndex;
            if ((curMonIdx != _lastBrightnessMonitorIndex || (nowMs - _lastBrightnessRefreshMs) >= 5000) &&
                !IsRecentSelfBrightnessWrite())
            {
                _lastBrightnessMonitorIndex = curMonIdx;
                _lastBrightnessRefreshMs = nowMs;
                _ = Task.Run(() =>
                {
                    try
                    {
                        if (IsRecentSelfBrightnessWrite()) return;
                        if (ReadMonitorBrightnessLevel(state, out float br) && !IsRecentSelfBrightnessWrite())
                        {
                            lock (state.SyncRoot)
                            {
                                state.MonitorBrightness = br;
                                state.BrightnessSupported = true;
                            }
                        }
                    }
                    catch { }
                });
            }

            // 1. Check Caps / Num / Scroll Lock changes (suppressed over fullscreen games)
            CheckLockKey(state, 0x14, ref _prevCapsState, "Caps Lock");
            CheckLockKey(state, 0x90, ref _prevNumState, "Num Lock");
            CheckLockKey(state, 0x91, ref _prevScrollState, "Scroll Lock");

            // 1b. Hardware volume keys at 0%/100% don't always trigger CoreAudio OnNotify;
            // still raise the island volume popup and keep the native Windows OSD suppressed.
            if (((GetAsyncKeyState(0xAE) & 1) != 0) || ((GetAsyncKeyState(0xAF) & 1) != 0) || ((GetAsyncKeyState(0xAD) & 1) != 0))
            {
                lock (state.SyncRoot)
                {
                    if (state.Settings.VolumeInIsland && !state.IslandOpen && !state.IslandHidden)
                    {
                        ShowVolumeToastLocked(state, state.MasterVolume, state.MasterOutputMuted);
                    }
                }
                NotifyUiWake();
            }
            NativeOsd.SyncSuppression(state);

            // 2. Real CPU Utilization
            float cpuPct = state.Telemetry.CpuPercent;
            if (GetSystemTimes(out FILETIME idleFt, out FILETIME kernelFt, out FILETIME userFt))
            {
                ulong idle = ToUInt64(idleFt);
                ulong kernel = ToUInt64(kernelFt);
                ulong user = ToUInt64(userFt);
                ulong total = (kernel - _prevKernelTime) + (user - _prevUserTime);
                ulong idleDiff = idle - _prevIdleTime;
                if (total > 0)
                {
                    float busy = (float)(total - idleDiff) * 100.0f / total;
                    cpuPct = cpuPct * 0.6f + Math.Clamp(busy, 0.0f, 100.0f) * 0.4f;
                }
                _prevIdleTime = idle;
                _prevKernelTime = kernel;
                _prevUserTime = user;
            }

            // 2b. Real GPU Engine Utilization (PDH) — throttled to 2 Hz, NEVER fabricated from CPU%
            float gpuPct = state.Telemetry.GpuPercent;
            bool gpuAvail = state.Telemetry.GpuPercentAvailable;
            if (nowMs - _lastGpuPollMs >= 1000)
            {
                _lastGpuPollMs = nowMs;
                if (TryReadRealGpuUtilization(out float realGpu))
                {
                    gpuPct = realGpu;
                    gpuAvail = true;
                }
                else
                {
                    gpuPct = 0.0f;
                    gpuAvail = false;
                }
            }

            // 2c. FPS is measured after fullscreen detection, from the foreground
            // game's real display presents (see 5c below).
            float fpsVal = state.Telemetry.Fps;
            bool fpsAvail = state.Telemetry.FpsAvailable;

            // 3. Real RAM, Disk & Battery
            var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            GlobalMemoryStatusEx(ref mem);

            // DriveInfo is a real disk query; sampling it 10x/sec showed up in the
            // idle CPU measurement, so it refreshes every 2 s instead.
            float diskPct = _lastDiskPct;
            if (nowMs - _lastDiskSampleMs >= 2000)
            {
                _lastDiskSampleMs = nowMs;
                try
                {
                    var drive = new DriveInfo("C");
                    if (drive.IsReady && drive.TotalSize > 0)
                    {
                        diskPct = (float)(drive.TotalSize - drive.AvailableFreeSpace) * 100.0f / drive.TotalSize;
                        _lastDiskPct = diskPct;
                    }
                }
                catch { }
            }

            // Power status is a device read that changes about once a minute. Asking
            // for it twice a second costs a device call for nothing.
            if (!_powerCacheValid || nowMs - _lastPowerReadMs >= 60000)
            {
                try { _powerCache = SystemInformation.PowerStatus; _powerCacheValid = true; } catch { }
                _lastPowerReadMs = nowMs;
                ++PowerReadCount;
            }
            var pwr = _powerCache;

            // 4. Real Network Throughput
            float downKbps = state.Telemetry.NetDownKbps;
            float upKbps = state.Telemetry.NetUpKbps;
            if (WantNetwork && nowMs - _prevNetTickMs >= 1000)
            {
                try
                {
                    ++NetReadCount;
                    long inTotal = 0, outTotal = 0;
                    foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                    {
                        if (ni.OperationalStatus == OperationalStatus.Up &&
                            ni.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                        {
                            var stats = ni.GetIPv4Statistics();
                            inTotal += stats.BytesReceived;
                            outTotal += stats.BytesSent;
                        }
                    }
                    if (_prevNetTickMs > 0 && inTotal >= _prevNetInBytes && outTotal >= _prevNetOutBytes)
                    {
                        float dtSec = Math.Max(0.1f, (nowMs - _prevNetTickMs) / 1000.0f);
                        downKbps = ((inTotal - _prevNetInBytes) * 8.0f / 1000.0f) / dtSec;
                        upKbps = ((outTotal - _prevNetOutBytes) * 8.0f / 1000.0f) / dtSec;
                    }
                    _prevNetInBytes = inTotal;
                    _prevNetOutBytes = outTotal;
                    _prevNetTickMs = nowMs;
                }
                catch { }
            }

            // 5. Fullscreen Game & Aiming Cursor Lock Detection (/support Section 7)
            var ci = new Win32Layered.CURSORINFO { cbSize = Marshal.SizeOf<Win32Layered.CURSORINFO>() };
            bool cursorShowing = true;
            if (Win32Layered.GetCursorInfo(ref ci))
            {
                cursorShowing = (ci.flags & Win32Layered.CURSOR_SHOWING) != 0;
            }

            bool isFullscreen = false;
            bool isForegroundMaximized = false;
            bool foregroundIsDesktop = false;
            bool desktopForeground = true;
            string fgExe = "";
            uint fgPid = 0;
            IntPtr fgWnd = Win32Layered.GetForegroundWindow();
            if (fgWnd != _lastGlassFgHwnd)
            {
                // A different app is in front: the glass must follow it at once.
                _lastGlassFgHwnd = fgWnd;
                lock (state.SyncRoot) state.GlassDirty = true;
            }

            Screen[] allScreens = Screen.AllScreens;
            int monIdx = (state.Settings.FollowActiveMonitor && state.ActiveFollowMonitorIndex >= 0)
                ? state.ActiveFollowMonitorIndex
                : state.Settings.MonitorIndex;
            Screen notchScreen = (allScreens != null && allScreens.Length > 0)
                ? allScreens[Math.Clamp(monIdx, 0, allScreens.Length - 1)]
                : Screen.PrimaryScreen;
            Rectangle notchBounds = notchScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);

            if (fgWnd != IntPtr.Zero &&
                Win32Layered.IsWindowVisible(fgWnd) &&
                !IsIconic(fgWnd) &&
                Win32Layered.GetWindowRect(fgWnd, out var wrc))
            {
                // Ignore DWM-cloaked (invisible Win11/UWP background) windows
                const int DWMWA_CLOAKED = 14;
                bool isCloaked = DwmGetWindowAttribute(fgWnd, DWMWA_CLOAKED, out int cloakedVal, sizeof(int)) == 0 && cloakedVal != 0;

                Win32Layered.GetWindowThreadProcessId(fgWnd, out fgPid);
                bool isOwnProcess = fgPid == (uint)Environment.ProcessId;
                try
                {
                    using var proc = Process.GetProcessById((int)fgPid);
                    fgExe = proc.ProcessName + ".exe";
                }
                catch { }

                var clsSb = new StringBuilder(64);
                Win32Layered.GetClassNameW(fgWnd, clsSb, clsSb.Capacity);
                string fgClass = clsSb.ToString();
                foregroundIsDesktop = fgClass == "Progman" || fgClass == "WorkerW";

                bool isDesktopContextMenu =
                    fgClass == "#32768" ||
                    fgClass == "Xaml_WindowedPopupClass" ||
                    fgClass == "SysShadow" ||
                    fgClass == "DropDown";

                bool isDesktopOrShellClass =
                    fgClass == "Progman" ||
                    fgClass == "WorkerW" ||
                    fgClass == "Shell_TrayWnd" ||
                    fgClass == "Shell_SecondaryTrayWnd" ||
                    fgClass == "NotifyIconOverflowWindow" ||
                    fgClass == "Windows.UI.Core.CoreWindow" ||
                    fgClass == "ForegroundStaging" ||
                    fgClass == "Shell_InputSwitchTopLevelWindow" ||
                    fgClass == "TaskListThumbnailWnd" ||
                    fgClass == "MultitaskingViewFrame" ||
                    fgClass == "tooltips_class32" ||
                    fgClass == "Xaml_WindowedPopupClass" ||
                    fgClass == "#32768" ||
                    fgClass == "ApplicationManager_DesktopShellWindow";

                // For explorer.exe, only real File Explorer windows (CabinetWClass / ExploreWClass) count as open apps
                bool isExplorerDesktop =
                    fgExe.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase) &&
                    fgClass != "CabinetWClass" &&
                    fgClass != "ExploreWClass";

                bool isExcludedShell =
                    isCloaked ||
                    isOwnProcess ||
                    isDesktopOrShellClass ||
                    isDesktopContextMenu ||
                    isExplorerDesktop ||
                    fgExe.Equals("RustPixel.exe", StringComparison.OrdinalIgnoreCase) ||
                    fgExe.Equals("SearchHost.exe", StringComparison.OrdinalIgnoreCase) ||
                    fgExe.Equals("ShellExperienceHost.exe", StringComparison.OrdinalIgnoreCase) ||
                    fgExe.Equals("StartMenuExperienceHost.exe", StringComparison.OrdinalIgnoreCase) ||
                    fgExe.Equals("LockApp.exe", StringComparison.OrdinalIgnoreCase) ||
                    fgExe.Equals("TextInputHost.exe", StringComparison.OrdinalIgnoreCase) ||
                    IsScreenCaptureToolName(fgExe);

                if (foregroundIsDesktop)
                {
                    _lastRealFgWasDesktop = true;
                    desktopForeground = true;
                }
                else if (isOwnProcess || isDesktopContextMenu || isExplorerDesktop ||
                         fgClass == "Shell_TrayWnd" || fgClass == "Shell_SecondaryTrayWnd" ||
                         fgExe.Equals("RustPixel.exe", StringComparison.OrdinalIgnoreCase))
                {
                    // Interacting with the notch itself, the taskbar, or right-clicking the desktop
                    // preserves whether the user is on the Home Screen vs over an app window.
                    desktopForeground = _lastRealFgWasDesktop;
                }
                else if (!isExcludedShell)
                {
                    _lastRealFgWasDesktop = false;
                    desktopForeground = false;
                }
                else
                {
                    desktopForeground = _lastRealFgWasDesktop;
                }

                if (!isExcludedShell)
                {
                    Screen fgScreen = Screen.FromHandle(fgWnd);
                    bool sameMonitor = fgScreen == null || notchScreen == null ||
                                       string.Equals(fgScreen.DeviceName, notchScreen.DeviceName, StringComparison.OrdinalIgnoreCase);

                    int winW = wrc.right - wrc.left;
                    int winH = wrc.bottom - wrc.top;
                    var winRect = new Rectangle(wrc.left, wrc.top, Math.Max(0, winW), Math.Max(0, winH));
                    Rectangle overlap = Rectangle.Intersect(winRect, notchBounds);
                    long notchArea = Math.Max(1L, (long)notchBounds.Width * notchBounds.Height);
                    long overlapArea = (long)overlap.Width * overlap.Height;
                    bool onNotchMonitor = sameMonitor || overlapArea >= (long)(notchArea * 0.25);

                    if (onNotchMonitor)
                    {
                        Rectangle scr = fgScreen?.Bounds ?? notchBounds;
                        bool coversFullMonitor =
                            wrc.left <= scr.Left + 4 && wrc.top <= scr.Top + 4 &&
                            wrc.right >= scr.Right - 4 && wrc.bottom >= scr.Bottom - 4;

                        // Check Windows shell notification state:
                        // qState == 3 (QUNS_RUNNING_D3D_FULL_SCREEN) is a true exclusive D3D fullscreen game/app.
                        // Do NOT treat qState == 2 (QUNS_BUSY) as fullscreen because Windows sets QUNS_BUSY
                        // for ordinary maximized apps (Files, Chrome, VS Code) whenever the taskbar is hidden!
                        bool qunsD3dFullscreen = false;
                        try
                        {
                            if (SHQueryUserNotificationState(out int qState) == 0 && qState == 3)
                                qunsD3dFullscreen = true;
                        }
                        catch { }

                        bool zoomed = IsZoomed(fgWnd);

                        // Fullscreen alone is NOT a game: Files, browsers, chat, media players and
                        // editors also cover the whole monitor when maximized with a hidden taskbar.
                        // Known games (including windowed-maximized Minecraft!) always activate Game Mode.
                        // Strict game rule: a known game exe, or a real exclusive 3D
                        // surface. See DecideFullscreenGame.
                        bool knownNonGame = IsKnownNonGameDesktopApp(fgExe) || IsGameBlocked(state, fgExe);
                        bool fullscreenShape = qunsD3dFullscreen || (coversFullMonitor && !zoomed);
                        if (!knownNonGame && DecideFullscreenGame(state, fgExe, fgWnd, qunsD3dFullscreen, coversFullMonitor, zoomed))
                        {
                            isFullscreen = true;
                        }
                        if (fullscreenShape || isFullscreen)
                        {
                            lock (state.SyncRoot) state.IsAnyFullscreenApp = true;
                        }
                        else
                        {
                            lock (state.SyncRoot) state.IsAnyFullscreenApp = false;
                        }

                        bool touchesNotchTop = wrc.top <= scr.Top + 48 && winW >= (int)(scr.Width * 0.70f);
                        isForegroundMaximized = zoomed && touchesNotchTop;
                    }
                }
                else
                {
                    lock (state.SyncRoot) state.IsAnyFullscreenApp = false;
                }
            }
            else
            {
                lock (state.SyncRoot) state.IsAnyFullscreenApp = false;
            }

            // If foreground is on another monitor, or is Start Menu / Search / Windows Taskbar / RustPixel Taskbar,
            // preserve auto-hide whenever a visible maximized app is still covering the notch's monitor!
            if (!isForegroundMaximized && !desktopForeground)
            {
                isForegroundMaximized = HasMaximizedWindowOnMonitor(notchBounds, (uint)Environment.ProcessId);
            }

            // 5b. Fullscreen latch: only hold while a shell flyout/Start menu is briefly above
            // a true fullscreen game. Switching to the desktop, closing/minimising, or focusing any
            // different real app window immediately clears the latch so the notch never gets stuck.
            if (isFullscreen)
            {
                _fullscreenLatchHwnd = fgWnd;
            }
            else if (_fullscreenLatchHwnd != IntPtr.Zero)
            {
                bool fgIsDifferentRealApp = fgWnd != IntPtr.Zero && fgWnd != _fullscreenLatchHwnd && !desktopForeground &&
                    !fgExe.Equals("RustPixel.exe", StringComparison.OrdinalIgnoreCase) &&
                    !fgExe.Equals("SearchHost.exe", StringComparison.OrdinalIgnoreCase) &&
                    !fgExe.Equals("StartMenuExperienceHost.exe", StringComparison.OrdinalIgnoreCase) &&
                    !fgExe.Equals("ShellExperienceHost.exe", StringComparison.OrdinalIgnoreCase);

                bool latchStillFullscreen = false;
                if (!fgIsDifferentRealApp && !foregroundIsDesktop && !desktopForeground)
                {
                    try
                    {
                        if (Win32Layered.IsWindow(_fullscreenLatchHwnd) &&
                            Win32Layered.IsWindowVisible(_fullscreenLatchHwnd) &&
                            !IsIconic(_fullscreenLatchHwnd) &&
                            Win32Layered.GetWindowRect(_fullscreenLatchHwnd, out var lrc))
                        {
                            Rectangle lsb = Screen.FromHandle(_fullscreenLatchHwnd).Bounds;
                            latchStillFullscreen =
                                lrc.left <= lsb.Left + 4 && lrc.top <= lsb.Top + 4 &&
                                lrc.right >= lsb.Right - 4 && lrc.bottom >= lsb.Bottom - 4;
                        }
                    }
                    catch { latchStillFullscreen = false; }
                }

                if (foregroundIsDesktop || desktopForeground || fgIsDifferentRealApp || !latchStillFullscreen)
                {
                    _fullscreenLatchHwnd = IntPtr.Zero;
                }
                else
                {
                    isFullscreen = true;
                }
            }

            // 5c. Real FPS from the foreground game's display presents. The latch window
            // keeps the game as the measurement target while the Start menu is above it.
            if (isFullscreen)
            {
                IntPtr gameWnd = _fullscreenLatchHwnd != IntPtr.Zero ? _fullscreenLatchHwnd : fgWnd;
                if (gameWnd != IntPtr.Zero) Win32Layered.GetWindowThreadProcessId(gameWnd, out fgPid);

                bool measured = false;
                try { measured = MeasurePresentFps((int)fgPid, nowMs, ref fpsVal, ref fpsAvail); }
                catch { measured = false; }
                if (!measured) MeasureDwmFps(nowMs, ref fpsVal, ref fpsAvail);
            }
            else
            {
                ResetPresentFps();
                fpsVal = 0.0f;
                fpsAvail = false;
            }

            // 6. Privacy Sensor Dots (Win32 NonPackaged + UWP Packaged across Mic, Camera,
            // Screen Capture). These are WinRT capability queries; they only run while a
            // surface that draws the dots is open.
            string micApp = state.Sensors.MicAppName;
            string camApp = state.Sensors.CamAppName;
            string scrApp = state.Sensors.ScreenAppName;
            if (WantCapabilityProbe)
            {
                ++CapabilityProbeCount;
                micApp = QueryActiveCapabilityApp(state, "microphone");
                camApp = QueryActiveCapabilityApp(state, "webcam");
                scrApp = QueryActiveCapabilityApp(state, "graphicsCaptureWithoutBorder");
                if (string.IsNullOrEmpty(scrApp)) scrApp = QueryActiveCapabilityApp(state, "graphicsCaptureProgrammatic");
            }

            // 7. Real Mic Peak Level via CoreAudio IAudioMeterInformation. Reading the
            // capture endpoint keeps the audio engine awake, so it is read only while a
            // level meter is on screen.
            float micPeak = state.MicPeakLevel;
            if (WantMicMeter)
            {
                ++MicMeterCount;
                micPeak = state.GlobalMicMuted ? 0.0f : CoreAudioInterop.TryGetCapturePeakLevel();
            }

            lock (state.SyncRoot)
            {
                state.Telemetry.CpuPercent = Math.Clamp(cpuPct, 0.0f, 100.0f);
                state.Telemetry.CpuTempAvailable = false; // Zero fake motherboard temps on desktops!
                state.Telemetry.GpuTempAvailable = false;
                state.Telemetry.GpuPercent = Math.Clamp(gpuPct, 0.0f, 100.0f);
                state.Telemetry.GpuPercentAvailable = gpuAvail;
                state.Telemetry.Fps = fpsVal;
                state.Telemetry.FpsAvailable = fpsAvail;
                state.Telemetry.RamPercent = Math.Clamp((float)mem.dwMemoryLoad, 0.0f, 100.0f);
                state.Telemetry.StoragePercent = diskPct;
                state.Telemetry.NetDownKbps = downKbps;
                state.Telemetry.NetUpKbps = upKbps;
                bool prevCharging = state.Telemetry.IsCharging;
                bool hadBatteryBaseline = _chargingBaselineInitialized;
                int battPct = Math.Clamp((int)MathF.Round(pwr.BatteryLifePercent * 100.0f), 0, 100);
                bool nowCharging = pwr.PowerLineStatus == PowerLineStatus.Online;
                state.Telemetry.BatteryPercent = battPct;
                state.Telemetry.HasBattery = HasBattery;
                state.Telemetry.IsCharging = nowCharging;
                _chargingBaselineInitialized = true;
                if (hadBatteryBaseline && state.Telemetry.HasBattery && !prevCharging && nowCharging)
                {
                    state.ToastPopupType = TopPopupType.Charging;
                    state.ToastTitle = $"{battPct}%";
                    state.ToastSubtitle = "Charging";
                    state.ToastProgress01 = battPct / 100.0f;
                    state.ToastAccent = Color.FromArgb(255, 48, 209, 88);
                    state.ToastIsReminder = false;
                    state.ToastStartMs = nowMs;
                    state.ToastExpireMs = nowMs + 3200;
                    state.ToastActive = true;
                    RequestUiWake();
                }

                state.MicPeakLevel = micPeak;

                bool fgChanged = state.IsFullscreenGameActive != isFullscreen ||
                                 state.IsForegroundMaximized != isForegroundMaximized ||
                                 state.IsDesktopForeground != desktopForeground;

                state.IsFullscreenGameActive = isFullscreen;
                state.IsForegroundMaximized = isForegroundMaximized;
                state.IsDesktopForeground = desktopForeground;
                state.IsGameCursorShowing = cursorShowing;
                state.ActiveFullscreenApp = fgExe;
                if (fgChanged) RequestUiWake();

                // Live mic detection: trust real CoreAudio active capture sessions (WASAPI AudioSessionStateActive).
                // Electron/Chromium apps (e.g. Antigravity voice-to-text) often leave CapabilityAccessManager's
                // LastUsedTimeStop == 0 in the registry after dictation ends; only use the registry fallback
                // when live capture audio (micPeak) is actually present so the timer clears promptly once done!
                string coreCaptureApp = CoreAudioInterop.TryGetActiveCaptureAppName(state);
                string regMicApp = FormatFriendlyAppName(micApp);
                string resolvedMicApp = !string.IsNullOrEmpty(coreCaptureApp) ? coreCaptureApp : regMicApp;
                bool discordBypassed = IsDiscordMicApp(coreCaptureApp) || IsDiscordMicApp(micApp) || IsDiscordMicApp(resolvedMicApp);
                bool hasLiveAudio = !state.GlobalMicMuted && !state.Discord.InVoice && micPeak > 0.022f;
                bool liveMicNow = !discordBypassed &&
                                  (!string.IsNullOrEmpty(coreCaptureApp) || hasLiveAudio);
                if (liveMicNow)
                {
                    _lastMicActiveMs = nowMs;
                    if (!string.IsNullOrEmpty(resolvedMicApp)) _lastMicAppName = resolvedMicApp;

                    if (state.Sensors.MicCallStartMs <= 0) state.Sensors.MicCallStartMs = nowMs;
                    state.Sensors.MicActive = true;
                    state.Sensors.MicAppName = !string.IsNullOrEmpty(_lastMicAppName) ? _lastMicAppName : "Microphone";
                }
                else if (!discordBypassed && _lastMicActiveMs > 0 && (nowMs - _lastMicActiveMs) < 1800 && !IsDiscordMicApp(_lastMicAppName))
                {
                    // Short 1.8s grace hold after talking/recording stops, then clear cleanly
                    state.Sensors.MicActive = true;
                    if (state.Sensors.MicCallStartMs <= 0) state.Sensors.MicCallStartMs = _lastMicActiveMs;
                    if (!string.IsNullOrEmpty(_lastMicAppName)) state.Sensors.MicAppName = _lastMicAppName;
                }
                else
                {
                    state.Sensors.MicActive = false;
                    state.Sensors.MicCallStartMs = 0;
                    state.Sensors.MicAppName = "";
                    state.MicPillDismissedForCall = false;
                    _lastMicAppName = "";
                    _lastMicActiveMs = 0;
                }

                state.Sensors.CamActive = !string.IsNullOrEmpty(camApp);
                state.Sensors.CamAppName = camApp;

                state.Sensors.ScreenActive = !string.IsNullOrEmpty(scrApp);
                state.Sensors.ScreenAppName = scrApp;

                // Muted-mic speaking alert (never triggered by svchost/system services)
                bool micJustStarted = state.Sensors.MicActive && !_wasMicActiveLastTick;
                _wasMicActiveLastTick = state.Sensors.MicActive;
                if (state.GlobalMicMuted && state.Sensors.MicActive && state.Settings.ShowGlobalMuteNotice &&
                    !IsSystemServiceApp(micApp) &&
                    (micJustStarted || (micPeak > 0.04f && (nowMs - _lastMutedMicNoticeMs) > 12000)))
                {
                    _lastMutedMicNoticeMs = nowMs;
                    state.ToastPopupType = TopPopupType.MicMute;
                    state.ToastTitle = "mic muted";
                    state.ToastSubtitle = $"{micApp} · Ctrl+Alt+M";
                    state.ToastAccent = Color.FromArgb(255, 255, 69, 58);
                    state.ToastIsReminder = false;
                    state.ToastActive = true;
                    state.ToastExpireMs = nowMs + (long)(state.Settings.NoticeDurationSec * 1000.0f);
                }
            }
        }
    }
}
