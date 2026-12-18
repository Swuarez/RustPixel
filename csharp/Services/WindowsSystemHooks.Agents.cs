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
using OpenPixel.Core;
using OpenPixel.Rendering;
using Windows.ApplicationModel;
using Windows.Devices.Radios;
using Windows.Graphics.Imaging;
using Windows.Media.Control;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace OpenPixel.Services
{
    public static partial class WindowsSystemHooks
    {
        // ====================================================================
        // Free Buff & AI Coding Agents Live Detector (with Antigravity & Pruning)
        // ====================================================================
        private static readonly Dictionary<int, (TimeSpan Cpu, long TickMs)> _agentCpuCache = new();
        // Sustained-work gate: idling at an empty prompt is not a finished task.
        private static readonly Dictionary<int, long> _agentBusySinceMs = new();
        private const long AgentMeaningfulWorkMs = 9000;

        // Disarm latch for process-based agents (e.g. Free Buff): after notifying once,
        // stay completely silent until the user actually interacts with the agent window
        // (new input while that agent is foreground) and it finishes a new sustained turn.
        private sealed class ProcessNotifyLatch
        {
            public bool Disarmed;
            public uint LastInputTickAtNotify;
        }
        private static readonly Dictionary<string, ProcessNotifyLatch> _processNotifyLatches = new(StringComparer.OrdinalIgnoreCase);

        [StructLayout(LayoutKind.Sequential)]
        private struct LASTINPUTINFO
        {
            public uint cbSize;
            public uint dwTime;
        }

        [DllImport("user32.dll")]
        private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

        private static uint GetLastUserInputTick()
        {
            try
            {
                var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
                if (GetLastInputInfo(ref info)) return info.dwTime;
            }
            catch { }
            return 0;
        }

        private sealed class TranscriptTracker
        {
            public string FilePath = "";
            public long LastLength = -1;
            public long LastNotifiedLength = -1;
            public string LastNotifiedKey = "";
            public string LastUserPromptPreview = "";
            public bool SawActiveTurn = false;
            public bool BaselineSet = false;
            public string PendingReplyKey = "";
            public long PendingReplyLength = -1;
            public long PendingReplySinceMs = 0;
            public bool PendingAwaitingInput = false;
            public bool PendingStopped = false;
        }

        private static readonly Dictionary<string, TranscriptTracker> _transcriptTrackers = new(StringComparer.OrdinalIgnoreCase);

        internal static string CleanPromptPreview(string raw, int maxLen = 58)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string s = raw;
            // Strip XML wrappers such as <USER_REQUEST> ... </USER_REQUEST>
            int reqStart = s.IndexOf("<USER_REQUEST>", StringComparison.OrdinalIgnoreCase);
            if (reqStart >= 0)
            {
                s = s.Substring(reqStart + "<USER_REQUEST>".Length);
                int reqEnd = s.IndexOf("</USER_REQUEST>", StringComparison.OrdinalIgnoreCase);
                if (reqEnd >= 0) s = s.Substring(0, reqEnd);
            }
            // Collapse whitespace/newlines into single spaces
            var sb = new StringBuilder(Math.Min(s.Length, maxLen + 8));
            bool prevWs = true;
            for (int i = 0; i < s.Length && sb.Length < maxLen + 2; ++i)
            {
                char c = s[i];
                if (char.IsWhiteSpace(c))
                {
                    if (!prevWs) { sb.Append(' '); prevWs = true; }
                }
                else
                {
                    sb.Append(c);
                    prevWs = false;
                }
            }
            string cleaned = sb.ToString().Trim();
            if (cleaned.Length > maxLen)
                cleaned = cleaned.Substring(0, maxLen - 1).TrimEnd() + "\u2026";
            return cleaned;
        }

        private static string ExtractLatestUserPromptPreview(string path, string label)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            // Prefer native Rust reverse-scanner when available (zero managed allocation)
            if (RustNativeBridge.TryExtractJsonlLastPrompt(path, out string nativeRaw) && !string.IsNullOrWhiteSpace(nativeRaw))
            {
                string preview = CleanPromptPreview(nativeRaw);
                if (!string.IsNullOrEmpty(preview)) return preview;
            }
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (fs.Length == 0) return "";
                int readLen = (int)Math.Min(fs.Length, 131072);
                fs.Seek(-readLen, SeekOrigin.End);
                byte[] buf = new byte[readLen];
                int n = fs.Read(buf, 0, readLen);
                if (n <= 0) return "";
                string tail = Encoding.UTF8.GetString(buf, 0, n);
                string[] lines = tail.Split('\n');
                for (int i = lines.Length - 1; i >= 0; --i)
                {
                    string s = lines[i].Trim();
                    if (s.Length < 10 || s[0] != '{' || s[s.Length - 1] != '}') continue;
                    bool isUserLine = label.Equals("Antigravity", StringComparison.OrdinalIgnoreCase)
                        ? s.Contains("\"USER_INPUT\"", StringComparison.OrdinalIgnoreCase)
                        : (s.Contains("\"role\":\"user\"", StringComparison.OrdinalIgnoreCase) ||
                           s.Contains("\"role\": \"user\"", StringComparison.OrdinalIgnoreCase) ||
                           s.Contains("\"type\":\"user\"", StringComparison.OrdinalIgnoreCase));
                    if (!isUserLine) continue;

                    using var doc = JsonDocument.Parse(s);
                    var root = doc.RootElement;
                    string rawText = null;
                    if (root.TryGetProperty("content", out var cEl) && cEl.ValueKind == JsonValueKind.String)
                        rawText = cEl.GetString();
                    else if (root.TryGetProperty("text", out var tEl) && tEl.ValueKind == JsonValueKind.String)
                        rawText = tEl.GetString();
                    else if (root.TryGetProperty("message", out var mEl))
                    {
                        if (mEl.ValueKind == JsonValueKind.String) rawText = mEl.GetString();
                        else if (mEl.ValueKind == JsonValueKind.Object && mEl.TryGetProperty("content", out var mcEl) && mcEl.ValueKind == JsonValueKind.String)
                            rawText = mcEl.GetString();
                    }
                    string preview = CleanPromptPreview(rawText);
                    if (!string.IsNullOrEmpty(preview)) return preview;
                }
            }
            catch { }
            return "";
        }

        private static string ReadLastNonEmptyJsonLine(string path)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (fs.Length == 0) return "";
                int readLen = (int)Math.Min(fs.Length, 16384);
                fs.Seek(-readLen, SeekOrigin.End);
                byte[] buf = new byte[readLen];
                int n = fs.Read(buf, 0, readLen);
                if (n <= 0) return "";
                string tail = Encoding.UTF8.GetString(buf, 0, n);
                string[] lines = tail.Split('\n');
                for (int i = lines.Length - 1; i >= 0; --i)
                {
                    string s = lines[i].Trim();
                    if (s.Length > 2 && s[0] == '{' && s[s.Length - 1] == '}') return s;
                }
            }
            catch { }
            return "";
        }

        private static readonly Color AgentFinishedColor = Color.FromArgb(255, 48, 209, 88);   // Green: finished
        private static readonly Color AgentNeedsInputColor = Color.FromArgb(255, 255, 214, 10); // Yellow: awaiting input
        private static readonly Color AgentStoppedColor = Color.FromArgb(255, 255, 69, 58);     // Red: stopped / error

        private static void TriggerAgentAlert(
            GlobalAppState state, string agentType, string title, string subtitle, Color statusColor, int processId = 0)
        {
            if (state == null || !state.Settings.NotificationsInIsland) return;
            long tNow = ConfigManager.GetTickMs();
            if (!state.FocusModeEnabled)
            {
                lock (state.SyncRoot)
                {
                    state.ToastPopupType = TopPopupType.AgentNudge;
                    state.ToastAppName = agentType ?? "";
                    state.ToastTitle = title ?? "";
                    state.ToastSubtitle = subtitle ?? "";
                    state.ToastAccent = statusColor;
                    state.ToastIsReminder = false;
                    state.ToastStartMs = tNow;
                    state.ToastExpireMs = tNow + 3800;
                    state.ToastActive = true;
                }
            }
            PushNotification(state, agentType, title, subtitle, statusColor, processId: processId, showNotchToast: false);
            RequestUiWake();
        }

        /// <summary>
        /// Inspects the last JSONL line of an AI agent transcript to determine with 100% precision
        /// whether the agent is still working vs. finished, awaiting input, or stopped unexpectedly.
        /// </summary>
        private static void ClassifyTranscriptTail(
            string label, string lastLine,
            out bool isWorkingStep, out bool isFinalReply, out bool isAwaitingInput, out bool isStopped, out string replyKey)
        {
            isWorkingStep = false;
            isFinalReply = false;
            isAwaitingInput = false;
            isStopped = false;
            replyKey = "";
            if (string.IsNullOrWhiteSpace(lastLine)) return;

            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(lastLine);
                var root = doc.RootElement;

                if (label.Equals("Antigravity", StringComparison.OrdinalIgnoreCase))
                {
                    string type = root.TryGetProperty("type", out var tp) ? (tp.GetString() ?? "") : "";
                    string status = root.TryGetProperty("status", out var st) ? (st.GetString() ?? "") : "";
                    string stepIdx = root.TryGetProperty("step_index", out var si) ? si.ToString() : "";
                    bool hasToolCalls = root.TryGetProperty("tool_calls", out var tc) &&
                                        tc.ValueKind == System.Text.Json.JsonValueKind.Array &&
                                        tc.GetArrayLength() > 0;

                    if (status.Equals("ERROR", StringComparison.OrdinalIgnoreCase) ||
                        status.Equals("FAILED", StringComparison.OrdinalIgnoreCase) ||
                        status.Equals("CANCELLED", StringComparison.OrdinalIgnoreCase) ||
                        status.Equals("ABORTED", StringComparison.OrdinalIgnoreCase) ||
                        status.Equals("STOPPED", StringComparison.OrdinalIgnoreCase))
                    {
                        isStopped = true;
                        replyKey = "ag-stop:" + stepIdx;
                        return;
                    }

                    if (status.Equals("WAITING_FOR_USER", StringComparison.OrdinalIgnoreCase) ||
                        status.Equals("AWAITING_INPUT", StringComparison.OrdinalIgnoreCase) ||
                        lastLine.Contains("\"ask_question\"", StringComparison.OrdinalIgnoreCase) ||
                        lastLine.Contains("\"notify_user\"", StringComparison.OrdinalIgnoreCase))
                    {
                        isAwaitingInput = true;
                        replyKey = "ag-wait:" + stepIdx;
                        return;
                    }

                    if (type.Equals("USER_INPUT", StringComparison.OrdinalIgnoreCase) ||
                        type.Equals("GENERIC", StringComparison.OrdinalIgnoreCase) ||
                        (type.Equals("PLANNER_RESPONSE", StringComparison.OrdinalIgnoreCase) && (hasToolCalls || !status.Equals("DONE", StringComparison.OrdinalIgnoreCase))))
                    {
                        isWorkingStep = true;
                        return;
                    }

                    if (type.Equals("PLANNER_RESPONSE", StringComparison.OrdinalIgnoreCase) &&
                        status.Equals("DONE", StringComparison.OrdinalIgnoreCase) &&
                        !hasToolCalls)
                    {
                        // Only treat as a real final reply if the step actually emitted visible
                        // user-facing response text (not a thinking-only / intermediate planner step!).
                        bool hasVisibleReply = false;
                        foreach (string field in new[] { "response", "text", "content", "message", "final_response" })
                        {
                            if (root.TryGetProperty(field, out var repProp) &&
                                repProp.ValueKind == System.Text.Json.JsonValueKind.String &&
                                !string.IsNullOrWhiteSpace(repProp.GetString()))
                            {
                                hasVisibleReply = true;
                                break;
                            }
                        }
                        if (hasVisibleReply)
                        {
                            isFinalReply = true;
                            replyKey = "ag:" + stepIdx;
                        }
                        else
                        {
                            // Thinking-only step with no visible message yet -> still working!
                            isWorkingStep = true;
                        }
                        return;
                    }
                    return;
                }

                // Claude Code / Codex / Gemini CLI JSONL formats
                string role = root.TryGetProperty("role", out var rp) ? (rp.GetString() ?? "") : "";
                string evType = root.TryGetProperty("type", out var et) ? (et.GetString() ?? "") : "";
                string evStatus = root.TryGetProperty("status", out var es) ? (es.GetString() ?? "") : "";
                string ts = root.TryGetProperty("timestamp", out var tsp) ? tsp.ToString() : lastLine.GetHashCode().ToString();

                if (evType.Equals("error", StringComparison.OrdinalIgnoreCase) ||
                    evType.Equals("aborted", StringComparison.OrdinalIgnoreCase) ||
                    evStatus.Equals("error", StringComparison.OrdinalIgnoreCase) ||
                    evStatus.Equals("stopped", StringComparison.OrdinalIgnoreCase) ||
                    evStatus.Equals("cancelled", StringComparison.OrdinalIgnoreCase))
                {
                    isStopped = true;
                    replyKey = label + "-stop:" + ts;
                    return;
                }

                if (evType.Equals("permission_request", StringComparison.OrdinalIgnoreCase) ||
                    evType.Equals("input_required", StringComparison.OrdinalIgnoreCase) ||
                    evType.Equals("needs_input", StringComparison.OrdinalIgnoreCase) ||
                    evStatus.Equals("waiting_for_user", StringComparison.OrdinalIgnoreCase) ||
                    lastLine.Contains("\"ask_user\"", StringComparison.OrdinalIgnoreCase) ||
                    lastLine.Contains("\"ask_question\"", StringComparison.OrdinalIgnoreCase))
                {
                    isAwaitingInput = true;
                    replyKey = label + "-wait:" + ts;
                    return;
                }

                bool isToolStep = lastLine.Contains("\"tool_use\"", StringComparison.OrdinalIgnoreCase) ||
                                  lastLine.Contains("\"tool_calls\"", StringComparison.OrdinalIgnoreCase) ||
                                  lastLine.Contains("\"function_call\"", StringComparison.OrdinalIgnoreCase) ||
                                  lastLine.Contains("\"tool_result\"", StringComparison.OrdinalIgnoreCase);

                if (role.Equals("user", StringComparison.OrdinalIgnoreCase) ||
                    evType.Equals("user", StringComparison.OrdinalIgnoreCase) ||
                    evType.Equals("progress", StringComparison.OrdinalIgnoreCase) ||
                    isToolStep)
                {
                    isWorkingStep = true;
                    return;
                }

                if (role.Equals("assistant", StringComparison.OrdinalIgnoreCase) ||
                    evType.Equals("assistant", StringComparison.OrdinalIgnoreCase) ||
                    evType.Equals("agent_message", StringComparison.OrdinalIgnoreCase) ||
                    evType.Equals("task_complete", StringComparison.OrdinalIgnoreCase))
                {
                    isFinalReply = true;
                    replyKey = label + ":" + ts;
                }
            }
            catch { }
        }

        // Walking every transcript folder of every coding tool costs seconds of disk
        // work, and it ran whenever the island was open. Twice a minute is enough
        // for a badge, and a frozen run does not read the disk at all.
        private static long _lastTranscriptPollMs;
        private const int TranscriptScanBudget = 1500;

        private static void PollAgentTranscripts(GlobalAppState state, string userProf, long nowMs)
        {
            if (IslandMainForm.FreezeMode) return;
            long nowTick = Environment.TickCount64;
            if (nowTick - _lastTranscriptPollMs < 30000) return;
            _lastTranscriptPollMs = nowTick;
            int scanned = 0;
            // Real turn-completion tracking for Antigravity, Claude Code, Codex, and Gemini CLI via live JSONL logs.
            // Strictly inspects the actual final JSONL step so it NEVER fires while the AI is still thinking/calling tools,
            // NEVER fires when simply opening a chat, and fires ONCE per finished reply (never repeats).
            (string Label, string Root, string Pattern)[] sources =
            {
                ("Antigravity", Path.Combine(userProf, ".gemini", "antigravity", "brain"), "transcript.jsonl"),
                ("Claude Code", Path.Combine(userProf, ".claude", "projects"), "*.jsonl"),
                ("Codex", Path.Combine(userProf, ".codex", "sessions"), "*.jsonl"),
                ("Gemini CLI", Path.Combine(userProf, ".gemini", "tmp"), "*.jsonl")
            };

            foreach (var (label, root, pattern) in sources)
            {
                try
                {
                    if (!Directory.Exists(root)) continue;

                    string newestPath = "";
                    DateTime newestUtc = DateTime.MinValue;
                    long newestLen = 0;

                    foreach (string f in Directory.EnumerateFiles(root, pattern, SearchOption.AllDirectories))
                    {
                        if (++scanned > TranscriptScanBudget) break;
                        try
                        {
                            var fi = new FileInfo(f);
                            if (fi.LastWriteTimeUtc > newestUtc)
                            {
                                newestUtc = fi.LastWriteTimeUtc;
                                newestPath = f;
                                newestLen = fi.Length;
                            }
                        }
                        catch { }
                    }
                    if (string.IsNullOrEmpty(newestPath)) continue;

                    if (!_transcriptTrackers.TryGetValue(label, out var tr))
                    {
                        tr = new TranscriptTracker();
                        _transcriptTrackers[label] = tr;
                    }

                    if (!tr.BaselineSet)
                    {
                        // Record initial state silently so startup or opening an existing chat never triggers an alert
                        tr.BaselineSet = true;
                        tr.FilePath = newestPath;
                        tr.LastLength = newestLen;
                        tr.LastNotifiedLength = newestLen;
                        string initTail = ReadLastNonEmptyJsonLine(newestPath);
                        ClassifyTranscriptTail(label, initTail, out _, out _, out _, out _, out string initKey);
                        tr.LastNotifiedKey = initKey;
                        continue;
                    }

                    // If user switched to another existing chat file, adopt it as baseline without notifying
                    if (!string.Equals(tr.FilePath, newestPath, StringComparison.OrdinalIgnoreCase))
                    {
                        tr.FilePath = newestPath;
                        tr.LastLength = newestLen;
                        tr.SawActiveTurn = false;
                        string swTail = ReadLastNonEmptyJsonLine(newestPath);
                        ClassifyTranscriptTail(label, swTail, out bool swWork, out _, out _, out _, out string swKey);
                        if (swWork) tr.SawActiveTurn = true;
                        else { tr.LastNotifiedLength = newestLen; tr.LastNotifiedKey = swKey; }
                        continue;
                    }

                    // If a final reply was previously seen and has now settled for 3.5s without new activity, fire ONCE!
                    if (newestLen <= tr.LastLength)
                    {
                        if (!string.IsNullOrEmpty(tr.PendingReplyKey) && tr.SawActiveTurn &&
                            (nowMs - tr.PendingReplySinceMs) >= 3500)
                        {
                            bool pStop = tr.PendingStopped;
                            bool pWait = tr.PendingAwaitingInput;
                            tr.SawActiveTurn = false;
                            tr.LastNotifiedLength = tr.PendingReplyLength;
                            tr.LastNotifiedKey = tr.PendingReplyKey;
                            tr.PendingReplyKey = "";
                            tr.PendingReplySinceMs = 0;

                            if (pStop)
                            {
                                string promptSub = ExtractLatestUserPromptPreview(newestPath, label);
                                if (string.IsNullOrEmpty(promptSub)) promptSub = "Stopped unexpectedly";
                                UpsertAgentSessionInternal(state, label, promptSub, "Stopped", 0, false, false,
                                    source: "file", processId: 0, filePath: newestPath, workspace: label, suppressNotify: true);
                                TriggerAgentAlert(state, label, $"{label} stopped", promptSub, AgentStoppedColor);
                            }
                            else if (pWait)
                            {
                                string promptSub = ExtractLatestUserPromptPreview(newestPath, label);
                                if (string.IsNullOrEmpty(promptSub)) promptSub = "Awaiting your input";
                                UpsertAgentSessionInternal(state, label, promptSub, "Needs input", 90, true, true,
                                    source: "file", processId: 0, filePath: newestPath, workspace: label, suppressNotify: true);
                                TriggerAgentAlert(state, label, $"{label} needs input", promptSub, AgentNeedsInputColor);
                            }
                            else
                            {
                                string promptSub = ExtractLatestUserPromptPreview(newestPath, label);
                                if (string.IsNullOrEmpty(promptSub)) promptSub = "Ready for your reply";
                                UpsertAgentSessionInternal(state, label, promptSub, "Done", 100, true, false,
                                    source: "file", processId: 0, filePath: newestPath, workspace: label, suppressNotify: true);
                                TriggerAgentAlert(state, label, $"{label} finished", promptSub, AgentFinishedColor);
                            }
                        }
                        continue;
                    }
                    tr.LastLength = newestLen;

                    string tailLine = ReadLastNonEmptyJsonLine(newestPath);
                    ClassifyTranscriptTail(label, tailLine, out bool isWorking, out bool isFinalReply, out bool isAwaitingInput, out bool isStopped, out string replyKey);

                    if (isWorking)
                    {
                        tr.SawActiveTurn = true;
                        // Cancel any pending done alert because the agent kept working/thinking!
                        tr.PendingReplyKey = "";
                        tr.PendingReplySinceMs = 0;
                        UpsertAgentSessionInternal(state, label, "Working on your request…", "Working", 65, false, false,
                            source: "file", processId: 0, filePath: newestPath, workspace: label);
                    }
                    else if ((isFinalReply || isAwaitingInput || isStopped) && tr.SawActiveTurn &&
                             newestLen != tr.LastNotifiedLength &&
                             (string.IsNullOrEmpty(replyKey) || !string.Equals(replyKey, tr.LastNotifiedKey, StringComparison.Ordinal)))
                    {
                        // Stage the completion and wait 3.5s to ensure the agent isn't mid-thought or starting another tool step.
                        tr.PendingReplyKey = string.IsNullOrEmpty(replyKey) ? (label + ":" + newestLen) : replyKey;
                        tr.PendingReplyLength = newestLen;
                        tr.PendingReplySinceMs = nowMs;
                        tr.PendingAwaitingInput = isAwaitingInput;
                        tr.PendingStopped = isStopped;
                    }
                }
                catch { }
            }
        }

        private static int _pollAgentsRunning = 0;

        public static void PollCodingAgents(GlobalAppState state)
        {
            // Always run directory & process scanning on a background thread so UI clicks/tab switches never freeze!
            if (Interlocked.Exchange(ref _pollAgentsRunning, 1) != 0) return;
            _ = Task.Run(() =>
            {
                try
                {
                    PollCodingAgentsCore(state);
                }
                catch { }
                finally
                {
                    Interlocked.Exchange(ref _pollAgentsRunning, 0);
                }
            });
        }

        /// <summary>
        /// Waits until the background agent poll started by <see cref="PollCodingAgents"/> has
        /// finished, so callers that read state.Agents straight after a poll see its result.
        /// </summary>
        public static bool WaitForAgentPoll(int timeoutMs = 8000)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (Volatile.Read(ref _pollAgentsRunning) != 0)
            {
                if (sw.ElapsedMilliseconds > timeoutMs) return false;
                Thread.Sleep(10);
            }
            return true;
        }

        private static void PollCodingAgentsCore(GlobalAppState state)
        {
            try
            {
                long nowMs = ConfigManager.GetTickMs();
                string userProf = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                PollAgentTranscripts(state, userProf, nowMs);
                string[] statusPaths =
                {
                    Path.Combine(userProf, ".freebuff", "status.json"),
                    Path.Combine(userProf, ".claude", "status.json"),
                    Path.Combine(userProf, ".codex", "status.json"),
                    Path.Combine(userProf, ".gemini", "antigravity", "status.json"),
                    Path.Combine(AppContext.BaseDirectory, "freebuff_status.json")
                };

                var activeFilePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                bool freeBuffFileActive = false;
                foreach (string sp in statusPaths)
                {
                    if (!File.Exists(sp)) continue;
                    activeFilePaths.Add(sp);
                    if (ParseFreeBuffStatusFile(state, sp)) freeBuffFileActive = true;
                }

                // Prune deleted/stale status files before process scan so process fallback can take over cleanly
                lock (state.SyncRoot)
                {
                    for (int i = state.Agents.Count - 1; i >= 0; --i)
                    {
                        var a = state.Agents[i];
                        if (a.Source == "file")
                        {
                            if (!string.IsNullOrEmpty(a.FilePath) && !activeFilePaths.Contains(a.FilePath))
                                state.Agents.RemoveAt(i);
                            else if (a.Status.Equals("Done", StringComparison.OrdinalIgnoreCase) && (nowMs - a.UpdatedMs) > 600_000)
                                state.Agents.RemoveAt(i);
                        }
                    }
                }

                var agentProcs = new List<(string procName, string label)>
                {
                    ("freebuff", "Free Buff"),
                    ("free-buff", "Free Buff"),
                    ("buff", "Free Buff"),
                    ("claude", "Claude Code"),
                    ("codex", "Codex"),
                    ("antigravity", "Antigravity"),
                    ("hermes", "Hermes")
                };

                lock (state.SyncRoot)
                {
                    if (state.Settings.CustomCodingAgents != null)
                    {
                        foreach (string custom in state.Settings.CustomCodingAgents)
                        {
                            if (string.IsNullOrWhiteSpace(custom)) continue;
                            string proc = Path.GetFileNameWithoutExtension(custom.Trim());
                            if (!string.IsNullOrEmpty(proc)) agentProcs.Add((proc, proc));
                        }
                    }
                }

                var activeProcessIds = new HashSet<int>();
                var activeLabels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var (procName, label) in agentProcs)
                {
                    Process[] procs = null;
                    try { procs = Process.GetProcessesByName(procName); } catch { }
                    if (procs == null || procs.Length == 0) continue;

                    int chosenPid = 0;
                    string chosenStep = "Session open (idle)";
                    bool processWorking = false;
                    long busyForLabelMs = 0;
                    uint fgPid = 0;
                    try
                    {
                        IntPtr fgHwnd = Win32Layered.GetForegroundWindow();
                        if (fgHwnd != IntPtr.Zero) Win32Layered.GetWindowThreadProcessId(fgHwnd, out fgPid);
                    }
                    catch { }
                    bool labelIsForeground = false;
                    foreach (var p in procs)
                    {
                        try
                        {
                            if (p.HasExited) continue;
                            activeProcessIds.Add(p.Id);
                            if (fgPid != 0 && p.Id == (int)fgPid) labelIsForeground = true;
                            if (chosenPid == 0) chosenPid = p.Id;
                            if (!string.IsNullOrWhiteSpace(p.MainWindowTitle))
                            {
                                chosenPid = p.Id;
                                chosenStep = p.MainWindowTitle.Trim();
                            }

                            bool thisWorking = false;
                            TimeSpan cpuNow = p.TotalProcessorTime;
                            if (_agentCpuCache.TryGetValue(p.Id, out var prev) && nowMs > prev.TickMs)
                            {
                                double wallMs = (nowMs - prev.TickMs) * Math.Max(1, Environment.ProcessorCount);
                                double cpuPct = (cpuNow - prev.Cpu).TotalMilliseconds / wallMs * 100.0;
                                // Raised from 1.5% to 4.5% so idle TUI/Electron/Node repaints never false-trigger
                                if (cpuPct > 4.5) thisWorking = true;
                            }
                            _agentCpuCache[p.Id] = (cpuNow, nowMs);

                            // How long this agent process has actually been working. An
                            // empty prompt that briefly pegs the CPU at startup is far
                            // shorter than a real turn, so it never arms the alert.
                            if (thisWorking)
                            {
                                processWorking = true;
                                if (!_agentBusySinceMs.TryGetValue(p.Id, out long busySince))
                                {
                                    busySince = nowMs;
                                    _agentBusySinceMs[p.Id] = busySince;
                                }
                                busyForLabelMs = Math.Max(busyForLabelMs, nowMs - busySince);
                            }
                            else if (_agentBusySinceMs.TryGetValue(p.Id, out long busySince))
                            {
                                busyForLabelMs = Math.Max(busyForLabelMs, nowMs - busySince);
                                _agentBusySinceMs.Remove(p.Id);
                            }
                        }
                        catch { }
                        finally { p.Dispose(); }
                    }

                    if (chosenPid > 0)
                    {
                        activeLabels.Add(label);
                        // Never overwrite agents tracked via real JSONL transcripts (Antigravity, Claude Code, Codex, Gemini CLI)
                        // or active Free Buff status files with the noisy process-CPU heuristic.
                        bool trackedByTranscript = _transcriptTrackers.TryGetValue(label, out var trk) && trk.BaselineSet;
                        bool skipOverwrite = trackedByTranscript || (label.Equals("Free Buff", StringComparison.OrdinalIgnoreCase) && freeBuffFileActive);
                        if (!skipOverwrite)
                        {
                            lock (state.SyncRoot)
                            {
                                var exApi = state.Agents.Find(a => a.AgentType.Equals(label, StringComparison.OrdinalIgnoreCase));
                                if (exApi != null && exApi.Source == "api" && (nowMs - exApi.UpdatedMs) < 30_000)
                                {
                                    exApi.ProcessId = chosenPid;
                                    skipOverwrite = true;
                                }
                            }
                        }
                        if (skipOverwrite)
                        {
                            lock (state.SyncRoot)
                            {
                                var ex = state.Agents.Find(a => a.AgentType.Equals(label, StringComparison.OrdinalIgnoreCase));
                                if (ex != null && ex.ProcessId <= 0) ex.ProcessId = chosenPid;
                            }
                        }
                        else
                        {
                            if (!_processNotifyLatches.TryGetValue(label, out var latch))
                            {
                                latch = new ProcessNotifyLatch();
                                _processNotifyLatches[label] = latch;
                            }
                            uint curInputTick = GetLastUserInputTick();
                            // Re-arm ONLY after the user actually interacts with this agent's window
                            if (latch.Disarmed && labelIsForeground && curInputTick != 0 && curInputTick != latch.LastInputTickAtNotify)
                            {
                                latch.Disarmed = false;
                            }

                            bool wasWorking = false;
                            bool priorNeedsInput = false;
                            lock (state.SyncRoot)
                            {
                                var prevAg = state.Agents.Find(a => a.AgentType.Equals(label, StringComparison.OrdinalIgnoreCase));
                                wasWorking = prevAg != null && prevAg.Status.Equals("Working", StringComparison.OrdinalIgnoreCase);
                                priorNeedsInput = prevAg != null && prevAg.NeedsInput;
                            }
                            // Never fire false "finished" toasts purely from a process-CPU dip (e.g. FreeBuff
                            // sitting at 0% CPU while waiting on an LLM to finish thinking!). Only real transcript
                            // or explicit status.json updates trigger completion popups.
                            UpsertAgentSessionInternal(state, label, chosenStep,
                                processWorking ? "Working" : "Idle",
                                -1, false, false,
                                source: "process", processId: chosenPid, filePath: "", workspace: "Local PC",
                                suppressNotify: true);
                        }
                    }
                }

                var stalePids = new List<int>();
                foreach (int pid in _agentCpuCache.Keys)
                {
                    if (!activeProcessIds.Contains(pid)) stalePids.Add(pid);
                }
                foreach (int pid in stalePids) { _agentCpuCache.Remove(pid); _agentBusySinceMs.Remove(pid); }

                // Prune exited processes & stale API sessions (alert red if an actively working agent shut off unexpectedly)
                List<string> stoppedAgents = null;
                lock (state.SyncRoot)
                {
                    for (int i = state.Agents.Count - 1; i >= 0; --i)
                    {
                        var a = state.Agents[i];
                        if (a.Source == "process")
                        {
                            bool stillAlive = a.ProcessId > 0
                                ? activeProcessIds.Contains(a.ProcessId)
                                : activeLabels.Contains(a.AgentType);
                            if (!stillAlive)
                            {
                                if (a.Status.Equals("Working", StringComparison.OrdinalIgnoreCase))
                                {
                                    stoppedAgents ??= new List<string>();
                                    stoppedAgents.Add(a.AgentType);
                                }
                                state.Agents.RemoveAt(i);
                            }
                        }
                        else if (a.Source == "api")
                        {
                            if (a.Status.Equals("Done", StringComparison.OrdinalIgnoreCase) && (nowMs - a.UpdatedMs) > 120_000)
                            {
                                state.Agents.RemoveAt(i);
                            }
                        }
                    }
                }
                if (stoppedAgents != null)
                {
                    foreach (string agentName in stoppedAgents)
                    {
                        TriggerAgentAlert(state, agentName, $"{agentName} stopped", "Process closed unexpectedly", AgentStoppedColor);
                    }
                }
            }
            catch { }
        }

        private static bool ParseFreeBuffStatusFile(GlobalAppState state, string sp)
        {
            try
            {
                string content = File.ReadAllText(sp);
                if (string.IsNullOrWhiteSpace(content)) return false;

                using var doc = JsonDocument.Parse(content);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return false;

                string status = GetJsonString(root, "status") ?? "Working";
                string step = GetJsonString(root, "step")
                           ?? GetJsonString(root, "current_step")
                           ?? GetJsonString(root, "action")
                           ?? "Active Free Buff coding session";
                string workspace = GetJsonString(root, "workspace") ?? "Workspace";
                int progress = GetJsonInt(root, "progress", -1);
                int pid = GetJsonInt(root, "pid", 0);
                bool almost = GetJsonBool(root, "almost_done") ||
                              status.Contains("almost", StringComparison.OrdinalIgnoreCase);
                bool input = GetJsonBool(root, "needs_input") ||
                             status.Contains("input", StringComparison.OrdinalIgnoreCase) ||
                             status.Contains("approval", StringComparison.OrdinalIgnoreCase);

                if (pid > 0)
                {
                    try
                    {
                        using var p = Process.GetProcessById(pid);
                        if (p.HasExited) return false;
                    }
                    catch { return false; }
                }

                string displayStatus = input ? "Needs input" : (almost ? "Almost done" : status);
                UpsertAgentSessionInternal(state, "Free Buff", step, displayStatus,
                    almost && progress < 0 ? 90 : progress, almost, input,
                    source: "file", processId: pid, filePath: sp, workspace: workspace);
                return true;
            }
            catch { return false; }
        }

        private static string GetJsonString(JsonElement obj, string name)
            => obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

        private static int GetJsonInt(JsonElement obj, string name, int fallback)
            => obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int v) ? v : fallback;

        private static bool GetJsonBool(JsonElement obj, string name)
        {
            if (!obj.TryGetProperty(name, out var el)) return false;
            if (el.ValueKind == JsonValueKind.True) return true;
            if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int v)) return v != 0;
            if (el.ValueKind == JsonValueKind.String)
                return el.GetString()?.Equals("true", StringComparison.OrdinalIgnoreCase) == true || el.GetString() == "1";
            return false;
        }

        public static void UpsertAgentSession(
            GlobalAppState state, string agentType, string step, string status,
            int progress, bool almostDone, bool needsInput)
        {
            UpsertAgentSessionInternal(state, agentType, step, status, progress, almostDone, needsInput,
                source: "api", processId: 0, filePath: "", workspace: "Workspace");
        }

        private static void UpsertAgentSessionInternal(
            GlobalAppState state, string agentType, string step, string status,
            int progress, bool almostDone, bool needsInput,
            string source, int processId, string filePath, string workspace,
            bool suppressNotify = false)
        {
            bool shouldNotify = false;
            Color notifyColor = AgentFinishedColor;
            string notifyTitle = $"{agentType} finished";
            string notifySub = string.IsNullOrWhiteSpace(step) ? "Ready for your reply" : step;

            lock (state.SyncRoot)
            {
                AgentSessionItem existing = state.Agents.Find(a => a.AgentType.Equals(agentType, StringComparison.OrdinalIgnoreCase));
                bool wasWorking = existing != null && string.Equals(existing.Status, "Working", StringComparison.OrdinalIgnoreCase);
                bool newlyNeedsInput = needsInput && (existing == null || !existing.NeedsInput);
                string statusLower = (status ?? "").ToLowerInvariant();
                bool isStoppedStatus = statusLower.Contains("stop") || statusLower.Contains("error") || statusLower.Contains("fail") || statusLower.Contains("crash") || statusLower.Contains("abort");
                bool isDoneStatus = statusLower.Contains("done") || statusLower.Contains("finish") || statusLower.Contains("complete");

                if (existing != null)
                {
                    existing.Status = status;
                    if (!string.IsNullOrEmpty(step)) existing.CurrentStep = step;
                    if (!string.IsNullOrEmpty(workspace)) existing.Workspace = workspace;
                    existing.ProgressPercent = progress;
                    existing.IsAlmostDone = almostDone;
                    existing.NeedsInput = needsInput;
                    if (processId > 0) existing.ProcessId = processId;
                    if (!string.IsNullOrEmpty(filePath)) existing.FilePath = filePath;
                    // Promote "file" or "api" over "process", never downgrade "file"/"api" to "process"
                    if (source == "api" || source == "file" || existing.Source == "process") existing.Source = source;
                    existing.UpdatedMs = ConfigManager.GetTickMs();
                }
                else
                {
                    state.Agents.Add(new AgentSessionItem
                    {
                        AgentType = agentType,
                        Workspace = string.IsNullOrEmpty(workspace) ? "Workspace" : workspace,
                        CurrentStep = step,
                        Status = status,
                        ProgressPercent = progress,
                        IsAlmostDone = almostDone,
                        NeedsInput = needsInput,
                        ProcessId = processId,
                        Source = source,
                        FilePath = filePath ?? "",
                        UpdatedMs = ConfigManager.GetTickMs()
                    });
                }

                // Only notify ONCE when an agent transitions from Working -> Stopped / Needs input / Done
                if (!suppressNotify && wasWorking && (isStoppedStatus || newlyNeedsInput || isDoneStatus))
                {
                    long nowNotify = ConfigManager.GetTickMs();
                    if (!_lastAgentDoneNotifyMs.TryGetValue(agentType, out long prevMs) || nowNotify - prevMs > 45000)
                    {
                        _lastAgentDoneNotifyMs[agentType] = nowNotify;
                        shouldNotify = true;
                        if (isStoppedStatus)
                        {
                            notifyColor = AgentStoppedColor;
                            notifyTitle = $"{agentType} stopped";
                            notifySub = string.IsNullOrWhiteSpace(step) ? "Stopped unexpectedly" : step;
                        }
                        else if (needsInput && !isDoneStatus)
                        {
                            notifyColor = AgentNeedsInputColor;
                            notifyTitle = $"{agentType} needs input";
                            notifySub = string.IsNullOrWhiteSpace(step) ? "Awaiting your input" : step;
                        }
                        else
                        {
                            notifyColor = AgentFinishedColor;
                            notifyTitle = $"{agentType} finished";
                            notifySub = string.IsNullOrWhiteSpace(step) ? "Ready for your reply" : step;
                        }
                    }
                }
            }

            if (shouldNotify)
            {
                TriggerAgentAlert(state, agentType, notifyTitle, notifySub, notifyColor, processId: processId);
            }
        }

        private static readonly Dictionary<string, long> _lastAgentDoneNotifyMs = new(StringComparer.OrdinalIgnoreCase);
    }
}
