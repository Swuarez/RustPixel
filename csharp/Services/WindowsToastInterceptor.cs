using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using RustPixel.Core;

namespace RustPixel.Services
{
    // ========================================================================
    // Windows 10/11 Desktop Toast Interceptor & Replacer (Unpackaged Win32 + COM)
    // - Watches for Windows native toast banners (Windows.UI.Core.CoreWindow
    //   owned by ShellExperienceHost.exe, e.g. "New notification").
    // - Reads the app name, title, and message body via pure COM IUIAutomation.
    // - Pushes the notification into RustPixel's Dynamic Island notch and hides
    //   the native Windows desktop toast banner so RustPixel cleanly replaces it.
    // ========================================================================
    public static class WindowsToastInterceptor
    {
        private static GlobalAppState? _state;
        private static CancellationTokenSource? _cts;
        private static readonly Dictionary<string, long> _recentKeys = new(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<IntPtr> _handledHwnds = new();
        private static readonly HashSet<string> _ignoreStrings = new(StringComparer.OrdinalIgnoreCase)
        {
            "New notification", "Close", "Dismiss", "Notification settings",
            "Settings", "Turn off notifications", "More options", "Expand",
            "Collapse", "Clear notification", "Go to notification settings"
        };

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int left, top, right, bottom; }

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        // Minimal COM IUIAutomation declarations (zero NuGet dependencies)
        private static readonly Guid CLSID_CUIAutomation = new("ff48dba4-60ef-4201-aa87-54103eef594e");

        [ComImport]
        [Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IUIAutomation
        {
            void _VtblGap1_3();
            [PreserveSig] int ElementFromHandle(IntPtr hwnd, [MarshalAs(UnmanagedType.Interface)] out IUIAutomationElement element);
            void _VtblGap2_15();
            [PreserveSig] int CreateTrueCondition([MarshalAs(UnmanagedType.Interface)] out IUIAutomationCondition newCondition);
        }

        [ComImport]
        [Guid("352ffba8-0973-437c-a61f-f64cafd81df9")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IUIAutomationCondition { }

        [ComImport]
        [Guid("14314595-b4bc-4055-95f2-58f2e42c9855")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IUIAutomationElementArray
        {
            int Length { get; }
            [return: MarshalAs(UnmanagedType.Interface)]
            IUIAutomationElement GetElement(int index);
        }

        [ComImport]
        [Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IUIAutomationElement
        {
            void _VtblGap1_3();
            [PreserveSig] int FindAll(int scope, [MarshalAs(UnmanagedType.Interface)] IUIAutomationCondition condition, [MarshalAs(UnmanagedType.Interface)] out IUIAutomationElementArray found);
            void _VtblGap2_16();
            int CurrentControlType { get; }
            void _VtblGap3_1();
            string CurrentName { [return: MarshalAs(UnmanagedType.BStr)] get; }
        }

        private const int TreeScope_Subtree = 7;
        private const int UIA_TextControlTypeId = 50020;

        public static void Start(GlobalAppState state)
        {
            if (state == null || _cts != null) return;
            _state = state;
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            var th = new Thread(() => RunLoop(ct))
            {
                IsBackground = true,
                Name = "RustPixelToastInterceptor"
            };
            th.SetApartmentState(ApartmentState.MTA);
            th.Start();
        }

        public static void Stop()
        {
            try { _cts?.Cancel(); } catch { }
            _cts = null;
        }

        private static void RunLoop(CancellationToken ct)
        {
            IUIAutomation? uia = null;
            IUIAutomationCondition? trueCond = null;
            try
            {
                Type? t = Type.GetTypeFromCLSID(CLSID_CUIAutomation);
                if (t != null)
                {
                    uia = Activator.CreateInstance(t) as IUIAutomation;
                    if (uia != null) uia.CreateTrueCondition(out trueCond);
                }
            }
            catch { }

            if (uia == null || trueCond == null) return;

            var visibleNow = new HashSet<IntPtr>();
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var state = _state;
                    if (state != null && state.IsFullscreenGameActive)
                    {
                        // Zero background window enumeration while gaming
                        try { Thread.Sleep(1500); } catch { break; }
                        continue;
                    }
                    if (state != null && state.Settings.NotificationsInIsland)
                    {
                        visibleNow.Clear();
                        EnumWindows((hWnd, _) =>
                        {
                            if (!IsWindowVisible(hWnd)) return true;
                            var cls = new StringBuilder(64);
                            GetClassName(hWnd, cls, cls.Capacity);
                            if (!cls.ToString().Equals("Windows.UI.Core.CoreWindow", StringComparison.Ordinal))
                                return true;

                            var titleSb = new StringBuilder(96);
                            GetWindowText(hWnd, titleSb, titleSb.Capacity);
                            string title = titleSb.ToString();
                            bool isToastTitle = title.Equals("New notification", StringComparison.OrdinalIgnoreCase) ||
                                                title.Contains("notification", StringComparison.OrdinalIgnoreCase);
                            if (!isToastTitle) return true;

                            if (!GetWindowRect(hWnd, out RECT rc)) return true;
                            int w = rc.right - rc.left;
                            int h = rc.bottom - rc.top;
                            // Native Windows desktop toasts are typically 320..440px wide, 60..420px tall
                            if (w < 220 || w > 560 || h < 50 || h > 520) return true;

                            visibleNow.Add(hWnd);
                            if (!_handledHwnds.Contains(hWnd))
                            {
                                _handledHwnds.Add(hWnd);
                                HandleToastWindow(state, uia, trueCond, hWnd);
                            }
                            else if (state.Settings.ReplaceWindowsToasts)
                            {
                                // Keep native desktop toast hidden while it's active
                                ShowWindow(hWnd, 0 /* SW_HIDE */);
                            }
                            return true;
                        }, IntPtr.Zero);

                        // Forget handles that have closed so reused handles are caught next time
                        _handledHwnds.RemoveWhere(h => !visibleNow.Contains(h));
                    }
                }
                catch { }

                try { Thread.Sleep(220); } catch { break; }
            }
        }

        private static void HandleToastWindow(GlobalAppState state, IUIAutomation uia, IUIAutomationCondition trueCond, IntPtr hWnd)
        {
            try
            {
                // Verify owner is ShellExperienceHost (avoid accidentally hiding UWP apps)
                GetWindowThreadProcessId(hWnd, out uint pid);
                try
                {
                    using var p = Process.GetProcessById((int)pid);
                    string pname = p.ProcessName ?? "";
                    if (!pname.Equals("ShellExperienceHost", StringComparison.OrdinalIgnoreCase) &&
                        !pname.Equals("explorer", StringComparison.OrdinalIgnoreCase))
                        return;
                }
                catch { return; }

                if (uia.ElementFromHandle(hWnd, out var root) != 0 || root == null) return;
                if (root.FindAll(TreeScope_Subtree, trueCond, out var arr) != 0 || arr == null) return;

                var texts = new List<string>();
                int len = Math.Min(arr.Length, 48);
                for (int i = 0; i < len; i++)
                {
                    try
                    {
                        var el = arr.GetElement(i);
                        if (el == null) continue;
                        if (el.CurrentControlType != UIA_TextControlTypeId) continue;
                        string? name = el.CurrentName;
                        if (string.IsNullOrWhiteSpace(name)) continue;
                        string trimmed = name.Trim();
                        if (_ignoreStrings.Contains(trimmed)) continue;
                        if (texts.Count == 0 || !string.Equals(texts[^1], trimmed, StringComparison.Ordinal))
                            texts.Add(trimmed);
                    }
                    catch { }
                }

                if (texts.Count == 0) return;

                string appName = texts.Count >= 3 ? texts[0] : "Windows";
                string notifTitle = texts.Count >= 3 ? texts[1] : texts[0];
                string notifBody = texts.Count >= 3
                    ? string.Join(" · ", texts.GetRange(2, texts.Count - 2))
                    : (texts.Count == 2 ? texts[1] : "");

                // Don't echo RustPixel's own notifications
                if (appName.Contains("RustPixel", StringComparison.OrdinalIgnoreCase)) return;

                long nowMs = ConfigManager.GetTickMs();
                string dedupKey = $"{appName}|{notifTitle}|{notifBody}";
                if (_recentKeys.TryGetValue(dedupKey, out long lastMs) && (nowMs - lastMs) < 10_000)
                {
                    if (state.Settings.ReplaceWindowsToasts) ShowWindow(hWnd, 0 /* SW_HIDE */);
                    return;
                }
                _recentKeys[dedupKey] = nowMs;
                if (_recentKeys.Count > 64) _recentKeys.Clear();

                Color accent = PickAccentForApp(appName);
                WindowsSystemHooks.PushNotification(state, appName, notifTitle, notifBody, accent, showNotchToast: true);

                // Hide the native Windows desktop toast banner so RustPixel's notch cleanly replaces it!
                if (state.Settings.ReplaceWindowsToasts)
                {
                    ShowWindow(hWnd, 0 /* SW_HIDE */);
                }
            }
            catch { }
        }

        private static Color PickAccentForApp(string appName)
        {
            string a = (appName ?? "").ToLowerInvariant();
            if (a.Contains("discord")) return Color.FromArgb(255, 88, 101, 242);
            if (a.Contains("whatsapp") || a.Contains("spotify")) return Color.FromArgb(255, 48, 209, 88);
            if (a.Contains("mail") || a.Contains("outlook") || a.Contains("teams")) return Color.FromArgb(255, 64, 156, 255);
            if (a.Contains("youtube") || a.Contains("gmail")) return Color.FromArgb(255, 255, 69, 58);
            if (a.Contains("github")) return Color.FromArgb(255, 190, 195, 208);
            if (a.Contains("steam")) return Color.FromArgb(255, 102, 192, 244);
            return Color.FromArgb(255, 96, 178, 255);
        }
    }
}
