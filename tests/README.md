# RustPixel tests

## Fast verification (run this before committing)

```powershell
./tools/verify.ps1              # build Release + --unit-test + --qr-test (~40 s)
./tools/verify.ps1 -Full        # also runs the full --self-test and --modal-test UI suites
./tools/verify.ps1 -Idle        # also measures idle CPU for closed/openstill/open
```

`--unit-test` is deterministic (no windows, clipboard, network, or settings changes) and is what
GitHub Actions runs via `.github/workflows/ci.yml`.

`--self-test` exercises the real WinForms surfaces, Liquid Glass sampling, live-video wallpaper,
clipboard, and settings round-trips. It backs up and restores `%LOCALAPPDATA%\RustPixel\settings.json`
(now also when a check throws). The live-video frame check can occasionally flake when another
RustPixel instance is running; close the app before running it.

`--modal-test` clicks the real GitHub username and Discord setup buttons in the island and checks
that the modal dialogs keep answering without a scheduled-frame storm, then closes them. Its own
watchdog terminates the process if a dialog wedges, so a regression fails the test instead of
hanging verification.

## E2E suite (`tests/RustPixel.E2E.Tests.csproj`)

The E2E suite drives the real desktop app (hotkeys, taskbar, wallpaper, tray, loopback deck server).

**Close RustPixel before running it.** The driver will refuse to start if an RustPixel instance is
already running, because killed instances include the user's installed copy. To intentionally let
the suite terminate running instances:

```powershell
$env:RUSTPIXEL_E2E_ALLOW_KILL = '1'
dotnet test tests/RustPixel.E2E.Tests.csproj --filter "FullyQualifiedName~Tier1_R1"
```

Notes:
- Use a filter; the whole suite has ~300 tests and takes 20+ minutes because tests share the desktop
  serially and restart the app repeatedly.
- The Android companion checks need Android Studio's JBR (`javac`/`java`) and the Android SDK
  (`aapt2`, `android.jar`, build-tools) at their standard locations.
- The suite backs up and restores the app's local/roaming state and the HKCU Run value, but it does
  touch the live desktop (taskbar hiding, wallpaper video, dummy windows).
