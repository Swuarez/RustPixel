using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;
using RustPixel.Rendering;

namespace RustPixel.Services
{
    /// <summary>
    /// Native Windows App registration (Start Menu shortcut + Apps & Features entry),
    /// accurate .NET Desktop Runtime detection, and custom dark RustPixel Uninstaller UI.
    /// </summary>
    public static class WindowsAppInstaller
    {
        private const string UninstallRegPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\RustPixel";
        private const string RunRegPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AppName = "RustPixel";

        public static string DefaultInstallDir =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "RustPixel");

        public static string StartMenuDir =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs", "RustPixel");

        public static string StartMenuShortcutPath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs", "RustPixel.lnk");

        /// <summary>
        /// Accurately detects whether .NET Desktop Runtime (8/9/10+) is installed OR bundled self-contained,
        /// preventing false ".NET required" prompts when .NET is already present.
        /// </summary>
        public static bool IsDotNetDesktopRuntimeAvailable(out string detectedVersion)
        {
            // 1. If we're running inside a self-contained bundle (coreclr.dll next to RustPixel.exe), always true!
            string baseDir = AppContext.BaseDirectory;
            if (File.Exists(Path.Combine(baseDir, "coreclr.dll")))
            {
                detectedVersion = $"Bundled .NET {Environment.Version.Major}.{Environment.Version.Minor} (Self-Contained)";
                return true;
            }

            // 2. Check standard Windows shared .NET Desktop Runtime directories (x64 & x86)
            string[] sharedRoots =
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "shared", "Microsoft.WindowsDesktop.App"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "dotnet", "shared", "Microsoft.WindowsDesktop.App")
            };
            foreach (string root in sharedRoots)
            {
                try
                {
                    if (!Directory.Exists(root)) continue;
                    string best = "";
                    foreach (string dir in Directory.GetDirectories(root))
                    {
                        string name = Path.GetFileName(dir);
                        if (string.CompareOrdinal(name, best) > 0) best = name;
                    }
                    if (!string.IsNullOrEmpty(best))
                    {
                        detectedVersion = $".NET Desktop Runtime {best}";
                        return true;
                    }
                }
                catch { }
            }

            // 3. Fallback: we are already executing on .NET!
            detectedVersion = $".NET {Environment.Version}";
            return true;
        }

        /// <summary>
        /// Ensures RustPixel is registered as a real Windows app in the Start Menu and
        /// Settings -> Apps -> Installed apps, pointing to the current executable.
        /// </summary>
        public static void EnsureRegisteredAsWindowsApp()
        {
            try
            {
                string exePath = Process.GetCurrentProcess().MainModule?.FileName ?? "";
                if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath)) return;
                string appDir = Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory;

                // Create top-level Start Menu shortcut so pressing Win and typing "RustPixel" always finds it
                CreateShortcut(StartMenuShortcutPath, exePath, "", appDir, "RustPixel Dynamic Island & Liquid Glass Widgets");

                // Create Start Menu folder with RustPixel + Uninstall RustPixel shortcuts
                Directory.CreateDirectory(StartMenuDir);
                CreateShortcut(Path.Combine(StartMenuDir, "RustPixel.lnk"), exePath, "", appDir, "Launch RustPixel");
                CreateShortcut(Path.Combine(StartMenuDir, "Uninstall RustPixel.lnk"), exePath, "--uninstall", appDir, "Uninstall RustPixel");

                // Register in Windows Settings -> Apps -> Installed apps (HKCU, no admin required)
                using var key = Registry.CurrentUser.CreateSubKey(UninstallRegPath);
                if (key != null)
                {
                    key.SetValue("DisplayName", AppName);
                    key.SetValue("DisplayVersion", AutoUpdater.CurrentVersion);
                    key.SetValue("Publisher", "Swuarez");
                    key.SetValue("InstallLocation", appDir);
                    key.SetValue("DisplayIcon", exePath);
                    key.SetValue("UninstallString", $"\"{exePath}\" --uninstall");
                    key.SetValue("QuietUninstallString", $"\"{exePath}\" --uninstall --quiet");
                    key.SetValue("URLInfoAbout", "https://github.com/Swuarez/RustPixel");
                    key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                    key.SetValue("EstimatedSize", 88000, RegistryValueKind.DWord);
                }
            }
            catch { }
        }

        /// <summary>
        /// When a user downloads RustPixel.exe (e.g. into Downloads or Desktop) and double-clicks it,
        /// seamlessly installs it into %LOCALAPPDATA%\Programs\RustPixel\RustPixel.exe, registers Start Menu,
        /// Installed Apps, and Auto-Startup, and launches the installed copy.
        /// Skips automatically when already installed or running from a dev/build directory.
        /// </summary>
        public static bool TryAutoInstallAndRelaunch(string[] args)
        {
            try
            {
                if (args != null && Array.Exists(args, a =>
                    a == "--no-install" || a == "--selftest" || a == "--watchdog" ||
                    a == "--uninstall" || a == "--install" || a == "--installed-launch"))
                    return false;

                string srcExe = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(srcExe) || !File.Exists(srcExe))
                    srcExe = Process.GetCurrentProcess().MainModule?.FileName ?? "";
                if (string.IsNullOrWhiteSpace(srcExe) || !File.Exists(srcExe)) return false;

                string srcDir = Path.GetFullPath(Path.GetDirectoryName(srcExe) ?? "").TrimEnd('\\');
                string dstDir = Path.GetFullPath(DefaultInstallDir).TrimEnd('\\');

                // Already running from the installed location — still clean up any legacy loose DLLs once
                if (string.Equals(srcDir, dstDir, StringComparison.OrdinalIgnoreCase))
                {
                    if (!File.Exists(Path.Combine(dstDir, "RustPixel.dll")))
                        CleanupLegacyLooseDlls(dstDir);
                    return false;
                }

                // Never relocate when running from a developer build / repo folder
                string lowerDir = srcDir.ToLowerInvariant();
                if (lowerDir.Contains("\\bin\\debug") || lowerDir.Contains("\\bin\\release") ||
                    lowerDir.Contains("\\scratch\\") ||
                    File.Exists(Path.Combine(srcDir, "RustPixel.csproj")) ||
                    Directory.Exists(Path.Combine(srcDir, ".git")))
                    return false;

                // Only self-install when running as a self-contained single-file EXE (no loose RustPixel.dll)
                if (File.Exists(Path.Combine(srcDir, "RustPixel.dll"))) return false;

                string dstExe = Path.Combine(dstDir, "RustPixel.exe");
                Directory.CreateDirectory(dstDir);

                // Close any older installed instance in %LOCALAPPDATA%\Programs\RustPixel
                foreach (var p in Process.GetProcessesByName("RustPixel"))
                {
                    try
                    {
                        if (p.Id == Environment.ProcessId) continue;
                        string pPath = p.MainModule?.FileName ?? "";
                        if (pPath.StartsWith(dstDir, StringComparison.OrdinalIgnoreCase))
                            p.Kill();
                    }
                    catch { }
                    finally { p.Dispose(); }
                }
                System.Threading.Thread.Sleep(350);

                // Copy single self-contained EXE and clean up any leftover loose DLLs from older builds
                bool copied = false;
                for (int attempt = 0; attempt < 6; ++attempt)
                {
                    try
                    {
                        File.Copy(srcExe, dstExe, overwrite: true);
                        copied = true;
                        break;
                    }
                    catch { System.Threading.Thread.Sleep(300); }
                }
                if (!copied || !File.Exists(dstExe)) return false;

                CleanupLegacyLooseDlls(dstDir);
                CleanupLegacyOpenPixelInstall();

                // Register Start Menu, Settings -> Apps -> Installed Apps, and Auto-Startup pointing to installed copy
                CreateShortcut(StartMenuShortcutPath, dstExe, "", dstDir, "RustPixel Dynamic Island & Liquid Glass Widgets");
                Directory.CreateDirectory(StartMenuDir);
                CreateShortcut(Path.Combine(StartMenuDir, "RustPixel.lnk"), dstExe, "", dstDir, "Launch RustPixel");
                CreateShortcut(Path.Combine(StartMenuDir, "Uninstall RustPixel.lnk"), dstExe, "--uninstall", dstDir, "Uninstall RustPixel");

                using (var key = Registry.CurrentUser.CreateSubKey(UninstallRegPath))
                {
                    key?.SetValue("DisplayName", AppName);
                    key?.SetValue("DisplayVersion", AutoUpdater.CurrentVersion);
                    key?.SetValue("Publisher", "Swuarez");
                    key?.SetValue("InstallLocation", dstDir);
                    key?.SetValue("DisplayIcon", dstExe);
                    key?.SetValue("UninstallString", $"\"{dstExe}\" --uninstall");
                    key?.SetValue("QuietUninstallString", $"\"{dstExe}\" --uninstall --quiet");
                    key?.SetValue("URLInfoAbout", "https://github.com/Swuarez/RustPixel");
                    key?.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    key?.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                    key?.SetValue("EstimatedSize", 88000, RegistryValueKind.DWord);
                }

                using (var runKey = Registry.CurrentUser.CreateSubKey(RunRegPath))
                {
                    runKey?.SetValue("RustPixel", "\"" + dstExe + "\"");
                }

                Process.Start(new ProcessStartInfo
                {
                    FileName = dstExe,
                    Arguments = "--installed-launch",
                    WorkingDirectory = dstDir,
                    UseShellExecute = true
                });
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static void CleanupLegacyOpenPixelInstall()
        {
            try
            {
                foreach (string name in new[] { "OpenPixel", "OpenPlayer" })
                {
                    foreach (var p in Process.GetProcessesByName(name))
                    {
                        try { p.Kill(); } catch { }
                        finally { p.Dispose(); }
                    }
                }
                using (var runKey = Registry.CurrentUser.OpenSubKey(RunRegPath, writable: true))
                    runKey?.DeleteValue("OpenPixel", throwOnMissingValue: false);
                try { Registry.CurrentUser.DeleteSubKeyTree(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\OpenPixel", throwOnMissingSubKey: false); } catch { }
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string oldInstall = Path.Combine(localAppData, "Programs", "OpenPixel");
                if (Directory.Exists(oldInstall)) Directory.Delete(oldInstall, recursive: true);
                string oldStartDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs", "OpenPixel");
                if (Directory.Exists(oldStartDir)) Directory.Delete(oldStartDir, recursive: true);
                string oldLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs", "OpenPixel.lnk");
                if (File.Exists(oldLnk)) File.Delete(oldLnk);
            }
            catch { }
        }

        private static void CleanupLegacyLooseDlls(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
            try
            {
                foreach (string file in Directory.GetFiles(dir))
                {
                    string name = Path.GetFileName(file);
                    if (string.Equals(name, "RustPixel.exe", StringComparison.OrdinalIgnoreCase)) continue;
                    string ext = Path.GetExtension(name).ToLowerInvariant();
                    if (ext == ".dll" || ext == ".pdb" || ext == ".xml" || ext == ".json" ||
                        string.Equals(name, "createdump.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        try { File.Delete(file); } catch { }
                    }
                }
                string[] legacyDirs = { "runtimes", "cs", "de", "es", "fr", "it", "ja", "ko", "pl", "pt-BR", "ru", "tr", "zh-Hans", "zh-Hant" };
                foreach (string sub in legacyDirs)
                {
                    string subPath = Path.Combine(dir, sub);
                    if (Directory.Exists(subPath))
                    {
                        try { Directory.Delete(subPath, recursive: true); } catch { }
                    }
                }
            }
            catch { }
        }

        /// <summary>
        /// Installs RustPixel into %LOCALAPPDATA%\Programs\RustPixel, registers Start Menu + Uninstaller,
        /// and launches the installed copy.
        /// </summary>
        public static int RunInstallToPrograms(bool quiet)
        {
            try
            {
                string srcExe = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(srcExe) || !File.Exists(srcExe))
                    srcExe = Process.GetCurrentProcess().MainModule?.FileName ?? "";
                if (string.IsNullOrEmpty(srcExe) || !File.Exists(srcExe)) return 1;
                string srcDir = Path.GetDirectoryName(srcExe) ?? AppContext.BaseDirectory;
                string dstDir = DefaultInstallDir;
                string dstExe = Path.Combine(dstDir, "RustPixel.exe");

                if (!string.Equals(Path.GetFullPath(srcDir).TrimEnd('\\'), Path.GetFullPath(dstDir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                {
                    // Stop any running instance in destination before copying
                    foreach (var p in Process.GetProcessesByName("RustPixel"))
                    {
                        try { if (p.Id != Environment.ProcessId) p.Kill(); } catch { }
                        finally { p.Dispose(); }
                    }
                    System.Threading.Thread.Sleep(300);

                    Directory.CreateDirectory(dstDir);
                    if (File.Exists(Path.Combine(srcDir, "RustPixel.dll")))
                    {
                        CopyDirectoryRecursive(srcDir, dstDir);
                    }
                    else
                    {
                        File.Copy(srcExe, dstExe, overwrite: true);
                        CleanupLegacyLooseDlls(dstDir);
                    }
                }

                CleanupLegacyOpenPixelInstall();

                // Register shortcuts pointing to the installed copy
                CreateShortcut(StartMenuShortcutPath, dstExe, "", dstDir, "RustPixel Dynamic Island & Liquid Glass Widgets");
                Directory.CreateDirectory(StartMenuDir);
                CreateShortcut(Path.Combine(StartMenuDir, "RustPixel.lnk"), dstExe, "", dstDir, "Launch RustPixel");
                CreateShortcut(Path.Combine(StartMenuDir, "Uninstall RustPixel.lnk"), dstExe, "--uninstall", dstDir, "Uninstall RustPixel");

                using (var key = Registry.CurrentUser.CreateSubKey(UninstallRegPath))
                {
                    key?.SetValue("DisplayName", AppName);
                    key?.SetValue("DisplayVersion", AutoUpdater.CurrentVersion);
                    key?.SetValue("Publisher", "Swuarez");
                    key?.SetValue("InstallLocation", dstDir);
                    key?.SetValue("DisplayIcon", dstExe);
                    key?.SetValue("UninstallString", $"\"{dstExe}\" --uninstall");
                    key?.SetValue("QuietUninstallString", $"\"{dstExe}\" --uninstall --quiet");
                    key?.SetValue("URLInfoAbout", "https://github.com/Swuarez/RustPixel");
                    key?.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    key?.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                    key?.SetValue("EstimatedSize", 88000, RegistryValueKind.DWord);
                }

                if (!quiet)
                {
                    MessageBox.Show(
                        $"RustPixel {AutoUpdater.CurrentVersion} is now installed!\n\n" +
                        "You can open it anytime from your Windows Start Menu by searching \"RustPixel\", " +
                        "or remove it anytime from Windows Settings → Apps → Installed apps.",
                        "RustPixel Installed",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                }

                Process.Start(new ProcessStartInfo { FileName = dstExe, WorkingDirectory = dstDir, UseShellExecute = true });
                return 0;
            }
            catch (Exception ex)
            {
                if (!quiet) MessageBox.Show("Install failed: " + ex.Message, "RustPixel Installer", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }

        /// <summary>
        /// Shows the custom dark RustPixel Uninstaller UI (or runs quietly with --quiet).
        /// </summary>
        public static int RunCustomUninstaller(bool quiet)
        {
            if (quiet)
            {
                PerformUninstall(deleteUserData: false);
                return 0;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using var dlg = new CustomUninstallerForm();
            Application.Run(dlg);
            return 0;
        }

        internal static void PerformUninstall(bool deleteUserData)
        {
            string currentExe = Process.GetCurrentProcess().MainModule?.FileName ?? "";
            string currentDir = Path.GetDirectoryName(currentExe) ?? AppContext.BaseDirectory;

            // 1. Close all other running RustPixel instances
            foreach (var p in Process.GetProcessesByName("RustPixel"))
            {
                try { if (p.Id != Environment.ProcessId) p.Kill(); } catch { }
                finally { p.Dispose(); }
            }

            // 2. Remove Startup registry entries (current and legacy)
            try
            {
                using var runKey = Registry.CurrentUser.OpenSubKey(RunRegPath, writable: true);
                runKey?.DeleteValue("RustPixel", throwOnMissingValue: false);
                runKey?.DeleteValue("OpenPixel", throwOnMissingValue: false);
            }
            catch { }

            // 3. Remove Windows Installed Apps / Uninstall registry entries (current and legacy)
            try { Registry.CurrentUser.DeleteSubKeyTree(UninstallRegPath, throwOnMissingSubKey: false); } catch { }
            try { Registry.CurrentUser.DeleteSubKeyTree(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\OpenPixel", throwOnMissingSubKey: false); } catch { }
            ShellIntegration.RemoveConverterVerb();

            // 4. Remove Start Menu shortcuts
            try { if (File.Exists(StartMenuShortcutPath)) File.Delete(StartMenuShortcutPath); } catch { }
            try { if (Directory.Exists(StartMenuDir)) Directory.Delete(StartMenuDir, recursive: true); } catch { }

            // 5. Optional: remove saved user data (settings, clipboard, paired devices)
            if (deleteUserData)
            {
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string[] dataDirs =
                {
                    Path.Combine(localAppData, "RustPixel"),
                    Path.Combine(currentDir, "RustPixelData"),
                    // Pre-rebrand folders, removed too when the user opts into deleting data.
                    Path.Combine(localAppData, "OpenPixel"),
                    Path.Combine(currentDir, "OpenPixelData")
                };
                foreach (string d in dataDirs)
                {
                    try { if (Directory.Exists(d)) Directory.Delete(d, recursive: true); } catch { }
                }
            }

            // 6. If installed in %LOCALAPPDATA%\Programs\RustPixel, schedule self-deletion after exit
            bool isInstalledDir = string.Equals(
                Path.GetFullPath(currentDir).TrimEnd('\\'),
                Path.GetFullPath(DefaultInstallDir).TrimEnd('\\'),
                StringComparison.OrdinalIgnoreCase);

            if (isInstalledDir)
            {
                try
                {
                    string script = Path.Combine(Path.GetTempPath(), $"rustpixel_uninstall_{Environment.ProcessId}.ps1");
                    string escDir = currentDir.Replace("'", "''");
                    var sb = new StringBuilder();
                    sb.AppendLine("$ErrorActionPreference = 'SilentlyContinue'");
                    sb.AppendLine($"for ($i=0; $i -lt 25; $i++) {{ if (-not (Get-Process -Id {Environment.ProcessId} -ErrorAction SilentlyContinue)) {{ break }}; Start-Sleep -Milliseconds 200 }}");
                    sb.AppendLine($"Remove-Item -Path '{escDir}' -Recurse -Force");
                    sb.AppendLine("Remove-Item -Path $MyInvocation.MyCommand.Path -Force");
                    File.WriteAllText(script, sb.ToString(), Encoding.UTF8);
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "powershell.exe",
                        Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{script}\"",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        WindowStyle = ProcessWindowStyle.Hidden
                    });
                }
                catch { }
            }
        }

        private static void CopyDirectoryRecursive(string srcDir, string dstDir)
        {
            Directory.CreateDirectory(dstDir);
            foreach (string file in Directory.GetFiles(srcDir))
            {
                string name = Path.GetFileName(file);
                File.Copy(file, Path.Combine(dstDir, name), overwrite: true);
            }
            foreach (string sub in Directory.GetDirectories(srcDir))
            {
                string name = Path.GetFileName(sub);
                if (name.Equals("RustPixelData", StringComparison.OrdinalIgnoreCase)) continue;
                CopyDirectoryRecursive(sub, Path.Combine(dstDir, name));
            }
        }

        private static void CreateShortcut(string lnkPath, string targetExe, string args, string workDir, string desc)
        {
            try
            {
                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return;
                dynamic shell = Activator.CreateInstance(shellType);
                dynamic sc = shell.CreateShortcut(lnkPath);
                sc.TargetPath = targetExe;
                sc.Arguments = args ?? "";
                sc.WorkingDirectory = workDir;
                sc.Description = desc;
                sc.IconLocation = targetExe + ",0";
                sc.Save();
                Marshal.FinalReleaseComObject(sc);
                Marshal.FinalReleaseComObject(shell);
            }
            catch { }
        }

        private sealed class CustomUninstallerForm : Form
        {
            [DllImport("gdi32.dll")]
            private static extern IntPtr CreateRoundRectRgn(int l, int t, int r, int b, int w, int h);
            [DllImport("gdi32.dll")]
            private static extern bool DeleteObject(IntPtr hObject);

            private static readonly Color Surface = Color.FromArgb(255, 16, 17, 22);
            private static readonly Color TextPrimary = Color.FromArgb(255, 240, 239, 235);
            private static readonly Color TextMuted = Color.FromArgb(255, 180, 184, 196);
            private static readonly Color Success = Color.FromArgb(255, 140, 226, 170);
            private static readonly Color Danger = Color.FromArgb(255, 212, 72, 72);

            private readonly CheckBox _chkData;
            private readonly RoundedButton _btnUninstall;
            private readonly Label _lblStatus;
            private bool _dragging;
            private Point _dragStartScreen;
            private Point _dragStartForm;

            public CustomUninstallerForm()
            {
                Text = "RustPixel Uninstaller";
                Icon = BrandLogo.WindowIcon();
                Width = 480;
                Height = 300;
                FormBorderStyle = FormBorderStyle.None;
                StartPosition = FormStartPosition.CenterScreen;
                MaximizeBox = false;
                MinimizeBox = false;
                KeyPreview = true;
                DoubleBuffered = true;
                BackColor = Surface;
                ForeColor = TextPrimary;

                var lblTitle = new Label
                {
                    Text = $"Uninstall RustPixel ({AutoUpdater.CurrentVersion})",
                    Left = 64, Top = 16, Width = 392, Height = 28,
                    Font = new Font("Segoe UI", 14f, FontStyle.Bold),
                    ForeColor = TextPrimary,
                    BackColor = Surface
                };
                var lblSub = new Label
                {
                    Text = "RustPixel Uninstaller",
                    Left = 64, Top = 45, Width = 392, Height = 18,
                    Font = new Font("Segoe UI", 9.4f),
                    ForeColor = TextMuted,
                    BackColor = Surface,
                    UseMnemonic = false
                };
                var lblDesc = new Label
                {
                    Text = "This will stop RustPixel, remove Start Menu shortcuts, clear Windows Startup & Apps entries, and clean up installed binaries.",
                    Left = 24, Top = 96, Width = 432, Height = 42,
                    Font = new Font("Segoe UI", 9.8f),
                    ForeColor = TextMuted,
                    BackColor = Surface,
                    UseMnemonic = false
                };
                _chkData = new CheckBox
                {
                    Text = "Also delete saved settings, clipboard history & paired phone devices",
                    Left = 24, Top = 148, Width = 432, Height = 26,
                    Font = new Font("Segoe UI", 9.4f),
                    ForeColor = TextPrimary,
                    BackColor = Surface,
                    Checked = false,
                    UseMnemonic = false
                };
                _lblStatus = new Label
                {
                    Text = "",
                    Left = 24, Top = 188, Width = 432, Height = 22,
                    Font = new Font("Segoe UI", 9.4f, FontStyle.Bold),
                    ForeColor = Success,
                    BackColor = Surface
                };

                _btnUninstall = new RoundedButton
                {
                    Text = "Uninstall RustPixel",
                    Left = 24, Top = 232, Width = 190, Height = 40,
                    Font = new Font("Segoe UI", 10f, FontStyle.Bold),
                    FillColor = Danger,
                    HoverColor = Color.FromArgb(255, 232, 86, 86),
                    TextColor = Color.White,
                    CornerRadius = 10f
                };
                _btnUninstall.Click += (_, _) =>
                {
                    _btnUninstall.Enabled = false;
                    _lblStatus.Text = "Removing RustPixel...";
                    PerformUninstall(_chkData.Checked);
                    _lblStatus.Text = "RustPixel has been uninstalled cleanly.";
                    MessageBox.Show("RustPixel has been removed from your PC.", "Uninstall Complete", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    Close();
                };

                var btnCancel = new RoundedButton
                {
                    Text = "Cancel",
                    Left = 226, Top = 232, Width = 110, Height = 40,
                    Font = new Font("Segoe UI", 9.8f),
                    FillColor = Color.FromArgb(255, 34, 37, 46),
                    HoverColor = Color.FromArgb(255, 46, 50, 62),
                    TextColor = TextPrimary,
                    CornerRadius = 10f
                };
                btnCancel.Click += (_, _) => Close();

                Controls.AddRange(new Control[] { lblTitle, lblSub, lblDesc, _chkData, _lblStatus, _btnUninstall, btnCancel });

                MouseDown += (_, e) => { if (e.Button == MouseButtons.Left && e.Y <= 78) BeginDrag(this, e); };
                MouseMove += (_, _) => MoveDrag();
                MouseUp += (_, _) => EndDrag(this);
                foreach (Control header in new Control[] { lblTitle, lblSub })
                {
                    header.MouseDown += (_, e) => BeginDrag(header, e);
                    header.MouseMove += (_, _) => MoveDrag();
                    header.MouseUp += (_, _) => EndDrag(header);
                }
            }

            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                try
                {
                    IntPtr hrgn = CreateRoundRectRgn(0, 0, Width + 1, Height + 1, 44, 44);
                    if (hrgn != IntPtr.Zero)
                    {
                        Region = Region.FromHrgn(hrgn);
                        DeleteObject(hrgn);
                    }
                }
                catch { }
            }

            protected override void OnKeyDown(KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape)
                {
                    e.Handled = true;
                    Close();
                    return;
                }
                base.OnKeyDown(e);
            }

            protected override void OnPaintBackground(PaintEventArgs e)
            {
                e.Graphics.Clear(Surface);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                Graphics g = e.Graphics;
                SmoothingMode prev = g.SmoothingMode;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                try
                {
                    using (var path = RoundedPath(new RectangleF(0.6f, 0.6f, Width - 1.2f, Height - 1.2f), 22f))
                    using (var pen = new Pen(Color.FromArgb(54, 255, 255, 255), 1.2f))
                        g.DrawPath(pen, path);
                    BrandLogo.Draw(g, new RectangleF(24, 22, 30, 30));
                    using (var pen = new Pen(Color.FromArgb(54, 255, 255, 255), 1.0f))
                        g.DrawLine(pen, 20f, 78f, Width - 20f, 78f);
                }
                catch { }
                finally { g.SmoothingMode = prev; }
            }

            private void BeginDrag(Control source, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left) return;
                _dragging = true;
                _dragStartScreen = Cursor.Position;
                _dragStartForm = Location;
                source.Capture = true;
            }

            private void MoveDrag()
            {
                if (!_dragging || (Control.MouseButtons & MouseButtons.Left) == 0) return;
                Point cur = Cursor.Position;
                Location = new Point(_dragStartForm.X + (cur.X - _dragStartScreen.X), _dragStartForm.Y + (cur.Y - _dragStartScreen.Y));
            }

            private void EndDrag(Control source)
            {
                if (!_dragging) return;
                _dragging = false;
                source.Capture = false;
            }

            private static GraphicsPath RoundedPath(RectangleF r, float radius)
            {
                var path = new GraphicsPath();
                float d = Math.Min(radius * 2.0f, Math.Min(r.Width, r.Height));
                path.AddArc(r.X, r.Y, d, d, 180, 90);
                path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                path.CloseFigure();
                return path;
            }

            private sealed class RoundedButton : Button
            {
                public Color FillColor { get; set; } = Color.FromArgb(255, 34, 37, 46);
                public Color HoverColor { get; set; } = Color.FromArgb(255, 46, 50, 62);
                public Color TextColor { get; set; } = Color.White;
                public float CornerRadius { get; set; } = 10f;
                private bool _hover;

                public RoundedButton()
                {
                    SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                    FlatStyle = FlatStyle.Flat;
                    FlatAppearance.BorderSize = 0;
                    BackColor = Surface;
                    Cursor = Cursors.Hand;
                }

                protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
                protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
                protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
                protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
                protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

                protected override void OnPaint(PaintEventArgs e)
                {
                    Graphics g = e.Graphics;
                    g.Clear(Surface);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    Color fill = Enabled
                        ? (_hover ? HoverColor : FillColor)
                        : Color.FromArgb(255, 40, 42, 50);
                    using (var path = RoundedPath(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), CornerRadius))
                    {
                        using (var brush = new SolidBrush(fill))
                            g.FillPath(brush, path);
                        if (Focused && ShowFocusCues)
                        {
                            using var pen = new Pen(Color.FromArgb(200, 255, 255, 255), 1.5f);
                            using var focusPath = RoundedPath(new RectangleF(3.0f, 3.0f, Width - 7.0f, Height - 7.0f), Math.Max(2f, CornerRadius - 2f));
                            g.DrawPath(pen, focusPath);
                        }
                    }
                    Color textColor = Enabled ? TextColor : Color.FromArgb(255, 150, 154, 164);
                    TextRenderer.DrawText(g, Text, Font, ClientRectangle, textColor,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                }
            }
        }
    }
}
