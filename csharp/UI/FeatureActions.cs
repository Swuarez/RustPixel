using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;
using OpenPixel.Core;
using OpenPixel.Services;

namespace OpenPixel.UI
{
    public static class FeatureActions
    {
        public static void BeginInput(GlobalAppState state, NotchInputKind kind)
        {
            if (state == null) return;
            if (state.InlineInputKind != kind) state.InlineInputText = "";
            state.InlineInputKind = kind;
            state.InlineInputActive = true;
            state.InlineInputFocusMs = ConfigManager.GetTickMs();
            WindowsSystemHooks.RequestUiWake();
        }

        public static void SubmitInlineInput(GlobalAppState state)
        {
            if (state == null || !state.InlineInputActive) return;
            string text = state.InlineInputText;
            if (string.IsNullOrWhiteSpace(text)) return;
            if (state.InlineInputKind == NotchInputKind.Terminal)
                TerminalService.Run(state, text);
            else if (state.InlineInputKind == NotchInputKind.AiChat)
                AiChatService.Send(state, text);
        }

        public static void SetGitHubUsername(GlobalAppState state)
        {
            string value = TextPromptForm.Ask(state, "GitHub username", "Your public GitHub username, without the @. The contribution graph is read from github.com.", state.Settings.GitHubUsername);
            if (value == null) return;
            value = value.Trim().TrimStart('@').Trim();
            state.Settings.GitHubUsername = value;
            state.GitHub.Username = value;
            state.GitHub.HasData = false;
            state.GitHub.Error = "";
            state.GitHub.Days.Clear();
            Save(state);
            GitHubService.EnsureFresh(state, force: true);
        }

        public static void RefreshGitHub(GlobalAppState state) => GitHubService.EnsureFresh(state, force: true);

        public static void CycleTerminalShell(GlobalAppState state)
        {
            state.Settings.TerminalShell = string.Equals(state.Settings.TerminalShell, "CMD", StringComparison.OrdinalIgnoreCase)
                ? "PowerShell" : "CMD";
            Save(state);
        }

        public static void PickTerminalFolder(GlobalAppState state)
        {
            using var dialog = new FolderBrowserDialog
            {
                Description = "Folder the terminal starts in",
                SelectedPath = TerminalService.ResolveCwd(state),
                UseDescriptionForTitle = true
            };
            if (dialog.ShowDialog() != DialogResult.OK) return;
            state.TerminalCwd = dialog.SelectedPath;
            state.Settings.TerminalWorkingDirectory = dialog.SelectedPath;
            Save(state);
        }

        public static void ClearTerminal(GlobalAppState state)
        {
            lock (state.SyncRoot) state.TerminalLines.Clear();
            state.TerminalScroll = 0;
            WindowsSystemHooks.RequestUiWake();
        }

        public static void CycleAiProvider(GlobalAppState state)
        {
            string next = AiProviderPresets.Next(state.Settings.AiProvider);
            var preset = AiProviderPresets.For(next);
            state.Settings.AiProvider = next;
            if (!next.Equals("Custom", StringComparison.OrdinalIgnoreCase))
            {
                state.Settings.AiBaseUrl = preset.BaseUrl;
                state.Settings.AiModel = preset.Model;
            }
            else
            {
                string baseUrl = TextPromptForm.Ask(state, "Custom provider", "OpenAI-compatible base URL, for example http://127.0.0.1:1234/v1", state.Settings.AiBaseUrl);
                if (baseUrl != null) state.Settings.AiBaseUrl = baseUrl.Trim();
                string model = TextPromptForm.Ask(state, "Model", "Model name to send to your endpoint", state.Settings.AiModel);
                if (model != null) state.Settings.AiModel = model.Trim();
            }
            state.AiChatError = "";
            Save(state);
        }

        public static void EditAiModel(GlobalAppState state)
        {
            string value = TextPromptForm.Ask(state, "AI model", "Model name for " + state.Settings.AiProvider, state.Settings.AiModel);
            if (value == null) return;
            state.Settings.AiModel = value.Trim();
            Save(state);
        }

        public static void EditAiBaseUrl(GlobalAppState state)
        {
            string value = TextPromptForm.Ask(state, "AI base URL", "OpenAI-compatible base URL", state.Settings.AiBaseUrl);
            if (value == null) return;
            state.Settings.AiBaseUrl = value.Trim();
            Save(state);
        }

        public static void EditAiKey(GlobalAppState state)
        {
            string provider = state.Settings.AiProvider;
            string current = CredentialStore.Read(FeatureCredentialTargets.AiApiKey(provider));
            string value = TextPromptForm.AskSecret(state, "AI API key", "Stored in Windows Credential Manager for " + provider + ". Leave empty to remove it.",
                string.IsNullOrEmpty(current) ? "" : "saved");
            if (value == null) return;
            if (value == "saved" && !string.IsNullOrEmpty(current)) return;
            if (!CredentialStore.Save(FeatureCredentialTargets.AiApiKey(provider), value))
            {
                state.AiChatError = "Windows could not store that key.";
                WindowsSystemHooks.RequestUiWake();
                return;
            }
            state.AiChatError = "";
            WindowsSystemHooks.RequestUiWake();
        }

        public static void ClearAiChat(GlobalAppState state)
        {
            lock (state.SyncRoot) state.AiChatMessages.Clear();
            state.AiChatError = "";
            state.AiChatScroll = 0;
            WindowsSystemHooks.RequestUiWake();
        }

        public static void ScrollAiChat(GlobalAppState state, int delta)
        {
            int max = Math.Max(0, state.AiChatMessages.Count - 1);
            state.AiChatScroll = Math.Clamp(state.AiChatScroll + delta, 0, max);
            WindowsSystemHooks.RequestUiWake();
        }

        public static void EditDiscordClientId(GlobalAppState state)
        {
            SetupDiscordWizard(state);
        }

        public static void EditDiscordSecret(GlobalAppState state)
        {
            SetupDiscordWizard(state);
        }

        public static void CopyDiscordRedirectUrl()
        {
            try
            {
                WindowsSystemHooks.SuppressNextClipboardUpdate(1200);
                Clipboard.SetText("http://localhost");
            }
            catch { }
        }

        // One short screen, plain words, one click per step. Only two numbers are
        // typed: the Client ID and the Secret. The address is copied for the user,
        // the Discord page opens from here, and the screen says what Discord adds
        // before and after it connects.
        public static void SetupDiscordWizard(GlobalAppState state)
        {
            if (state == null) return;
            using var dlg = new DiscordWizardDialog(state);
            dlg.ShowDialog();
        }

        private sealed class DiscordWizardDialog : GlassDialogForm
        {
            private readonly TextBox _cid;
            private readonly TextBox _sec;
            private readonly RectangleF _cidWell = new RectangleF(40, 308, 480, 40);
            private readonly RectangleF _secWell = new RectangleF(40, 372, 480, 40);
            private readonly System.Windows.Forms.Timer _poll;
            private string _status = "";
            private int _statusKind; // 0 normal, 1 error, 2 success
            private string _copyLabel = "Copy the address";

            public DiscordWizardDialog(GlobalAppState state)
                : base(state, "Turn on Discord in OpenPixel", "One time only. About one minute. No token hunting.", 560, 700)
            {
                _cid = AddInput(_cidWell, state.Settings.DiscordClientId ?? "", secret: false, placeholder: "Client ID");
                string existingSecret = CredentialStore.Read(FeatureCredentialTargets.DiscordClientSecret);
                _sec = AddInput(_secWell, existingSecret ?? "", secret: true, placeholder: "Secret");

                _poll = new System.Windows.Forms.Timer { Interval = 700 };
                _poll.Tick += (_, _) => PollStatus();
                Shown += (_, _) => _poll.Start();
            }

            protected override void PaintBody()
            {
                Renderer.DrawTextStr("1.  " + Localization.T("Open the Discord page, click New Application, and name it OpenPixel."),
                    new RectangleF(24, 92, 512, 34), 10.2f, false, Theme.TextPrimary, noWrap: false);
                DrawButton("disc-open", new RectangleF(40, 128, 200, 32), "Open the Discord page", false,
                    OpenDiscordDeveloper, "Open the Discord page");

                Renderer.DrawTextStr("2.  " + Localization.T("On that page click OAuth2, add the address to Redirects, and click Save Changes."),
                    new RectangleF(24, 170, 512, 34), 10.2f, false, Theme.TextPrimary, noWrap: false);
                DrawButton("disc-copy", new RectangleF(40, 208, 200, 32), _copyLabel, false,
                    CopyAddress, "Copy the address");

                Renderer.DrawTextStr("3.  " + Localization.T("Copy the Client ID. Click Reset Secret and copy the Secret. Paste both here."),
                    new RectangleF(24, 250, 512, 34), 10.2f, false, Theme.TextPrimary, noWrap: false);

                DrawFieldLabel("Client ID", new RectangleF(40, 290, 200, 16));
                DrawInputWell(_cidWell, _cid.Focused);
                DrawFieldLabel("Secret", new RectangleF(40, 354, 200, 16));
                DrawInputWell(_secWell, _sec.Focused);

                var benefits = new RectangleF(24, 424, 512, 58);
                Renderer.FillRoundedRect(benefits, 12.0f, Theme.IsLight
                    ? Color.FromArgb(18, 22, 130, 76)
                    : Color.FromArgb(20, 140, 226, 170));
                Renderer.DrawRoundedRect(benefits, 12.0f, Theme.IsLight
                    ? Color.FromArgb(44, 22, 130, 76)
                    : Color.FromArgb(42, 140, 226, 170), 1.0f);
                Renderer.DrawTextStr("What you get: mute and deafen from the notch, volume for each person, the noise filter, one-click voice join, a call timer, and your online Discord friends in the Friends widget.",
                    new RectangleF(36, 432, 488, 44), 9.6f, false, Theme.IsLight
                        ? Color.FromArgb(255, 22, 110, 66)
                        : Color.FromArgb(255, 158, 232, 184),
                    vAlign: StringAlignment.Near, noWrap: false);

                DrawButton("disc-save", new RectangleF(40, 496, 210, 40), "Save and connect", true,
                    SaveAndConnect, "Save and connect");
                DrawButton("disc-cancel", new RectangleF(262, 496, 120, 40), "Close", false,
                    OnCancelAction, "Close");

                if (!string.IsNullOrEmpty(_status))
                {
                    Color statusCol = _statusKind == 1
                        ? (Theme.IsLight ? Color.FromArgb(255, 190, 40, 50) : Color.FromArgb(255, 255, 170, 160))
                        : _statusKind == 2
                            ? (Theme.IsLight ? Color.FromArgb(255, 20, 112, 66) : Color.FromArgb(255, 140, 226, 170))
                            : Theme.TextMuted;
                    Renderer.DrawTextStr(_status, new RectangleF(40, 552, 480, 120), 10.0f, false, statusCol,
                        vAlign: StringAlignment.Near, noWrap: false);
                }
            }

            protected override void OnPrimaryAction() => SaveAndConnect();

            private void CopyAddress()
            {
                CopyDiscordRedirectUrl();
                _copyLabel = "Address copied";
                RenderNow();
            }

            private void SaveAndConnect()
            {
                string cid = (_cid.Text ?? "").Trim();
                string sec = (_sec.Text ?? "").Trim();
                if (cid.Length == 0)
                {
                    _status = "The Client ID is empty. Copy it from the Discord page and paste it in the first box.";
                    _statusKind = 1;
                    RenderNow();
                    return;
                }
                State.Settings.DiscordClientId = cid;
                if (!string.IsNullOrEmpty(sec))
                    CredentialStore.Save(FeatureCredentialTargets.DiscordClientSecret, sec);
                Save(State);
                _status = "Connecting to Discord. If Discord asks, press Authorize.";
                _statusKind = 0;
                RenderNow();
                DiscordService.Connect(State);
            }

            private void PollStatus()
            {
                string next;
                int kind;
                if (State.Discord.Connected)
                {
                    next = "Connected. Voice, the noise filter and your Discord friends are on now.";
                    kind = 2;
                }
                else if (!string.IsNullOrWhiteSpace(State.Discord.Error))
                {
                    next = DiscordService.PlainError(State.Discord.Error);
                    kind = 1;
                }
                else return;

                if (next == _status && kind == _statusKind) return;
                _status = next;
                _statusKind = kind;
                RenderNow();
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) _poll?.Dispose();
                base.Dispose(disposing);
            }
        }

        public static StockTarget FindStockTarget(GlobalAppState state, string symbol)
        {
            if (state == null || state.Settings.StockTargets == null || string.IsNullOrWhiteSpace(symbol)) return null;
            foreach (StockTarget t in state.Settings.StockTargets)
            {
                if (t != null && string.Equals((t.Symbol ?? "").Trim(), symbol.Trim(), StringComparison.OrdinalIgnoreCase)) return t;
            }
            return null;
        }

        // Stocks: one short screen. One line per symbol, with the high and the low
        // target after it. Prices are fetched and checked the moment you save.
        public static void ManageStocks(GlobalAppState state)
        {
            if (state == null) return;
            var sb = new System.Text.StringBuilder();
            var symbols = state.Settings.StockSymbols ?? new List<string>();
            foreach (string raw in symbols)
            {
                string sym = (raw ?? "").Trim();
                if (sym.Length == 0) continue;
                StockTarget t = FindStockTarget(state, sym);
                sb.Append(sym.ToUpperInvariant());
                double high = t?.HighTarget ?? 0, low = t?.LowTarget ?? 0;
                if (high > 0 || low > 0)
                {
                    sb.Append(' ').Append(high.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
                    sb.Append(' ').Append(low.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
                }
                sb.AppendLine();
            }

            using var dlg = new Form
            {
                Text = Localization.T("Stocks"),
                Width = 580,
                Height = 560,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterScreen,
                MaximizeBox = false,
                MinimizeBox = false,
                TopMost = true,
                BackColor = Color.FromArgb(18, 18, 22),
                ForeColor = Color.FromArgb(240, 240, 245),
                Font = new Font("Segoe UI", 10f)
            };

            var title = new Label
            {
                Text = Localization.T("Stocks"),
                Font = new Font("Segoe UI", 14f, FontStyle.Bold),
                ForeColor = Color.White,
                Left = 20, Top = 14, Width = 520, Height = 28
            };
            var info = new Label
            {
                Text = Localization.T(StockQuotes.SourceNote) + " " +
                       StockQuotes.StatusLine(StockQuotes.LastUpdateMs, Environment.TickCount64, symbols.Count > 0, StockQuotes.LastError),
                ForeColor = Color.FromArgb(168, 172, 184),
                Left = 20, Top = 44, Width = 520, Height = 40
            };
            var hint = new Label
            {
                Text = Localization.T("One symbol per line: AAPL 250 180. The two numbers are your high and low target. Use 0 for no target. BTC-USD and other symbols from Yahoo Finance work too."),
                ForeColor = Color.FromArgb(168, 172, 184),
                Left = 20, Top = 86, Width = 520, Height = 44
            };
            var box = new TextBox
            {
                Multiline = true,
                ScrollBars = ScrollBars.Vertical,
                Left = 20, Top = 132, Width = 520, Height = 320,
                Text = sb.ToString().Replace("\r\n", "\n").TrimEnd('\n'),
                BackColor = Color.FromArgb(32, 33, 38),
                ForeColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Consolas", 10.5f)
            };

            var saveBtn = new Button
            {
                Text = Localization.T("Save"),
                Left = 20, Top = 462, Width = 150, Height = 36,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(48, 209, 88),
                ForeColor = Color.FromArgb(12, 14, 16),
                Font = new Font("Segoe UI", 10f, FontStyle.Bold)
            };
            saveBtn.FlatAppearance.BorderSize = 0;
            saveBtn.Click += (_, _) =>
            {
                var newSymbols = new List<string>();
                var newTargets = new List<StockTarget>();
                foreach (string line in (box.Text ?? "").Split('\n'))
                {
                    string[] parts = line.Trim().Split(new[] { ' ', '\t', ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length == 0) continue;
                    string sym = parts[0].Trim().ToUpperInvariant();
                    if (sym.Length == 0 || sym.Length > 14) continue;
                    if (newSymbols.Contains(sym)) continue;
                    double high = 0, low = 0;
                    if (parts.Length > 1)
                        double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out high);
                    if (parts.Length > 2)
                        double.TryParse(parts[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out low);
                    newSymbols.Add(sym);
                    if (high > 0 || low > 0)
                        newTargets.Add(new StockTarget { Symbol = sym, HighTarget = Math.Max(0, high), LowTarget = Math.Max(0, low) });
                }
                state.Settings.StockSymbols = newSymbols;
                state.Settings.StockTargets = newTargets;
                StockQuotes.Refresh(newSymbols, state);
                Save(state);
                dlg.Close();
            };
            var closeBtn = new Button
            {
                Text = Localization.T("Close"),
                Left = 180, Top = 462, Width = 110, Height = 36,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(40, 40, 46),
                ForeColor = Color.White
            };
            closeBtn.FlatAppearance.BorderSize = 0;
            closeBtn.Click += (_, _) => dlg.Close();

            dlg.Controls.AddRange(new Control[] { title, info, hint, box, saveBtn, closeBtn });
            dlg.AcceptButton = saveBtn;
            dlg.CancelButton = closeBtn;
            dlg.ShowDialog();
        }

        public static void ConnectDiscord(GlobalAppState state) => DiscordService.Connect(state);
        public static void DisconnectDiscord(GlobalAppState state) => DiscordService.Disconnect(state);

        public static void OpenDiscord()
        {
            try { Process.Start(new ProcessStartInfo("discord://") { UseShellExecute = true }); } catch { }
        }

        public static void OpenDiscordDeveloper()
        {
            try { Process.Start(new ProcessStartInfo("https://discord.com/developers/applications") { UseShellExecute = true }); } catch { }
        }

        public static void SetConversionSource(GlobalAppState state, string path)
        {
            if (state == null || string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
            state.Conversion.SourcePath = path;
            state.Conversion.Status = "";
            state.Conversion.Error = "";
            state.Conversion.LastOutputPath = "";
            state.Conversion.ProgressPercent = -1;
            string[] allowed = FileConversionService.FormatsFor(path);
            bool ok = false;
            foreach (string format in allowed)
                if (string.Equals(format, state.Conversion.TargetFormat, StringComparison.OrdinalIgnoreCase)) ok = true;
            if (!ok) state.Conversion.TargetFormat = allowed[0];
            WindowsSystemHooks.RequestUiWake();
        }

        public static void ChooseConversionFile(GlobalAppState state)
        {
            using var dialog = new OpenFileDialog
            {
                Title = "Choose a file to convert",
                Filter = "Images and PDF|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif;*.pdf|Images|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif|PDF|*.pdf|All files|*.*",
                CheckFileExists = true
            };
            if (dialog.ShowDialog() == DialogResult.OK)
                SetConversionSource(state, dialog.FileName);
        }

        public static void SetConversionFormat(GlobalAppState state, string format)
        {
            state.Conversion.TargetFormat = format;
            WindowsSystemHooks.RequestUiWake();
        }

        public static void StepQuality(GlobalAppState state, int delta)
        {
            state.Settings.FileConversionQuality = Math.Clamp(state.Settings.FileConversionQuality + delta, 40, 100);
            Save(state);
        }

        public static void StepMaxDimension(GlobalAppState state)
        {
            int[] values = { 0, 4096, 2048, 1080 };
            int current = state.Settings.FileConversionMaxDimension;
            int index = Array.IndexOf(values, current);
            state.Settings.FileConversionMaxDimension = values[(Math.Max(0, index) + 1) % values.Length];
            Save(state);
        }

        public static void PickConversionOutput(GlobalAppState state)
        {
            using var dialog = new FolderBrowserDialog
            {
                Description = "Where converted files are saved",
                SelectedPath = FileConversionService.DefaultOutputFolder(state),
                UseDescriptionForTitle = true
            };
            if (dialog.ShowDialog() != DialogResult.OK) return;
            state.Settings.FileConversionOutputFolder = dialog.SelectedPath;
            Save(state);
        }

        public static void ConvertFile(GlobalAppState state) => FileConversionService.Start(state);

        public static void OpenPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                if (File.Exists(path))
                    Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"") { UseShellExecute = true });
                else if (Directory.Exists(path))
                    Process.Start(new ProcessStartInfo("explorer.exe", "\"" + path + "\"") { UseShellExecute = true });
            }
            catch { }
        }

        public static void OpenConversionOutput(GlobalAppState state)
        {
            string path = state.Conversion.LastOutputPath;
            OpenPath(string.IsNullOrWhiteSpace(path) ? FileConversionService.DefaultOutputFolder(state) : path);
        }

        public static void PickWallpaperFolder(GlobalAppState state)
        {
            using var dialog = new FolderBrowserDialog
            {
                Description = "Folder of wallpapers",
                SelectedPath = WallpaperService.CurrentFolder(state),
                UseDescriptionForTitle = true
            };
            if (dialog.ShowDialog() != DialogResult.OK) return;
            state.Settings.WallpaperFolder = dialog.SelectedPath;
            state.Settings.WallpaperIndex = 0;
            state.WallpaperPage = 0;
            state.WallpaperScanMs = 0;
            state.WallpaperError = "";
            WallpaperService.EnsureFiles(state, force: true);
            Save(state);
        }

        public static void SetWallpaperFit(GlobalAppState state, string fit) => WallpaperService.SetFit(state, fit);

        public static void ApplyWallpaper(GlobalAppState state, int index)
        {
            state.WallpaperPage = Math.Max(0, index) / 6;
            WallpaperService.Apply(state, index);
        }

        public static void NextWallpaper(GlobalAppState state) => WallpaperService.Next(state);

        public static void PageWallpapers(GlobalAppState state, int delta)
        {
            int pages = Math.Max(1, (state.WallpaperFiles.Count + 5) / 6);
            state.WallpaperPage = Math.Clamp(state.WallpaperPage + delta, 0, pages - 1);
            WindowsSystemHooks.RequestUiWake();
        }

        public static void SetWallpaperRotation(GlobalAppState state, int minutes)
        {
            state.Settings.WallpaperRotationMinutes = minutes;
            if (minutes > 0 && state.Settings.WallpaperLastChangeMs <= 0)
                state.Settings.WallpaperLastChangeMs = ConfigManager.GetTickMs();
            Save(state);
        }

        private static void Save(GlobalAppState state)
        {
            try { ConfigManager.SaveAtomic(state); } catch { }
            WindowsSystemHooks.RequestUiWake();
        }
    }
}
