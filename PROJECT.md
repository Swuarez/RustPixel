# RustPixel — Project Guide

> Based on OpenPixel / OpenPixel Deck, originally created by justnightt
> (https://github.com/JustNightt/OpenPixel). RustPixel is an independent
> continuation and keeps the original project's license and attribution.

## What this repository is

A Windows desktop companion app ("RustPixel"): a notched Dynamic-Island-style
pill, a custom bottom taskbar, desktop widgets, an optional live video wallpaper,
and an Android "deck" remote that talks to the PC over a pinned TLS connection.

## The two trees (important)

| Path | What it is | Status |
| --- | --- | --- |
| `csharp/` + `RustPixel.csproj` | **The app of record.** C# / .NET 10 WinForms. Builds `RustPixel.exe` + `RustPixel.dll` into the repository root (Release) or `bin/` (other configurations). | Active |
| `App/` | Android deck (APK) + `build_apk.ps1`, `test_deck_protocol.ps1` | Active |

The older C++/Direct2D implementation (`src/`, `CMakeLists.txt`, `build_specs`)
was removed; the E2E suite and `--self-test` target the C# app only.

`native/rustpixel_native/` holds the optional Rust native engine
(`rustpixel_native.dll`); the C# bridge falls back to managed implementations
when the DLL is absent.

`tests/RustPixel.E2E.Tests.csproj` is an xUnit suite that drives the built
`RustPixel.exe` (CLI flags, window snapshots, loopback HTTP, deck TLS mock).

## Build and run

```bash
dotnet build RustPixel.csproj -c Release   # writes RustPixel.exe/dll to repo root
./RustPixel.exe                            # normal launch
```

After updates or other substantial changes, build the installer and update the
locally installed app (requires Inno Setup 6):

```powershell
powershell -ExecutionPolicy Bypass -File .\release.ps1 -Local -InstallLocal
```

`-Local` uses the current `version.txt`, writes
`releases\RustPixel-Setup-v<version>.exe`, and does not commit, push, or publish
a GitHub release. `-InstallLocal` runs that installer silently to update
`%LOCALAPPDATA%\Programs\RustPixel`.

Configuration and runtime state live under `%LOCALAPPDATA%\RustPixel\`
(`settings.json`, clipboard pins, reminders, caches). Existing OpenPixel data
is migrated once on first launch.

## Architecture map (C#)

- `csharp/Program.cs` - entry point, CLI parsing, logging, update glue.
  `Program.Tests.cs` holds the CLI test harnesses; `Program.SelfTests.cs`
  holds `--self-test`, update-safety checks and `--unit-test`.
- `csharp/IslandMainForm.cs` (+ `.Rendering.cs`, `.Input.cs`) - the island
  window, tray icon, hotkey registration, backdrop rendering and pointer/key
  input.
- `csharp/Accessibility/AccessibilitySupport.cs` - curated accessible names and
  roles, keyboard focus traversal/spatial navigation, and MSAA/UIA
  `AccessibleObject`s for hit regions.
- `csharp/Rendering/LiquidGlassRenderer.cs` - layered-window renderer: blur,
  theme ambience, rounded geometry, text, hit regions and focus ring. Blur is
  clamped to 0-40 px and applied atomically on the render tick; a failed glass
  surface degrades to Black.
- `csharp/Rendering/SkiaLiquidGlass.cs` (+ `.Region.cs`) - Skia glass drawing
  and region shaping.
- `csharp/Rendering/StencilFont.cs` - path-drawn geometric display alphabet for
  the Day Clock (no font dependency), with an Inter fallback for other glyphs.
- `csharp/UI/IslandTabsRenderer.cs` (+ `.Chrome.cs`, `.Widgets.cs`,
  `.Drawing.cs`, `.Features.cs`) - the 10 island tabs, their drawing and hit
  regions.
- `csharp/UI/SettingsWindow.cs` (+ `.Controls.cs`, `.Input.cs`) - settings UI,
  reusable controls/preview drawing, keyboard focus and pointer handling.
- `csharp/UI/GlassDialogForm.cs` - shared themed glass dialog surface used by
  text prompts, the Discord setup wizard and the Stocks manager.
- `csharp/UI/AuxiliaryWindows.cs` - live video wallpaper window, bottom notch
  taskbar (icons, tray, status cluster, clock, bell), Start panel, drawers,
  onboarding/QR/quick-start/what's-new/quick-look/picker popups.
- `csharp/UI/DesktopWidgets.cs` - all widget types (Day Clock, analog/clock,
  calendar, to-do, photos, PC stats with sparklines, stocks, batteries, focus
  timer, custom `/tile` tile) with per-type sizes, scale and context menu.
- `csharp/UI/DesktopLayer.cs` - WorkerW desktop attachment so widgets survive
  Win+D, with re-discovery on Explorer restart and an `HWND_BOTTOM` fallback.
- `csharp/UI/AppIcons.cs` / `TrayIcons.cs` - real shell icons (`SHGetFileInfo`,
  `WM_GETICON`) and real notification-area icons.
- `csharp/Services/VideoWallpaperDecoder.cs` - Media Foundation `IMFSourceReader`
  decode loop: RGB32 first, NV12 fallback with YUV conversion, frame pacing,
  looping, pause/resume, average-colour sampling for glass tinting.
- `csharp/Services/WindowsSystemHooks.cs` (+ `.Media.cs`, `.Agents.cs`,
  `.Telemetry.cs`, `.Tools.cs`, `.Interop.cs`) - Win32/WMI/PDH/CoreAudio/Media
  Foundation interop, telemetry, sensors, hooks, screen recording.
- `csharp/Services/StockQuotes.cs` - real quotes over HTTP with graceful offline.
- `csharp/Core/` - models, atomic settings persistence, telemetry history,
  localization.

## Verification hooks

| Command | Checks |
| --- | --- |
| `./RustPixel.exe --self-test` | 63 assertions covering glass clamping, themes, idle CPU, widgets, real video decode, telemetry, persistence, deck protocol, settings, accessibility. |
| `./RustPixel.exe --unit-test` | 16 unit tests (update safety, version comparison, clock scheduling, accessibility/hotkeys, data migration, no tray GitHub ad). |
| `./RustPixel.exe --web-test` | WebView2 runtime resolvable. |
| `./RustPixel.exe --qr-test` | QR encoder matrix (deck pairing). |
| `./RustPixel.exe --idle-test [seconds] [closed\|open\|openstill]` | Idle CPU probe; combine with `--off=media` to exclude media playback. |
| `./RustPixel.exe --video-test [path]` | Writes a synthetic clip and decodes it end-to-end. |
| `./RustPixel.exe --video-test-file <path>` | Decodes an existing `.mp4`/`.mkv` and reports dimensions. |
| `./RustPixel.exe --render-test [png]` | Renders the Day Clock typography to a PNG for visual comparison. |
| `dotnet test tests/RustPixel.E2E.Tests.csproj` | Full end-to-end suite. |
| `powershell -File App/test_deck_protocol.ps1` | Android deck protocol harness. |

## Known constraints

- Video decoding needs codecs installed in Windows; unsupported files fall back
  to the gradient backdrop instead of crashing.
- Tray-icon enumeration is cross-process and may fail on some shells; the status
  cluster is hidden rather than stubbed.
- Numeric taskbar badges are only shown from real notification state, which
  requires user consent; otherwise they are omitted.
