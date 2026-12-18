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
using OpenPixel.Accessibility;
using OpenPixel.Core;
using OpenPixel.Rendering;
using OpenPixel.Services;
using OpenPixel.UI;

namespace OpenPixel
{
    public sealed partial class IslandMainForm : Form
    {
        /// <summary>
        /// An open island with nothing to show: no media, no microphone, no toast,
        /// no terminal output, no pointer over it and no input for a second. It only
        /// needs a frame when a minute changes (or on the faster cadence for the
        /// theme ambience, pixel pet or a focus countdown).
        /// </summary>
        internal bool IslandIsStillNow()
        {
            if (FreezeMode) return _state.IslandOpen && !_state.PointerInsideIsland;
            // A pointer parked over an open island is still once it has not moved
            // for the same 800 ms. The first mouse move records input again and
            // wakes the live hover cadence, so hover feedback stays immediate.
            return _state.IslandOpen
                && !_state.IsThemeBlending
                && !_state.Media.IsPlaying
                && !_state.Sensors.MicActive
                && !(_state.ToastActive && !_state.ToastIsReminder)
                && !_state.InlineInputActive
                && !_state.ReminderComposerOpen
                && _state.ActivePanel != PanelId.Terminal
                && (_lastUserInputMs == 0 || Environment.TickCount64 - _lastUserInputMs > 800);
        }
        public static string StillGateDebug = "";

        // Milliseconds from now until the wall-clock minute changes. The extra margin
        // in MillisecondsToNextMinuteWake keeps the timer from firing just before
        // the minute rolls over so the painted clock always shows the new minute.
        public static int MillisecondsUntilNextMinute(DateTime now) =>
            Math.Max(1, 60000 - (now.Second * 1000 + now.Millisecond));

        public static int MillisecondsToNextMinuteWake(DateTime now) =>
            Math.Clamp(MillisecondsUntilNextMinute(now) + 20, 20, 60020);

        internal static bool IsMinuteClockWidgetId(string? id) =>
            id is "dayclock" or "flipclock" or "clock" or "worldclock";

        private static long CurrentMinuteKey() => DateTime.Now.Ticks / TimeSpan.TicksPerMinute;

        private void InvalidateStillGate()
        {
            _lastStillFrameMs = 0;
            _lastStillClockMinute = -1;
            _lastStillSignature = "";
        }

        // Everything a still open island can draw that is not the minute clock.
        // Background pollers call NotifyUiWake and the 1 Hz timer runs every second
        // even while the animation timer sleeps; comparing this small signature lets
        // them repaint a real change (volume slider, paused card, focus ring) without
        // waking the island when nothing visible moved.
        private string StillVisibleSignature()
        {
            var st = _state;
            var s = st.Settings;
            return string.Join("|",
                ((int)st.ActivePanel).ToString(),
                st.ActivePinnedWidgetId ?? "",
                s.WidgetsTabbedMode ? s.ActiveWidgetTabIndex.ToString() : "",
                st.ShowRemindersInWidgets ? "rem" : "",
                st.ReminderComposerOpen ? "composer" : "",
                st.InlineInputActive ? "input" : "",
                ((int)s.Theme).ToString(),
                s.Use24HourClock ? "24h" : "12h",
                s.DayClockShowDashes ? "dashes" : "",
                s.DayClockAccentColorArgb.ToString(),
                s.WorldClockCity ?? "",
                s.WorldClockOffsetHours.ToString(),
                string.Join(",", s.IslandWidgets ?? new List<string>()),
                st.Media.HasSession ? "media" : "",
                st.Media.IsPlaying ? "playing" : "",
                st.Media.Title ?? "",
                st.Media.Artist ?? "",
                st.Sensors.MicActive ? "mic" : "",
                st.Sensors.CamActive ? "cam" : "",
                st.Sensors.ScreenActive ? "screen" : "",
                st.ToastActive ? ((int)st.ToastPopupType).ToString() + (st.ToastIsReminder ? "r" : "") +
                                  (st.ToastTitle ?? "") + (st.ToastSubtitle ?? "") : "",
                ((int)MathF.Round(st.VolumeLevel.Value * 100.0f)).ToString(),
                st.MasterOutputMuted ? "muted" : "",
                st.FocusTimerRunning ? "focus" : "",
                st.FocusTimerRemainingSec.ToString(),
                st.IsRecordingScreen ? "rec" : "",
                st.ObsRecordingActive ? "obs" : "",
                (_focusId ?? "") + (_focusVisible ? "*" : ""));
        }

        private bool StillVisibleChanged() =>
            !string.Equals(StillVisibleSignature(), _lastStillSignature, StringComparison.Ordinal);

        private void SleepStillClock()
        {
            StopAnimTimer();
            if (!_stillClockTimer.Enabled) ArmStillClockTimer();
        }

        // Repaint a sleeping clock-only island when the minute rolled over or a
        // visible value changed. A visible change gets the live cadence for a
        // moment so its spring settles before the island sleeps again.
        private bool WakeStillClockIfDue()
        {
            if (!IslandIsStillClockOnly()) return false;
            bool minuteDue = CurrentMinuteKey() != _lastStillClockMinute;
            bool visibleChanged = StillVisibleChanged();
            if (!minuteDue && !visibleChanged) return false;
            if (visibleChanged)
            {
                NoteUserInput();
                StartAnimTimer();
            }
            RenderIslandNow();
            return true;
        }

        private void ArmStillClockTimer()
        {
            if (IsDisposed || !IsHandleCreated) return;
            _stillClockTimer.Stop();
            _stillClockTimer.Interval = MillisecondsToNextMinuteWake(DateTime.Now);
            _stillClockTimer.Start();
        }

        private void DisarmStillClockTimer()
        {
            if (_stillClockTimer.Enabled) _stillClockTimer.Stop();
        }

        // The fast cadences a still open island can need: theme ambience / lyrics
        // loader / pixel pet at 4 Hz, and anything that shows a live countdown or
        // stat at 1 Hz. Everything else only changes when a minute rolls over.
        private bool StillNeedsQuarterCadence() =>
            AmbienceShouldAnimate() || _state.Media.LyricsFetching ||
            _state.Settings.RestingMode == RestingInfoMode.PixelPet;

        private int StillOpenClockMs => StillNeedsQuarterCadence() ? 250 : 1000;

        private bool WidgetsShowOnlyMinuteClocks()
        {
            var s = _state.Settings;
            if (_state.ShowRemindersInWidgets || _state.ReminderComposerOpen) return false;
            if (!string.IsNullOrEmpty(_state.ActivePinnedWidgetId))
                return IsMinuteClockWidgetId(_state.ActivePinnedWidgetId);
            string[] defaults = { "calendar", "focus", "weather", "stats" };
            var chosen = s.IslandWidgets != null && s.IslandWidgets.Count > 0 ? s.IslandWidgets : null;
            if (s.WidgetsTabbedMode)
            {
                int count = chosen?.Count ?? defaults.Length;
                if (count <= 0) return false;
                int idx = Math.Clamp(s.ActiveWidgetTabIndex, 0, count - 1);
                return IsMinuteClockWidgetId(chosen != null ? chosen[idx] : defaults[idx]);
            }
            if (chosen == null) return false;
            foreach (string wid in chosen)
                if (!IsMinuteClockWidgetId(wid)) return false;
            return chosen.Count > 0;
        }

        private bool StillNeedsSecondCadence()
        {
            if (StillNeedsQuarterCadence()) return false;
            if (_state.FocusTimerRunning && !_state.Media.IsPlaying) return true;
            if (_state.IsRecordingScreen || _state.ObsRecordingActive) return true;
            if (_state.Media.HasSession) return true; // paused media visuals/visualizer
            string? pinned = _state.ActivePinnedWidgetId;
            if (_state.ActivePanel == PanelId.Widgets)
                return !WidgetsShowOnlyMinuteClocks();
            // The default resting-open card (Music with nothing playing) is static;
            // all other panels keep the old 1 s refresh for background updates.
            if (_state.ActivePanel == PanelId.Music)
                return _state.Media.LyricsFetching;
            return string.IsNullOrEmpty(pinned);
        }

        // True only for a still open island whose visible content is a minute clock
        // (or the static "Nothing playing" card): it can sleep until the next minute.
        private bool IslandIsStillClockOnly()
        {
            if (!IslandIsStillNow()) return false;
            if (_state.ToastActive || _state.InlineInputActive || _state.ReminderComposerOpen) return false;
            if (StillNeedsQuarterCadence() || StillNeedsSecondCadence()) return false;
            if (_state.ActivePanel == PanelId.Widgets) return WidgetsShowOnlyMinuteClocks();
            return _state.ActivePanel == PanelId.Music &&
                   !_state.Media.HasSession && !_state.Media.LyricsFetching;
        }

        private bool StillOpenFrameDue(long nowMs)
        {
            if (!IslandIsStillNow()) return true;
            if (IslandIsStillClockOnly())
            {
                if (AnyVisibleMotion(tally: false)) return true;
                return CurrentMinuteKey() != _lastStillClockMinute || StillVisibleChanged();
            }
            return nowMs - _lastStillFrameMs >= StillOpenClockMs;
        }

        // ---- --idle-freeze -------------------------------------------------
        // A known state to measure in: open, nothing playing, no microphone, no
        // toast, no terminal, pointer away, no capture. Every frame drawn while
        // frozen prints the line that asked for it, so a stray frame names itself.
        public static bool FreezeMode;
        public static long FreezeStartMs;
        private static int _freezeFrames;
        public static int FreezeWindowFrames;
        private static void NoteUserInput() => _lastUserInputMs = Environment.TickCount64;
        private float _cachedAudioPeak = 0.0f;
        private float _cachedMicPeak = 0.0f;

        private void ScheduleIslandFrame()
        {
            if (_islandFrameScheduled || IsDisposed || !IsHandleCreated) return;
            _islandFrameScheduled = true;
            try
            {
                BeginInvoke(new Action(() =>
                {
                    _islandFrameScheduled = false;
                    if (!IsDisposed) { FramesFromSchedule++; _countedFrame = true; RenderIslandNow(); }
                }));
            }
            catch { _islandFrameScheduled = false; }
        }

        private const int HK_OPEN_ISLAND  = 1001; // Ctrl+Alt+N
        private const int HK_PLAY_PAUSE   = 1002; // Ctrl+Alt+P (/support Section 9)
        private const int HK_MUTE_MIC     = 1003; // Ctrl+Alt+M
        private const int HK_HIDE_ISLAND  = 1004; // Ctrl+Alt+H
        private const int HK_SCREENSHOT   = 1005; // Ctrl+Alt+S (/support Section 9)
        private const int HK_COLOR_PICKER = 1006; // Ctrl+Alt+C (/support Section 9)
        private const int HK_PHOTO_MODE   = 1007; // Ctrl+Alt+L (Screenshot Mode bypass for Snipping Tool)
        private const int HK_WALLPAPER_PK = 1008; // Ctrl+Alt+W (Desktop Wallpaper Picker)
        private const int HK_RADIAL_SECRET = 1009;
        private const int HK_QUICK_START  = 1010; // Alt+Space (customizable)
        private const int HK_SLOT_BASE    = 1011; // Ctrl+Alt+1..6

        private void StepSpringsAndRender()
        {
            // Watching the clock is the only thing a still island does. Four frames
            // a second catch every change of a minute, and no spring or ambience can
            // push it back to 45 frames a second.
            long stillNow = Environment.TickCount64;
            bool stillOpen = IslandIsStillNow();
            StillGateDebug = $"open={_state.IslandOpen} playing={_state.Media.IsPlaying} mic={_state.Sensors.MicActive} " +
                $"toast={_state.ToastActive}/{_state.ToastIsReminder} panel={_state.ActivePanel} hover={_state.PointerInsideIsland} " +
                $"lastInput={(_lastUserInputMs == 0 ? -1 : stillNow - _lastUserInputMs)} clockOnly={IslandIsStillClockOnly()}";
            int stillMs = StillOpenClockMs;
            if (stillOpen && !StillOpenFrameDue(stillNow))
            {
                // A still open island only redraws when it can change. Stop asking
                // DWM for blanks while it waits, or the pump would keep queueing
                // frames that return here.
                ++StillSkips;
                _vsyncWake.Reset();
                if (IslandIsStillClockOnly())
                    SleepStillClock();
                else
                {
                    if (_stillClockTimer.Enabled) DisarmStillClockTimer();
                    if (!_animTimer.Enabled) StartAnimTimer();
                    if (_animTimer.Interval != stillMs) _animTimer.Interval = stillMs;
                }
                return;
            }
            long nowTs = Stopwatch.GetTimestamp();
            float dt = _lastAnimTimestamp > 0
                ? Math.Clamp((float)Stopwatch.GetElapsedTime(_lastAnimTimestamp, nowTs).TotalSeconds, 0.001f, 0.05f)
                : 0.016f;
            _lastAnimTimestamp = nowTs;
            float nowSec = (float)Stopwatch.GetElapsedTime(AnimClockStart, nowTs).TotalSeconds;

            // Two COM level probes per frame cost more than the springs do. The ear
            // cannot hear a 40 ms old peak, so sample them at 25 Hz and reuse.
            long peakNow = Environment.TickCount64;
            if (peakNow - _lastPeakPollMs >= 40)
            {
                _lastPeakPollMs = peakNow;
                // Reading the render endpoint wakes the audio engine, so it is read
                // only while a level meter or a volume toast is on screen.
                bool showsLevelNow = !FreezeMode && _state.IslandOpen &&
                                     (_state.ActivePanel == PanelId.Music || _state.ToastPopupType == TopPopupType.Volume);
                _cachedAudioPeak = (_state.Media.HasSession && _state.Media.IsPlaying && showsLevelNow)
                    ? CoreAudioInterop.TryGetRenderPeakLevel()
                    : 0.0f;
                _cachedMicPeak = (_state.Settings.ShowVoiceWaveBar && !_state.GlobalMicMuted &&
                                  !_state.Discord.InVoice && !WindowsSystemHooks.IsDiscordMicApp(_state.Sensors.MicAppName))
                    ? CoreAudioInterop.TryGetCapturePeakLevel()
                    : 0.0f;
            }
            float liveAudioPeak = _cachedAudioPeak;
            float liveMicPeak = _cachedMicPeak;

            bool moving = false;
            bool springMoving = false;
            int seq0 = TallySeq;
            lock (_state.SyncRoot)
            {
                // Auto-dismiss timed notifications/toasts on the spring tick BEFORE stepping
                // SlimIdleSpring / ToastSpring / PillWidthSpring so the notch ALWAYS returns to
                // idling automatically without requiring a hover.
                if (_state.ToastActive && !_state.ToastIsReminder && ConfigManager.GetTickMs() > _state.ToastExpireMs)
                {
                    _state.ToastActive = false;
                    _state.ToastPopupType = TopPopupType.None;
                    Tally("toastExpiry");
                    moving = true;
                }
                float peakRate = liveAudioPeak > _state.AudioPeakSmoothed ? 28.0f : 10.0f;
                _state.AudioPeakSmoothed += (liveAudioPeak - _state.AudioPeakSmoothed) * (1.0f - MathF.Exp(-dt * peakRate));
                if (_state.AudioPeakSmoothed < 0.002f) _state.AudioPeakSmoothed = 0.0f;

                float micRate = liveMicPeak > _state.MicPeakSmoothed ? 16.0f : 6.5f;
                _state.MicPeakSmoothed += (liveMicPeak - _state.MicPeakSmoothed) * (1.0f - MathF.Exp(-dt * micRate));
                if (_state.MicPeakSmoothed < 0.002f) _state.MicPeakSmoothed = 0.0f;
                _state.MicPeakLevel = _state.MicPeakSmoothed;
                if (_state.MicPeakSmoothed > 0.01f) { Tally("micPeak"); moving = true; }

                float speed = _state.Settings.MotionSpeed == MotionSpeed.Calm ? 0.72f
                            : (_state.Settings.MotionSpeed == MotionSpeed.Quick ? 1.45f : 1.0f);
                bool red = _state.Settings.ReduceMotion;
                SpringSpec openSpec = _state.IslandOpen ? SpringPresets.Open : SpringPresets.Close;
                bool mv1 = _state.OpenSpring.Step(dt, in openSpec, speed, red); springMoving |= mv1;
                bool mv2 = _state.FadeSpring.Step(dt, in SpringPresets.Fade, speed, red); springMoving |= mv2;
                bool mv3 = _state.PanelSpring.Step(dt, in SpringPresets.Panel, speed, red); springMoving |= mv3;

                // Match the reference island.js: fade outgoing tab out quickly, swap ShownPanel,
                // smoothly spring both CardWidthSpring and CardHeightSpring in lockstep, and fade in.
                if (_state.ActivePanel != _state.ShownPanel && _state.PanelSpring.Value < 18.0f)
                {
                    _state.ShownPanel = _state.ActivePanel;
                    float targetW = _state.ShownPanel switch
                    {
                        PanelId.Terminal => DipMetrics.CardWTerminal,
                        PanelId.GitHub => DipMetrics.CardWGitHub,
                        PanelId.Music when _state.ShowLyricsInIsland => 560.0f,
                        _ => 492.0f
                    };
                    float targetH = ThemeSpec.GetExpandedHeight(_state.ShownPanel)
                                  + (_state.ShownPanel == PanelId.Music && _state.ShowLyricsInIsland ? 140.0f : 0.0f);
                    _state.CardWidthSpring.SetTarget(targetW, red);
                    _state.CardHeightSpring.SetTarget(targetH, red);
                    _state.PanelSpring.SetTarget(100.0f, red);
                    moving = true;
                }

                // The Shape setting is the one owner of the silhouette. Opening a notification,
                // applying a profile or a HUD preview used to move this spring to "notch" and
                // nothing put it back, so the floating island style could not be seen again
                // until a restart. Re-assert it every frame.
                float notchTarget = _state.Settings.Shape == IslandShape.Notch ? 100.0f : 0.0f;
                if (MathF.Abs(_state.NotchSpring.Target - notchTarget) > 0.01f)
                    _state.NotchSpring.SetTarget(notchTarget, red);
                bool mv4 = _state.NotchSpring.Step(dt, in SpringPresets.Close, speed, red); springMoving |= mv4;
                // The full notch belongs to the home screen. Any foreground app,
                // flyout, the Start menu, or a window on another monitor leaves the
                // desktop behind and keeps the resting pill in its slim strip.
                // Auto-hide makes the slim strip the resting state over every app;
                // it never hides the window, so the strip stays available to click.
                bool slimOverApps = _state.Settings.NotchAutoHide;
                // Only hold auto-hide off if the user explicitly enabled the voice bar AND hasn't dismissed it,
                // and never block auto-hide over a maximized window so the mic animation never gets in the way!
                bool wantSlimIdle = !_state.IslandOpen &&
                                    slimOverApps &&
                                    _state.IsForegroundMaximized &&
                                    !_state.ToastActive &&
                                    !_state.IsFullscreenGameActive;
                _state.SlimIdleSpring.SetTarget(wantSlimIdle ? 100.0f : 0.0f, red);
                bool mv5 = _state.SlimIdleSpring.Step(dt, in SpringPresets.Close, speed, red); springMoving |= mv5;
                bool mv6 = _state.RecSpring.Step(dt, in SpringPresets.Open, speed, red); springMoving |= mv6;
                bool mv7 = _state.FlipSpring.Step(dt, in SpringPresets.Open, speed, red); springMoving |= mv7;

                // Always keep PlaySpring synced with Media.IsPlaying every frame so play/pause
                // updates instantaneously in-place without waiting for pointer movement.
                _state.PlaySpring.SetTarget(_state.Media.IsPlaying ? 100.0f : 0.0f, red);
                bool mv8 = _state.PlaySpring.StepExponential(dt, 8.0f, speed, red);
                // An exponential step lands close but never exactly: it reported
                // "moving" for ever and kept a still island at 60 Hz.
                if (mv8 && MathF.Abs(_state.PlaySpring.Target - _state.PlaySpring.Value) < 0.5f)
                {
                    _state.PlaySpring.Snap(_state.PlaySpring.Target);
                    mv8 = false;
                }
                springMoving |= mv8;

                // Advance marquee & detect track switches for cover flip / title swap animation.
                if (_state.Media.HasSession)
                {
                    string trackKey = (_state.Media.Title ?? "") + "|" + (_state.Media.Artist ?? "");
                    if (!string.IsNullOrEmpty(_state.LastMediaTrackKey) && _state.LastMediaTrackKey != trackKey)
                    {
                        _state.SwapAtSec = nowSec;
                        _state.MarqueeSec = 0.0f;
                        moving = true;
                    }
                    _state.LastMediaTrackKey = trackKey;
                    if (_state.Media.IsPlaying)
                    {
                        _state.MarqueeSec += dt;
                        // Smooth per-frame playback clock so Spotify lyrics stay millisecond-synced
                        WindowsSystemHooks.AdvanceMediaClockLocked(_state, dt);
                    }
                    int curLyr = _state.Media.ActiveLyricIndex;
                    if (curLyr != _state.LastRestingLyricIndex)
                    {
                        _state.LastRestingLyricIndex = curLyr;
                        _state.RestingLyricChangeSec = nowSec;
                        Tally("lyric");
                        moving = true;
                    }
                    float targetIdx = Math.Max(0, curLyr);
                    if (red || MathF.Abs(targetIdx - _state.LyricsSmoothIndex) > 6.0f)
                        _state.LyricsSmoothIndex = targetIdx;
                    else
                    {
                        _state.LyricsSmoothIndex += (targetIdx - _state.LyricsSmoothIndex) * (1.0f - MathF.Exp(-dt * 11.0f));
                        if (MathF.Abs(targetIdx - _state.LyricsSmoothIndex) > 0.004f) { Tally("lyricSmooth"); moving = true; }
                    }
                }
                else
                {
                    _state.LastMediaTrackKey = "";
                    _state.MarqueeSec = 0.0f;
                }
                if ((nowSec - _state.SwapAtSec) is >= 0.0f and < 0.55f ||
                    (nowSec - _state.PrevKickSec) is >= 0.0f and < 0.48f ||
                    (nowSec - _state.NextKickSec) is >= 0.0f and < 0.48f ||
                    (nowSec - _state.PlayKickSec) is >= 0.0f and < 0.48f)
                {
                    Tally("kick");
                    moving = true;
                }

                float bgTarget = _state.Settings.CardBackground == CardBackgroundMode.AlbumColours ? 1.0f : 0.0f;
                if (red)
                {
                    _state.AlbumBgEase = bgTarget;
                }
                else
                {
                    _state.AlbumBgEase += (bgTarget - _state.AlbumBgEase) * (1.0f - MathF.Exp(-dt * 5.0f));
                    if (MathF.Abs(bgTarget - _state.AlbumBgEase) > 0.004f) { Tally("albumBg"); moving = true; }
                    else _state.AlbumBgEase = bgTarget;
                }
                float morphTarget = _state.Media.IsPlaying ? 0.0f : 1.0f;
                if (red)
                {
                    _state.MorphEase = morphTarget;
                }
                else
                {
                    _state.MorphEase += (morphTarget - _state.MorphEase) * (1.0f - MathF.Exp(-dt * 14.0f));
                    if (MathF.Abs(morphTarget - _state.MorphEase) > 0.004f) { Tally("morph"); moving = true; }
                    else _state.MorphEase = morphTarget;
                }
                bool mv9 = _state.CardWidthSpring.Step(dt, in SpringPresets.Panel, speed, red); springMoving |= mv9;
                bool mv10 = _state.CardHeightSpring.Step(dt, in SpringPresets.Close, speed, red); springMoving |= mv10;
                // WinOrbit-style organic spring morph for resting pill & hardware popup cards
                // (damping ~0.80 on expand for ~1.5% bubble overshoot, ~0.90 on collapse for crisp settle).
                var pillMorphSpec = _state.ToastActive
                    ? new SpringSpec(260.0f, 25.5f, 1.0f)
                    : new SpringSpec(290.0f, 30.5f, 1.0f);
                // The pill is re-targeted from the layout on every frame, so it can sit a
                // fraction of a pixel from its target for ever. That is invisible, and it
                // must not keep the frame loop awake: land on the target instead.
                bool mv11 = _state.PillWidthSpring.Step(dt, in pillMorphSpec, speed, red);
                if (mv11 && MathF.Abs(_state.PillWidthSpring.Target - _state.PillWidthSpring.Value) < 1.0f)
                {
                    _state.PillWidthSpring.Snap(_state.PillWidthSpring.Target);
                    mv11 = false;
                }
                springMoving |= mv11;
                bool mv12 = _state.PillHeightSpring.Step(dt, in pillMorphSpec, speed, red);
                if (mv12 && MathF.Abs(_state.PillHeightSpring.Target - _state.PillHeightSpring.Value) < 1.0f)
                {
                    _state.PillHeightSpring.Snap(_state.PillHeightSpring.Target);
                    mv12 = false;
                }
                springMoving |= mv12;
                _state.ToastSpring.SetTarget(_state.ToastActive ? 100.0f : 0.0f, red);
                bool mv13 = _state.ToastSpring.Step(dt, in SpringPresets.Fade, speed, red); springMoving |= mv13;
                bool mv14 = _state.StepVolumeAndBrightness(dt, speed, red); springMoving |= mv14;
                if (_state.IsThemeBlending) { Tally("blend"); moving = true; }

                float hoverLerp = red ? 1.0f : 1.0f - MathF.Exp(-dt * 12.0f * speed);
                foreach (var kv in _state.HoverTargets)
                {
                    _state.HoverAlphas.TryGetValue(kv.Key, out float cur);
                    float next = red ? kv.Value : cur + (kv.Value - cur) * hoverLerp;
                    // Land on the target once the change is smaller than two percent of
                    // an opacity. A hover target that flips between two values every frame
                    // (the loop button does this) kept arrriving for ever and held the
                    // open island at 60 Hz with a still pointer.
                    if (MathF.Abs(next - kv.Value) < 0.02f)
                    {
                        bool wasOff = MathF.Abs(cur - kv.Value) > 0.02f;
                        next = kv.Value;
                        if (wasOff) { Tally("hoverArrive:" + kv.Key); moving = true; }
                    }
                    else { Tally("hover:" + kv.Key); moving = true; }
                    _state.HoverAlphas[kv.Key] = next;
                }

                // A spring can chase a target that is fed back from its own value, so
                // it reports "moving" for ever with a change far below one pixel. That
                // kept an open, still island repainting ~45 times a second and pinned a
                // full core. Only a change the eye can see keeps the frame loop alive.
                if (!moving && springMoving && AnyVisibleMotion()) moving = true;
                if (moving && TallySeq == seq0) Tally("unattributed");

            }

            AnimTicks++;
            FramesFromTimer++;
            _countedFrame = true;
            RenderIslandNow();

            // Keep the loop alive while a timed toast is active (even under ReduceMotion / battery saver),
            // while a theme cross-fades, an ambience is on screen, or the resting island is breathing.
            bool waitingForToastExpiry = _state.ToastActive && !_state.ToastIsReminder;
            bool clockOnlyNow = IslandIsStillClockOnly() && !moving && !AnyVisibleMotion(tally: false);
            if (clockOnlyNow)
            {
                // Sleep until the wall-clock minute changes (or a visible value
                // changes) instead of ticking the animation timer every second.
                SleepStillClock();
            }
            else if (!moving && !_state.IslandOpen && !_state.IsThemeBlending && !waitingForToastExpiry &&
                !AmbienceShouldAnimate() && !IdleFramesShouldRun())
            {
                if (_stillClockTimer.Enabled) DisarmStillClockTimer();
                StopAnimTimer();
            }
            else
            {
                if (_stillClockTimer.Enabled) DisarmStillClockTimer();
                if (!_animTimer.Enabled) StartAnimTimer();
                // Adaptive frame pacing for maximum snappiness with low CPU/GPU usage:
                // - 120fps (8ms) while springs/hovers/themes are actively moving
                // - ~45fps (22ms) while open with live visualizers/media/toast/terminal
                // - 15fps (66ms) when open & completely settled (cuts idle open CPU by ~75%)
                // - 20fps (50ms) for resting idle breathing, 12fps (80ms) for reduced-motion toast expiry
// Only real content earns the live cadence. The theme ambience used to be
// part of this, so an open island nobody touched drew 45 frames a second for
// as long as it stayed on screen.
                bool liveContent = _state.Media.IsPlaying
                                || _state.Sensors.MicActive
                                || (_state.ToastActive && !_state.ToastIsReminder)
                                || _state.ActivePanel == PanelId.Terminal;
bool ambienceOnly = !liveContent && AmbienceShouldAnimate();
bool needsLiveMotion = liveContent;
                // Use native monitor refresh rate (120Hz/144Hz/240Hz+ via DwmFlush) when Fluid/Balanced
                // acceleration is enabled; Battery saver (MotionSpeed.Calm) or ReduceMotion stays low-power.
                bool highHzAllowed = !_state.Settings.ReduceMotion && _state.Settings.MotionSpeed != MotionSpeed.Calm;
                bool needsHighHz = (moving || _state.IsThemeBlending) && !_state.IsFullscreenGameActive && highHzAllowed;
                // An open island with a still pointer goes quiet after a second: no media, no
                // microphone, no toast, no terminal output, and no pointer or key input. The
                // theme ambience alone is not a reason to draw 45 frames a second.
                bool stillOpenIdle = stillOpen && !moving && !_state.IsThemeBlending && !liveContent;
                if (stillOpenIdle) needsHighHz = false;
                if (moving) ++_framesMoving;
                if (_state.IsThemeBlending) ++_framesBlend;
                if (needsHighHz) ++_framesNhz;
                if (needsHighHz) { ++_wakeSetsHighHz; _vsyncWake.Set(); }
                else { ++_wakeResets; _vsyncWake.Reset(); }

                // The theme ambience keeps the live cadence whenever the island is open, even
                // with a still pointer and nothing playing. Ambience particles at 15 fps look
                // the same, and they stop the open island from drawing 45 frames a second for
                // the whole time it is on screen.
                bool onlyAmbience = needsLiveMotion &&
                                    !(_state.Media.IsPlaying || _state.Sensors.MicActive ||
                                      _state.ToastActive || _state.ActivePanel == PanelId.Terminal);
// 16 ms only while something really moves, 22 ms for live content, 80 ms for
// ambience alone (12 frames a second), StillOpenClockMs for a still open island,
// and 1000 ms (1 Hz) during fullscreen games so we never stall DWM DirectFlip/MPO or GPU FPS!
int wantedInterval = needsHighHz
    ? 16
    : (_state.IslandOpen
        ? (stillOpenIdle ? stillMs : (needsLiveMotion ? 22 : (ambienceOnly ? 80 : 120)))
        : (_state.IsFullscreenGameActive ? 1000 : (_state.ToastActive ? 22 : (ambienceOnly ? 80 : 50))));
                if (waitingForToastExpiry && !moving && (_state.Settings.ReduceMotion || _state.Settings.PauseEffectsOnBattery))
                    wantedInterval = 80;
                if (_animTimer.Interval != wantedInterval) _animTimer.Interval = wantedInterval;
            }
        }

        // True when a spring, a hover fade or a level meter differs from its target by
        // more than the eye can see (about half a pixel). A settled island reports false
        // even while a spring is still chasing a rounded-off target.



        // Frames the island asks for cost about 15 ms each, half of it outside the paint.
        // --idle-test prints which spring keeps the loop awake.
        public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> MotionTally = new();
        private static int TallySeq, _framesMoving, _framesBlend, _framesNhz;
        private static void Tally(string why)
        {
            ++TallySeq;
            MotionTally.AddOrUpdate(why, 1, (_, v) => v + 1);
        }
        public static string MotionTallyText()
        {
            var rows = new List<string>();
            foreach (var kv in MotionTally)
                if (kv.Value > 0) rows.Add(kv.Key + "=" + kv.Value);
            rows.Sort();
            return rows.Count == 0 ? "none" : string.Join(",", rows);
        }

        private bool AnyVisibleMotion(bool tally = true)
        {
            const float eps = 0.40f;
            bool MovedT(Core.Spring sp, string name)
            {
                if (Math.Abs(sp.Target - sp.Value) <= eps) return false;
                if (tally) Tally(name);
                return true;
            }
            var st = _state;
            if (MovedT(st.OpenSpring, "OpenSpring")) return true;
            if (MovedT(st.FadeSpring, "FadeSpring")) return true;
            if (MovedT(st.PanelSpring, "PanelSpring")) return true;
            if (MovedT(st.NotchSpring, "NotchSpring")) return true;
            if (MovedT(st.SlimIdleSpring, "SlimIdleSpring")) return true;
            if (MovedT(st.RecSpring, "RecSpring")) return true;
            if (MovedT(st.FlipSpring, "FlipSpring")) return true;
            if (MovedT(st.PlaySpring, "PlaySpring")) return true;
            if (MovedT(st.CardWidthSpring, "CardWidthSpring")) return true;
            if (MovedT(st.CardHeightSpring, "CardHeightSpring")) return true;
            if (MovedT(st.PillWidthSpring, "PillWidthSpring")) return true;
            if (MovedT(st.PillHeightSpring, "PillHeightSpring")) return true;
            if (MovedT(st.ToastSpring, "ToastSpring")) return true;
            foreach (var kv in st.HoverTargets)
            {
                st.HoverAlphas.TryGetValue(kv.Key, out float cur);
                if (MathF.Abs(kv.Value - cur) > 0.02f) { if (tally) Tally("hover"); return true; }
            }
            if (st.MicPeakSmoothed > 0.01f) { if (tally) Tally("mic"); return true; }
            if (st.AudioPeakSmoothed > 0.01f) { if (tally) Tally("audio"); return true; }
            return false;
        }

        private void EnsureVsyncThreadStarted()
        {
            if (_vsyncThread != null || _vsyncDisposed) return;
            _vsyncThread = new Thread(() =>
            {
                VsyncThreadId = WindowsSystemHooks.CurrentOsThreadId();
                while (!_vsyncDisposed)
                {
                    try { _vsyncWake.Wait(); } catch { break; }
                    if (_vsyncDisposed) break;
                    if (!_vsyncWake.IsSet) continue;
                    // Sync directly to the monitor's native hardware VSync (120Hz / 144Hz / 165Hz / 240Hz / 360Hz)!
                    int hr = DwmFlush();
                    if (hr < 0) Thread.Sleep(4);
                    if (_vsyncDisposed || !_vsyncWake.IsSet) continue;
                    if (Interlocked.CompareExchange(ref _vsyncFrameQueued, 1, 0) == 0)
                    {
                        _vsyncFrameDone.Reset();
                        bool posted = false;
                        try
                        {
                            if (!IsDisposed && IsHandleCreated)
                            {
                                BeginInvoke(new Action(() =>
                                {
                                    try
                                    {
                                        // Run at the monitor's true native refresh rate (120Hz/144Hz/165Hz/240Hz/360Hz)
                                        // via DwmFlush whenever Fluid/Balanced motion is active; skip duplicate frames < 2ms apart.
                                        if (!IsDisposed && Visible && _vsyncWake.IsSet &&
                                            !_state.Settings.ReduceMotion && _state.Settings.MotionSpeed != MotionSpeed.Calm &&
                                            Stopwatch.GetElapsedTime(_lastAnimTimestamp).TotalMilliseconds >= 2.0)
                                        {
                                            _frameStepSource = "vsync";
                                            StepSpringsAndRender();
                                        }
                                    }
                                    finally
                                    {
                                        Interlocked.Exchange(ref _vsyncFrameQueued, 0);
                                        try { _vsyncFrameDone.Set(); } catch { }
                                    }
                                }));
                                posted = true;
                            }
                        }
                        catch
                        {
                        }
                        if (!posted)
                        {
                            Interlocked.Exchange(ref _vsyncFrameQueued, 0);
                            try { _vsyncFrameDone.Set(); } catch { }
                            continue;
                        }
                        // Wait for the UI thread to finish this frame before asking DWM for
                        // the next blank. A slow frame just means fewer high-Hz frames; this
                        // thread must never spin, or it burns a core while the UI catches up.
                        while (!_vsyncDisposed && Volatile.Read(ref _vsyncFrameQueued) != 0)
                        {
                            try { _vsyncFrameDone.Wait(100); } catch { break; }
                        }
                    }
                }
            })
            {
                IsBackground = true,
                Name = "OpenPixelVsyncPump",
                Priority = ThreadPriority.Normal
            };
            _vsyncThread.Start();
        }

        private void StartAnimTimer()
        {
            if (_stillClockTimer != null && _stillClockTimer.Enabled) _stillClockTimer.Stop();
            _animLoopRunning = true;
            EnsureVsyncThreadStarted();
            if (_animTimer.Enabled) return;
            _lastAnimTimestamp = Stopwatch.GetTimestamp();
            Win32Layered.BeginHighResolutionTimer();
            _animTimer.Interval = 16;
            _animTimer.Start();
        }

        private void OnStillClockTick()
        {
            _stillClockTimer.Stop();
            if (IsDisposed || !IsHandleCreated) return;
            long nowMs = Environment.TickCount64;
            if (IslandIsStillClockOnly())
            {
                if (StillOpenFrameDue(nowMs))
                {
                    ++StillMinuteWakes;
                    _frameStepSource = "stillClock";
                    StepSpringsAndRender();
                    if (!IslandIsStillClockOnly())
                    {
                        StartAnimTimer();
                        StepSpringsAndRender();
                    }
                    return;
                }
                // Fired just before the minute rolled over: SleepStillClock arms
                // again for the remaining milliseconds to the real boundary.
                SleepStillClock();
                return;
            }
            StartAnimTimer();
            StepSpringsAndRender();
        }

        private void StopAnimTimer()
        {
            _animLoopRunning = false;
            _vsyncWake.Reset();
            if (!_animTimer.Enabled) return;
            _animTimer.Stop();
            Win32Layered.EndHighResolutionTimer();
            // When the island finishes collapsing to idle (Auto-Hide OR Always-On resting pill),
            // release transient Skia/DIB/wallpaper buffers (DWM retains the rendered layered window cleanly)
            // and trim working set so resting RAM stays minimal.
            if (!_state.IslandOpen && !_state.ToastActive && !_state.PointerInsideIsland)
            {
                if (!Dbg.Off("trimmer")) _renderer.TrimIdleMemory();
                if (!Dbg.Off("trimmer")) MemoryTrimmer.RequestTrim(collect: true, minIntervalMs: 4000);
            }
        }

        // Continuous frames only exist for something that is actually moving. A
        // closed, untouched island is a still picture: its pill, icons and text do
        // not change between seconds, and repainting them (plus re-sampling the
        // desktop behind the glass) at 25 fps pinned a full core on an idle PC.
        private bool IdleFramesShouldRun()
        {
            var s = _state.Settings;
            if (s.ReduceMotion || _state.IslandHidden || !Visible) return false;
            if (s.PauseEffectsOnBattery && SystemInformation.PowerStatus.PowerLineStatus != PowerLineStatus.Online) return false;
            if (_state.IslandOpen || _state.PointerInsideIsland || _state.ToastActive) return true;
            // Never run the 120Hz frame loop during fullscreen games (prevents DWM stutter & FPS drops).
            if (_state.IsFullscreenGameActive) return false;
            if (_state.Sensors.MicActive) return true;
            if (_state.IsRecordingScreen || _state.ObsRecordingActive) return true;
            if (_state.Media.HasSession && _state.Media.IsPlaying) return true;
            if (_state.Media.LyricsFetching || _state.WebDrawerVisible) return true;
            return _state.IsThemeBlending;
        }

        // Soft themes (Rosé, Lavender, Peach, Sakura) animate particles even when
        // the island is resting, so they need continuous frames to look smooth.
        // --no-ambience: a measurement switch. It turns off the theme particles and
        // every animation the theme asks for, and leaves the island open, so a run
        // can tell motion apart from state.
        public static bool NoAmbience;

        private bool AmbienceShouldAnimate()
        {
            if (NoAmbience) return false;
            var s = _state.Settings;
            if (s.ReduceMotion || _state.IslandHidden || !Visible) return false;
            if (_state.IsFullscreenGameActive && !_state.IslandOpen) return false;
            if (s.PauseEffectsOnBattery && SystemInformation.PowerStatus.PowerLineStatus != PowerLineStatus.Online) return false;
            // Theme particle ambience only runs while the island is actually being
            // looked at. Keeping it alive behind a static desktop was the reason a
            // settled island still burned a full core's worth of frames.
            bool ambience = ThemeSpec.HasAmbience(s.Theme) ||
                            (_state.IsThemeBlending &&
                             (ThemeSpec.HasAmbience(_state.ThemeBlendFrom) || ThemeSpec.HasAmbience(_state.ThemeBlendTo)));
            if (ambience) return _state.IslandOpen || _state.PointerInsideIsland;

            if (_state.Media.HasSession && _state.Media.IsPlaying) return true;
            if (_state.IsRecordingScreen || _state.ObsRecordingActive || _state.Sensors.MicActive) return true;
            if (_state.Media.LyricsFetching || _state.WebDrawerVisible) return true;
            // Liquid Glass follows the windows behind it from the settled frame timer,
            // a few frames a second. Asking for a live frame here made an open, still
            // island repaint ~45 times a second and pinned a full core.
            return false;
        }



        // Every frame that reaches RenderIslandNow is tagged with the line that asked
        // for it. A frame that no wake, timer or schedule explains shows up by name.
        public static bool TrackFrameSources;
        private static string _frameStepSource = "timer";
        private static int _wakeSetsHighHz, _wakeSetsStart, _wakeResets;
        public static string WakeTallyText() =>
            $"setHighHz={_wakeSetsHighHz} setStart={_wakeSetsStart} reset={_wakeResets} moving={_framesMoving} blend={_framesBlend} nhz={_framesNhz}";
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> FrameSourceCounts = new();
        public static string FrameSourceText()
        {
            var rows = new List<string>();
            foreach (var kv in FrameSourceCounts) if (kv.Value > 0) rows.Add(kv.Key + "=" + kv.Value);
            rows.Sort();
            return rows.Count == 0 ? "none" : string.Join(",", rows);
        }
        public static void ResetFrameSources() => FrameSourceCounts.Clear();
        private static string FrameSourceLabel()
        {
            var st = new StackTrace(3, true);   // skip this method and RenderIslandNow
            string label = "?";
            for (int i = 0; i < st.FrameCount && i < 3; ++i)
            {
                var frame = st.GetFrame(i);
                string? name = frame?.GetMethod()?.Name;
                if (string.IsNullOrEmpty(name)) continue;
                int line = frame!.GetFileLineNumber();
                label = name == "StepSpringsAndRender" ? "Step[" + _frameStepSource + "]"
                      : name + (line > 0 ? "@" + line : "");
                break;
            }
            return label;
        }
        private static void RecordFrameSource() =>
            FrameSourceCounts.AddOrUpdate(FrameSourceLabel(), 1, (_, v) => v + 1);

        public string AnimTimerState =>
            $"{(_animTimer.Enabled ? "on" : "off")}:{_animTimer.Interval}:{(Environment.TickCount64 - _lastStillFrameMs)}:{(_animLoopRunning ? 1 : 0)}:{(IslandIsStillNow() ? 1 : 0)}";

        public void RenderIslandNow()
        {
            // A still open island is a clock: a frame is only due on a new minute
            // or when a visible value changed. A test that wants a frame says so
            // with TestRenderNow.
            long gateMs = Environment.TickCount64;
            bool stillAtGate = IslandIsStillNow();
            SkiaLiquidGlass.BackdropFrozen = stillAtGate;
            if (!_forceFrame && stillAtGate && !StillOpenFrameDue(gateMs)) return;
            _forceFrame = false;
            _lastStillFrameMs = Environment.TickCount64;
            bool painted = false;
            if (FreezeMode)
            {
                if (FreezeStartMs > 0) ++FreezeWindowFrames;
                Console.WriteLine($"FREEZE_FRAME n={++_freezeFrames} at={Environment.TickCount64 - FreezeStartMs}ms " +
                                  $"src={FrameSourceLabel()} step={_frameStepSource} gate=[{StillGateDebug}]");
            }
            if (TrackFrameSources) RecordFrameSource();
            if (!_countedFrame && UnknownFrameStack.Length == 0)
            {
                string[] st = Environment.StackTrace.Split(new string[] { Environment.NewLine }, StringSplitOptions.None);
                UnknownFrameStack = string.Join("|", new[] { st.Length > 2 ? st[1].Trim() : "?", st.Length > 3 ? st[2].Trim() : "?", st.Length > 4 ? st[3].Trim() : "?" });
            }
            _countedFrame = false;
            if (IsDisposed || !IsHandleCreated) return;
            // Only hide the window completely when the user hid the island, or during an actual
            // fullscreen game with Game Overlay turned off. Never hide over normal apps (Files,
            // browsers, etc.) so hovering the top slim strip always wakes the notch!
            bool fsHidden = !_state.IslandOpen && !_state.ToastActive &&
                            _state.IsFullscreenGameActive &&
                            (!_state.Settings.GameOverlayMasterEnabled || _state.Settings.GameOverlayMode == GameOverlayMode.OffHideCompletely);
            if (_state.IslandHidden || fsHidden)
            {
                if (Visible) Hide();
                StopAnimTimer();
                return;
            }
            if (!Visible) Show();
            // A click or move may not paint inline; see _inPointerHandler.
            if (_inPointerHandler)
            {
                // The pointer handler's finally schedules the one follow-up frame.
                // Never repost from here: inside a modal dialog's nested message
                // loop that callback runs over and over before the loop can return.
                _pointerFrameRequested = true;
                return;
            }
            // Never re-enter the layered surface mid-frame: a click/slider handler that
            // requests a repaint is coalesced into one follow-up frame instead.
            if (_renderingIsland)
            {
                _islandRepaintQueued = true;
                return;
            }

            _renderingIsland = true;
            long renderStart = Stopwatch.GetTimestamp();
            try
            {
                long ph0 = renderStart;
                PositionOnTargetMonitor();
                long ph1 = Stopwatch.GetTimestamp();
                bool began = _renderer.BeginLayeredFrame(Width, Height, K);
                long ph2 = Stopwatch.GetTimestamp();
                RenderPosMs += Stopwatch.GetElapsedTime(ph0, ph1).TotalMilliseconds;
                RenderBeginMs += Stopwatch.GetElapsedTime(ph1, ph2).TotalMilliseconds;
                if (!began) return;

                float timeSec = (float)Stopwatch.GetElapsedTime(AnimClockStart).TotalSeconds;
                IslandTabsRenderer.RenderIslandFrame(
                    _renderer, _state, Bounds, Width / K, Height / K, timeSec,
                    onOpenSettings: () => EnsureSettingsWindow().ToggleVisibility(),
                    onToggleDesktopWidget: wt => AuxiliaryWindows.ToggleDesktopWidget(_state, wt));
                // Keyboard focus must point at a control that exists in this frame.
                // The ring is painted after the frame content but before presenting,
                // so it can never change the hit regions the pointer sees.
                if (_focusId.Length > 0)
                {
                    HitRegion focused = _renderer.FindRegion(_focusId);
                    if (!KeyboardFocus.IsFocusable(focused))
                    {
                        focused = null;
                        _focusId = "";
                        _focusVisible = false;
                    }
                    else if (_focusVisible)
                    {
                        _renderer.DrawFocusRing(focused.Rect, Color.FromArgb(255, 43, 228, 234));
                    }
                }
                long ph3 = Stopwatch.GetTimestamp();
                RenderDrawMs += Stopwatch.GetElapsedTime(ph2, ph3).TotalMilliseconds;

                _renderer.EndLayeredFrame(Handle, Location, 255);
                long ph4 = Stopwatch.GetTimestamp();
                RenderEndMs += Stopwatch.GetElapsedTime(ph3, ph4).TotalMilliseconds;
                painted = true;
            }
            catch (Exception renderError)
            {
                // Any render failure must never take down the island; fall back to a black pill.
                // Counted and kept so --shelf-test can prove the shelf frames really painted.
                ++RenderFails;
                LastRenderError = renderError.GetType().Name + ": " + renderError.Message;
            }
            finally
            {
                if (painted)
                {
                    if (IslandIsStillNow())
                    {
                        _lastStillClockMinute = IslandIsStillClockOnly() ? CurrentMinuteKey() : -1;
                        _lastStillSignature = StillVisibleSignature();
                    }
                    else
                    {
                        _lastStillClockMinute = -1;
                        _lastStillSignature = "";
                    }
                }
                // Every island frame is counted here (not just the 1 Hz ones), so the
                // --idle-test profile can show exactly what the island itself costs.
                double frameMs = Stopwatch.GetElapsedTime(renderStart).TotalMilliseconds;
                RenderMs += frameMs;
                ++RenderCount;
                if (frameMs > 250.0) ++SlowFrames;
                _renderingIsland = false;
                if (_state.IsThemeBlending && !_animTimer.Enabled) StartAnimTimer();
                if (_islandRepaintQueued)
                {
                    _islandRepaintQueued = false;
                    try
                    {
                        BeginInvoke(new Action(() => { if (!IsDisposed) RenderIslandNow(); }));
                    }
                    catch { }
                }
            }
        }

    }
}
