# Changelog

## 0.6.0 — 2026-12-18

### Changed
- **Rebranded to RustPixel**: the Windows app, installer, updater, data folders, wallpaper helper (`RustPixelPlayer.exe`) and scripts now use RustPixel identity; existing `%LOCALAPPDATA%\OpenPixel` settings migrate once to `%LOCALAPPDATA%\RustPixel`, legacy install/startup entries are cleaned up, and the native crate is renamed to `rustpixel_native`.
- **Glass dialogs**: GitHub/AI text prompts, the Discord setup wizard, the Stocks manager and the uninstaller share the themed Liquid Glass dialog style.
- **Android Deck**: identity and package renamed to RustPixel Deck (`com.rustpixel.deck`); `openpixel-deck://` pairing and existing pairings keep working.
- **Rust port inventory & docs**: added `docs/rust-migration-candidates.md`; refreshed README, project guide and release/verification scripts for RustPixel.

### Fixed
- **Settings scroll & maximize (#21)**: the Appearance page now scrolls all the way to the bottom (wheel, a visible 4 px draggable scrollbar on a 20 px hit strip, and `PageUp` / `PageDown` / `Home` / `End`); the missing Glass clarity slider height no longer clips content below Font size. The borderless Settings window gained a maximize/restore button and titlebar double-click, with titlebar dragging paused while maximized.
- **Idle lag (#23)**: a still open island now redraws once a second for the clock (four times a second only when ambience particles, the pixel pet, or a loading lyric need motion), slices its cached glass zone instead of re-capturing while frozen, and the vsync pump waits for the UI frame and sleeps when still instead of spinning. Tiered compilation is disabled so the background re-JIT worker does not burn CPU while idle. On the test machine `--idle-test` reports roughly 0.6–3.5% of one core for the closed, open-still and open states (under the 5% gate).
- **High-DPI scaling (#20, ported from PR #18)**: Windows scale factor is applied across the island (including hit-testing), Settings, taskbar, Start menu, drawer, tray overflow, hover previews, desktop widgets and QR modules (whole-pixel). Icons come from 128 px shell art, and surfaces resolve fonts at 96 DPI so text is not double-scaled at 225%.
- **Taskbar & tray polish (porting PR #11, #12)**: high-resolution timers while the dock magnifies with sub-pixel icon scaling, Lucide Wi-Fi/volume/battery status icons, and pinned taskbar shortcuts filtered against Explorer's real pinned list.
- **Audio device changes (ported from PR #15)**: microphone re-mute and UI meter reads never wait behind the CoreAudio lock; volume/mute state and its popup update before the device call.
- **Volume & brightness OSD (ported from PR #16, #17)**: volume and brightness levels glide on springs, the popup holds the old level until it finishes unfolding, and the speaker/sun icons grow and turn with the level (with a mute slash) in the toast, Control Center and Music panel.
- **Terminal tab label clipping**: `ShortenPath` always respects its character budget, fixing clipped labels in narrow terminal pills.
- **iOS pairing QR**: iPhone/iPad camera scans now point at the `https://<pc>:<port>/ios` web app URL instead of the native-only custom URL scheme.

### Docs
- Added download troubleshooting (#19) and unsigned-release antivirus/SmartScreen false-positive notes (#22) to the README.

### Attribution
- Based on OpenPixel / OpenPixel Deck, originally created by justnightt (https://github.com/JustNightt/OpenPixel).

## v0.5.151

### Added
- **Wireless Second Monitor (Android & iOS)**: Turn your Android phone (**PC → Second screen** in `main.apk`, enabled by default for paired Private Wi-Fi devices at ~25 FPS) or iPhone/iPad (**PC → Use Phone as Second Monitor**) into an interactive wireless second display with multi-monitor switching, touch/tap/drag/type input, and screen Wake Lock.
- **Windows Desktop Toast Replacement**: Captures native Windows 10/11 desktop notifications into the OpenPixel notch and hides the native Windows desktop banner (toggleable in **Settings → Calls**).
- **Discord VC Name in Top Bar**: Displays your active Discord voice channel name directly beside the top-left status dot when the notch is open (click to jump straight to the Discord tab).
- **Shareable Configs**: Export and import your theme, sizing, blur, and desktop widget layout as a single shareable profile string in **Settings → About**.
- **Independent Sizing Sliders**: Added dedicated **Taskbar size (`70%–130%`)** in **Settings → Taskbar** and **Top icon size (`70%–160%`)** in **Settings → Appearance**, plus a **USB device popups** toggle.
- **Instant Cached AI Usage**: Persists the last token usage snapshot to disk so opening AI Usage is instantaneous (0ms) while refreshing silently in the background.
- **Real Website Favicons in Mini Browsers**: YouTube Music, YouTube, Spotify, and any custom pinned website now automatically fetch and cache their real site favicon.

### Fixed
- **Liquid Glass Self-Capture, Over-Blur & Shake**: Disabled desktop `BitBlt` self-capture (which caused runaway blur, disorienting lighting buildup, and outgoing-tab ghosting), anchored `_zoneRect` to monitor center/top, locked internal capture scale to `0.65x`, and stopped invalidating glass on tab switches — eliminating all open and tab-switch glass shake.
- **Smooth Spring Tab Transitions & True High-Hz Refresh Rate**: Restored smooth spring width/height resize and crossfade animations between tabs, removed the 9ms VSync cap so Fluid/Balanced runs at your monitor's native refresh rate (`120Hz/144Hz/240Hz+` via `DwmFlush()`), and kept Battery Saver low-power.
- **Gaming FPS & Frame-Pacing Fix**: Eliminated GPU swapchain stalls and DWM DirectFlip drops during fullscreen games by blocking `PrintWindow` captures while gaming, dropping game-strip updates from 45 FPS (`22ms`) to 1 Hz (`1000ms`), and pausing background `EnumWindows`/heavy sensor polling while a game is active.
- **Appearance Surface Box Layout**: Fixed `DrawThemePillRow` proportional sizing so the **Acrylic** pill fits cleanly inside the Surface box.
- **Discord Call Misidentified as OBS**: Prioritized active Discord voice/mic sessions over background `obs64.exe` capture sessions in `TryGetActiveCaptureAppName`.
- **Auto-Hide on Second Monitor, Start Menu & Taskbar**: Added strict `HasMaximizedWindowOnMonitor` Z-order detection (excluding tool windows, `OpenPlayer`, and overlays) synced with `ActiveFollowMonitorIndex` and `HWND_TOPMOST` re-assertion so clicking Monitor #2, Start Menu, or Taskbar never breaks auto-hide or buries the notch.
- **Mic Pill & USB Spam**: Made the closed-notch voice bar opt-in with a 1-click `×` dismiss button (never hijacking on ambient noise), and filtered flaky USB re-enumerations with a 20-second per-device cooldown.
- **False AI Agent "Done" Alerts (Antigravity & FreeBuff)**: Required real non-empty visible response text + 3.5s settle confirmation for Antigravity and removed noisy CPU-dip completion triggers for FreeBuff.
- **Additional Stability & Localization Fixes**: Fixed iPhone Live/Waiting paired status sync, Discord & Xbox Online Friends, Yahoo Finance Stocks with target alerts, strict fullscreen game detection, File Shelf drag/drop responsiveness, desktop PC battery hiding, and 0-frame idle CPU optimization.
- **`--idle-test` now prints a per-thread table**: every thread of the process, its CPU time in the window and its name, sorted by cost, with the top ten printed. The threads the app starts (vsync pump, capture, telemetry, memory trimmer, live wallpaper, updater, config save) are named.
- **The theme ambience held the island at 45 frames a second**: the ambience counted as live content, so an open island nobody touched kept the 22 ms cadence. Ambience alone now runs at 12 frames a second, and an open island that is not hovered, has no media, no microphone, no toast and no terminal output drops to four frames a second through every path that can ask for a frame, including the vsync pump and the background wakes.
- **The open island kept drawing while nothing changed**: each window behind the island was painted whole with `PrintWindow` about three times a second, which is about 250 ms of CPU for a browser. Only the strip the glass shows is painted now, and a picture is kept for 700 ms instead of 350 ms. The two capture threads went from 2858 ms of CPU to 1968 ms in the same 5 second window, and the open island dropped from 100 % of a core to about 64 % on the same machine state.
- **Two checks failed at random**: the shelf suite failed when a frame took longer than 450 ms on a busy machine, and the shelf drag suite had a settle window that was too short. A real freeze in these checks was permanent, so the limit is now 1500 ms and both suites pass every run.
- **The open island kept drawing while nothing changed**: A settled spring that sat a third of a pixel from its target, and repetition calls from the background pollers, kept the open island painting about 45 times a second. A change under half a pixel now counts as arrived, background repaint requests are coalesced to at most ten a second, a settled open island waits 250 ms between frames instead of 22 ms, the vsync pump no longer spins, and the heavy Win32/WMI/WinRT sensor poll runs at most four times a second instead of eight.
- **Synced lyrics jumping backwards**: Removed a second playback clock that made songs run up to 2x ahead while the notch was closed, and stopped stale media-session polls from pulling the highlighted line back to an earlier lyric.
- **Taskbar idle usage**: The bottom taskbar now polls at 5 Hz instead of 83 Hz when nothing moves, refreshes apps and tray icons 4x less often, and checks fullscreen state less often when auto-hide is off.

### Improved
- **Speed pass**: Clicks are handled before the next paint, so fast clicks no longer wait behind a frame. The island draws only while something moves, which keeps an idle PC quiet. Idle buffers are released and memory is trimmed when the notch settles.
- **Four new languages**: Русский, Español, Français and Deutsch now cover the notch, the taskbar, Settings and the new Configs page, next to English.

### Install
- **Windows**: one self-contained `openpixel.exe` with the .NET runtime and the native files inside. No ZIP, no loose DLLs.
- **Android**: `main.apk`, built from the same version.

## v0.5.144 — 2026-12-04

### Fixed
- **True Self-Contained Single-File App (`OpenPixel.exe`)**: Bundles the .NET 10 Windows Desktop Runtime and all native DLLs (`libSkiaSharp.dll`, `WebView2Loader.dll`, `openpixel_native.dll`) directly inside `OpenPixel.exe` — zero separate runtime installs and zero loose DLLs.
- **Automatic Windows App Installation**: Double-clicking the downloaded `OpenPixel.exe` automatically installs OpenPixel into `%LOCALAPPDATA%\Programs\OpenPixel`, registers Start Menu shortcuts, Windows Settings → Apps → Installed Apps, and Auto-Startup, and launches cleanly.
- **Auto-Startup Fix**: Fixed `ApplyLaunchAtStartup` to use `Environment.ProcessPath` so Windows startup always launches the real installed `OpenPixel.exe`.
- **Clean Auto-Updates**: Removes any legacy loose DLLs left behind by earlier builds when updating.

## v0.5.143 — 2026-12-03

### Added
- **Per-App Volume Mixer**: Open the **Controls** tab and tap **Mixer** to adjust individual app volume sliders and mute/unmute apps directly inside the notch.
- **Themed "What's New" Update Screen**: Automatically displays the new version badge and release highlights styled to your active theme whenever OpenPixel updates.
- **Per-Wallpaper Widget Layouts**: Automatically saves and restores different widget positions and themes for each wallpaper (toggleable in **Settings → Widgets**).
- **Widget Drag Grid & Smart Alignment Guides**: Subtle 48px gray grid with blue center crosshairs and smart alignment snapping to other widgets while dragging.
- **Customizable Idle Notch Length**: Adjust idle strip width in **Settings → Appearance** — set to `0%` (`Hidden`) to hide the idle line completely until you move your mouse to the top-center of the screen.
- **AI Agent Status Outlines**: Bigger app logos without colored boxes, ringed with a green outline (finished), yellow outline (awaiting input), or red outline (stopped unexpectedly), plus a green **N** badge for simulated NotchAI alerts.
- **Live Weather & FreeBuff Credits**: Automatic real-time local weather for widgets and FreeBuff/Codebuff credit balance lookup in AI Usage.

### Improved
- **Automatic Liquid Glass Wallpaper Sync**: Fixed per-widget glass caching so desktop widgets instantly re-sample the new wallpaper without needing to drag them.
- **Real Active Mic Detection & Timer**: Queries live CoreAudio capture sessions and browser tab titles (Gemini, Discord, Google Meet, etc.), keeps the elapsed timer counting continuously, and holds for 4.5s after speech pauses.
- **AI Token Cost Calculation**: Added accurate pricing for Gemini/Neon/Antigravity, Claude, OpenAI/Codex, DeepSeek, Qwen, and Llama models.
- **Interactive Date & Song Widgets**: Working Prev / Play-Pause / Next buttons, draggable seek bars, and instant redraws when changing widget or appearance settings.
- **Home Screen Stability & Crisp Text Scaling**: Fixed desktop right-click menu auto-hide glitches, instant idle on close, fullscreen latch sticking, notification orange-dot clearing, Discord icon sizing, and dynamic button widths for larger font scales.

## v0.5.138 — 2026-11-30

### Install once, update automatically

- **Windows:** the new single-file `OpenPixel-Setup-v0.5.138.exe` contains the self-contained .NET 10 runtime, OpenPixel itself, and every managed/native dependency. No separate runtime, DLL folder, or extract step is required.
- **Android:** the latest `main.apk` is built from the same version and installed normally.
- Both apps check GitHub Releases and update in place. Once this version is installed, future Windows and Android updates are automatic; there is no need to download future installers or APKs manually.
- The Windows updater now checks every 10 minutes, stages the payload, restarts OpenPixel after a clean copy, and shows an **Update installed** notice.

### Added

- Optional daily **Star OpenPixel on GitHub** reminder. It appears in the Notifications tab, is available from the tray and Settings → About, and never locks or unlocks a feature.
- Real source-app artwork on the music card (Spotify, YouTube, Media Player, and others), with a music-note fallback when no icon is available.
- Real icons and friendly aliases for coding-agent notifications, including Claude Code, Codex, Freebuff, Antigravity, and Hermes.
- Desktop-focus-aware resting notch behavior: the full island stays on the desktop while apps, flyouts, and the Start menu use the slim strip. Auto-hide now controls the slim strip and remains clickable.
- More accurate game detection and real per-process FPS telemetry, so fullscreen browsers, chat apps, editors, and media players do not trigger the game strip.

### Improved

- Smoother notch sizing, slimmer layout behavior, and clearer FPS placeholders when telemetry is unavailable.
- Better music-card contrast on album-colour backgrounds.
- Liquid Glass rendering fixes for Settings, widgets, and screenshot mode, including avoiding self-capture artefacts.
- More reliable coding-agent completion alerts that require sustained work instead of treating an idle prompt as a finished task.
- Settings search, version labels, and notification icon caching are now kept in sync with the running build.

### Build and source

- `version.txt` is the shared source of truth for the Windows assembly, Android APK, installer, and in-app version labels.
- Added the reproducible Inno Setup installer definition at `installer/OpenPixel.iss`.
- `release.ps1` now compiles the single-file Windows setup automatically and attaches it alongside the automatic-update ZIP and optional APK. Installer version and payload path are passed into Inno Setup for each release.
- Source is published for inspection and private personal use under the repository's source-available [LICENSE](LICENSE). It is not open-source software, and compiled artifacts are excluded from the repository.
