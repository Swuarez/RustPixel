# Rust Migration Candidates

Date: 2026-12-18
Baseline: `main` at commit `598f25e` (RustPixel pre-rebrand; assembly still `OpenPixel`)
Paths below use the current RustPixel / `rustpixel_native` names; line numbers are from that baseline.
Scope: inventory only. No functions are ported in this pass.

The existing native engine is `native/rustpixel_native/src/lib.rs` (16 `extern "C"`
exports), loaded optionally through `csharp/Services/RustNativeBridge.cs`. Every
call has a pure C# fallback if the DLL is absent, so adding native paths must stay
optional and behavior-compatible.

Tier definitions:

- **Tier A** — pure, deterministic, clean data boundary, meaningful benefit. Safe to
  port first with parity tests.
- **Tier B** — possible, but low benefit, stateful/UI-coupled, or needing extra care
  (config compatibility, trust boundary, test-only).
- **Tier C** — keep in C#/.NET (or Java for Android): OS/COM/Win32 interop, UI and
  rendering orchestration, networking/TLS, security boundaries, persistence
  orchestration, localization hot paths.

## Existing Rust exports and C# call sites

All exports are declared in `native/rustpixel_native/src/lib.rs`; P/Invoke bindings
are in `csharp/Services/RustNativeBridge.cs`.

| Rust export (lib.rs) | What it does | Bridge method (line) | C# call sites |
|---|---|---|---|
| `op_native_version` L7 | ABI version probe (returns 1) | P/Invoke L23; probe at L96 | Bridge availability probe only |
| `op_sample_hash_and_luminance` L14 | Fused FNV-1a backdrop hash + perceived luminance over BGRA | `TrySampleHashAndLuminance` L104 | `csharp/Rendering/SkiaLiquidGlass.cs:845` |
| `op_glass_blur_and_tint` L67 | 3-pass sliding-window Gaussian blur + tint, BGRA → premultiplied BGRA | `TryGlassBlurAndTint` L116 | `csharp/Rendering/SkiaLiquidGlass.cs:990`, `csharp/UI/RadialFileConverterForm.cs:190` |
| `op_scan_jsonl_tokens` L208 | Zero-GC scanner for `input_tokens` / `output_tokens` / `cache_read_tokens` in agent JSONL | `TryScanJsonlTokens` L127 | **None today** (wrapper unused) |
| `op_extract_jsonl_last_prompt` L287 | Reverse tail scan for the latest user prompt in agent JSONL | `TryExtractJsonlLastPrompt` L141 | `csharp/Services/WindowsSystemHooks.Agents.cs:129` |
| `op_easysnap_compute_zones` L397 | Computes Easy Snap layout rectangles (9 layouts) | `TryComputeEasySnapZones` L160 | `csharp/Services/EasySnapService.cs:409` |
| `op_easysnap_hit_test` L517 | Cursor hit-test against snap zone rects | `TryHitTestEasySnapZone` L182 | `csharp/Services/EasySnapService.cs:464` |
| `op_qs_scan_start_menu` L562 | Walks Start Menu / Desktop to `Name\tFullPath\n` | `TryQuickStartScanApps` L200 | `csharp/UI/QuickStartWindow.cs:213` |
| `op_qs_fuzzy_rank` L650 | Ranks `Title\tSubtitle\tKeywords\tBoost` lines | `TryQuickStartFuzzyRank` L223 | `csharp/UI/QuickStartWindow.cs:389` |
| `op_qs_eval_expr` L787 | Quick Start calculator & unit converter | `TryQuickStartEvalExpr` L242 | `csharp/UI/QuickStartWindow.cs:380` |
| `op_ql_classify_ext` L1101 | Classifies a file extension for Quick Look | `ClassifyQuickLookExtension` L263 | `csharp/UI/QuickLookPreviewForm.cs:146` |
| `op_ql_read_text_preview` L1125 | Reads ≤16 KB text preview, rejects binary (NUL) | `TryReadQuickLookTextPreview` L287 | `csharp/UI/QuickLookPreviewForm.cs:237` |
| `op_ql_fit_aspect` L1161 | Exact aspect-ratio fit for Quick Look window | `FitQuickLookAspect` L318 | `csharp/UI/QuickLookPreviewForm.cs:194`, `:217` |
| `op_radial_hit_test` L1183 | Radial wheel polar hit-test (slice vs. cancel hub / outside) | `RadialHitTest` L333 | `csharp/UI/RadialFileConverterForm.cs:212` |
| `op_radial_step_springs` L1214 | Batch exponential spring step for wheel open + slice pop | `RadialStepSprings` L352 | `csharp/UI/RadialFileConverterForm.cs:223` |
| `op_capture_behind_rect` L1555 | Behind-notch window stack scan and compositor | `TryCaptureBehindRect` L372 | **None today** (wrapper unused) |

## Tier A — recommended safe ports

### A1. QR code encoder

- **Files/functions:** `csharp/Rendering/QrCodeEncoder.cs`: `Encode(string)` L69,
  `Interleave` L131, `ComputeEc` L168, `GfMul` L193, `BuildMatrix` L196,
  `MaskBit` L330, `DrawFormatBits` L342, `Penalty` L363; result type `QrMatrix` L7.
- **Purity/inputs:** Pure compute. Input string → byte-mode QR version/size/modules
  for ECC level M, versions 1–10. GF(256) Reed-Solomon, interleaving, mask selection,
  format bits, penalty scoring. No I/O or UI.
- **Expected benefit:** High. Self-contained numeric workload with zero dependencies;
  removes managed per-module loops from the pairing-QR path (`LiquidGlassRenderer.cs:2046`)
  and CLI generator (`Program.cs:361`).
- **Risk/notes:** Low, but exact parity matters: version choice, mask selection,
  format-bit placement, and EC interleaving define what scanners decode. Add parity
  vectors across versions 1–10 and capacity boundaries (including non-ASCII UTF-8
  payloads if supported) before switching callers.

### A2. Lyrics parsing

- **Files/functions:** `csharp/Services/WindowsSystemHooks.Media.cs`:
  `CleanMediaTitleForLyrics` L726, `CleanMediaArtistForLyrics` L734, public
  `ParseLrcLyrics(string)` L744, `ParsePlainLyrics(string)` L774.
- **Purity/inputs:** Pure string parsing. Inputs are LRC text (timestamps + lines)
  and plain lyrics text plus title/artist cleanup; outputs are `List<LyricLine>` /
  cleaned strings. Callers at `WindowsSystemHooks.Media.cs:633-634, 683, 689, 723`.
- **Expected benefit:** Medium. Removes regex/string allocation churn on the media
  polling path; logic is small and deterministic. Self-test exists at
  `csharp/Program.SelfTests.cs:323`.
- **Risk/notes:** Low. Must preserve timestamp formats, multi-timestamp lines,
  metadata-tag skipping, and Unicode/whitespace behavior. Keep the network lyric
  fetch in C#.

### A3. GitHub contribution HTML parsing

- **Files/functions:** `csharp/Services/GitHubService.cs`: `ParseDays(string html)`
  L377, `ParseTotal(string html)` L422.
- **Purity/inputs:** Pure HTML attribute/text parsing → `List<GitHubDay>` and yearly
  total. Fetching stays in `GitHubService`; tests in `csharp/ToolsDiagnostics.cs:51-55`.
- **Expected benefit:** Medium. Non-trivial regex/string scanning over a large HTML
  page; native parsing removes temporary string allocations.
- **Risk/notes:** Low-medium. GitHub markup changes can break either implementation;
  regex/attribute semantics must match exactly. Input can be passed as UTF-8 bytes to
  avoid an extra marshaled copy.

### A4. Spring physics

- **Files/functions:** `csharp/Core/SpringPhysics.cs`: `SpringPresets.CubicEaseOut`
  L27, `CubicEaseInOut` L34, `SnapDipToWholePixel` L42; `Spring.IsSettled` L78,
  `IsVisuallyThere` L87, `StepExponential` L94, `Step` L112.
- **Purity/inputs:** Pure float math over small mutable state (position/velocity/target)
  and specs; no I/O. Called every frame from `IslandMainForm.Rendering.cs` (e.g.
  L342–395, 475–476).
- **Expected benefit:** Low individually, medium if a batch stepper is exposed like
  existing `op_radial_step_springs`. Single-scalar P/Invoke per spring would likely be
  slower than the current managed math.
- **Risk/notes:** Low-medium. Float rounding differences can alter settle
  detection/animation cadence; parity tests should assert final position, settlement
  timing tolerance, and reduced-motion behavior. Only port if batched with a clear win.

### A5. Stock quote/target helpers

- **Files/functions:** `csharp/Services/StockQuotes.cs`: `ParseChart(string json, string symbol)`
  L143, `EvaluateTargets(StockTarget, double, StockAlertState)` L188, `FormatPrice` L265,
  `FormatChange` L274, `StatusLine` L283, `AgeText` L297.
- **Purity/inputs:** `EvaluateTargets` and the timestamp/formatters are pure; `ParseChart`
  parses a small JSON chart payload. No network in these functions. Tests in
  `csharp/Program.Tests.cs:1888-1917`.
- **Expected benefit:** Low-medium. Polling parses charts for pinned symbols and checks
  targets; native parsing avoids `JsonDocument`/allocation overhead.
- **Risk/notes:** Low-medium. JSON field/error handling and invariant-culture number
  formatting (`$205.00`, percentages, relative ages) must match exactly. HTTP fetch
  and alert-state orchestration stay in C#.

### A6. Online Friends / Discord JSON mapping

- **Files/functions:** `csharp/Services/OnlineFriendsService.cs`: `RankFriend` L156,
  `ParseSteamFriendIds(string json)` L212, `ParseSteamPlayers(string json)` L233,
  `ParseXboxFriends(string json)` L285; `csharp/Services/DiscordService.cs`:
  `ParseRelationships(JsonElement root)` L856.
- **Purity/inputs:** Pure JSON → friend records/IDs and ranking. Steam/Xbox parse
  strings; Discord currently takes an already-parsed `JsonElement` (network/RPC stays
  in C#), so a port needs a raw-JSON or field-list boundary. Tests in
  `csharp/Program.Tests.cs:1951-1979`.
- **Expected benefit:** Low-medium. Small payloads parsed on refresh intervals; Rust
  saves some allocation and keeps parsing consistent with other native JSON helpers.
- **Risk/notes:** Low-medium. Missing/renamed fields and malformed JSON must degrade
  identically (skip or empty list, no throw). Preserve sort/rank tie-breaking and
  timestamp fields.

### A7. AI usage JSON/JSONL accounting

- **Files/functions:** `csharp/Services/AiUsageService.cs`: `TryParseClaudeUsage(...)`
  L433, `TryParseCodexUsage(...)` L468; callers at L337, L398, L404. Pairs with the
  already-native but unused `op_scan_jsonl_tokens` (`RustNativeBridge.TryScanJsonlTokens`
  L127) and existing `op_extract_jsonl_last_prompt`.
- **Purity/inputs:** Pure JSON parsing/aggregation of token counters and timestamps;
  the file enumeration/JSONL reading around it is I/O. Best port boundary is a native
  scanner that reads the JSONL files and returns aggregated totals/status.
- **Expected benefit:** Medium. Log files can be large; Rust avoids per-line JSON
  allocations and can reuse the existing zero-GC token scanner (`op_scan_jsonl_tokens`
  currently has no caller).
- **Risk/notes:** Medium. Must match malformed-line tolerance, dedup/rolling-window
  accounting, `DateTimeOffset`/timezone handling, and missing-field defaults. Keep
  watchers/UI state in C#; start with parity against the existing parser tests
  (`csharp/ToolsDiagnostics.cs:60`).

### A8. AI response text extraction

- **Files/functions:** `csharp/Services/AiChatService.cs`: `ParseResponseForTest(string provider, string json)`
  L721, `ExtractOpenAiText(JsonElement)` L729, `ExtractAnthropicText(JsonElement)` L749,
  `ReadError(string body, int status)` L763.
- **Purity/inputs:** Pure JSON → concatenated text/error message for OpenAI and
  Anthropic response shapes. HTTP request/streaming stays in C#.
- **Expected benefit:** Low-medium. Runs once per chat response; trivial port, small
  allocation win, useful if chat transport is ever moved.
- **Risk/notes:** Low. Must preserve handling of empty/missing content arrays, multiple
  text parts, and error-body truncation. Tests at `csharp/ToolsDiagnostics.cs:118-119`.

## Tier B — possible, lower benefit or extra care

- **Config profile parse/export** — `csharp/Core/ConfigProfiles.cs`: `Export` L50,
  `Parse` L221, `ApplyText` L398, `NormalizeName` L409, `CleanId` L141,
  `TryInt` L169, `TryFloat` L179, `TryBool` L189, `TryIdList` L199, `EnumOk` L213.
  Pure but config-compatibility sensitive (field order, clamping, versioning).
  Port only with round-trip parity tests; low performance benefit.
- **Hotkey spec parsing** — `csharp/IslandMainForm.cs`: `TryParseHotkey` L812,
  `TryNormalizeHotkey` L884. Pure string → modifier/VK mapping; low benefit, risk of
  changing accepted key names or normalization of user hotkeys.
- **Small formatters/mappings** — low value, mostly tied to UI formatting/culture:
  `csharp/Rendering/StencilFont.cs` (`Supports` L26, `SupportsAll` L28, `WidthOf` L38),
  `csharp/UI/WhatsNewWindow.cs` (`ParseNotes` L110),
  `csharp/Services/FileConversionService.cs` (`FormatsFor` L62),
  `csharp/Services/WeatherService.cs` (`DescribeWmoCode` L173, `IconForCondition` L194),
  `csharp/Services/MemoryOptimizerService.cs` (`FormatBytes` L570),
  `csharp/UI/IslandTabsRenderer.cs` (`FormatTimeSec` L119),
  `csharp/UI/IslandTabsRenderer.Widgets.cs` (`FormatRateText` L658),
  `csharp/UI/DesktopWidgets.cs` (`FormatRate` L1500),
  `csharp/UI/QuickLookPreviewForm.cs` (`FormatSize` L676).
- **Telemetry ring buffer** — `csharp/Core/TelemetryHistory.cs`: `Sample` L27,
  `Copy` L43, `Peak` L64. Tiny static ring buffer; crossing the bridge or moving the
  full sample stream costs more than the math saved.
- **Theme color math** — `csharp/Core/Models.cs`: `ThemeSpec.RelativeLuminance` L204,
  `AdaptiveInkForBackground` L210, `LerpColor` L223, `Lerp` L233. Tiny/rare; keep in
  C# unless a batch theme pipeline appears.
- **Misc small helpers** — `csharp/Services/WindowsSystemHooks.Agents.cs`
  (`CleanPromptPreview` L91, `ParseFreeBuffStatusFile` L806);
  `csharp/Services/AutoUpdater.cs` (`ParseReleasesJson` L253; parse only — keep URL
  allowlist/digest policy in C#); `csharp/Services/FaviconCache.cs` (`NormalizeKey` L32);
  `csharp/Core/AppStateAndConfig.cs` (`ComputePinnedDigest` L1197,
  `ComputeReminderDigest` L1208); `csharp/Services/TerminalService.cs` (`Clean` L218).
  Each is small and low-frequency; some depend on .NET regex/Unicode semantics.
- **Local HTTP request parsing** — `csharp/Services/LocalNetworkServers.cs`:
  `ParseHttpRequest` L582, `ParseFormPairs` L615, `SanitizeAsciiFilename` L657.
  Pure, but a network-facing trust boundary. Keep in C# unless ported with parity and
  fuzz tests; no meaningful upside at current traffic levels.
- **AVI test clip writer** — `csharp/Services/VideoTestClip.cs`: `Run` L24,
  `WriteAvi` L111. Test-only round-trip fixture for Media Foundation; low value.

## Tier C — keep in C#/.NET (do not port)

- **Win32/COM/P-Invoke and OS integration:** `WindowsSystemHooks*.cs`,
  `EasySnapService.cs` overlay/manager, `WindowsAppInstaller.cs`, `CredentialStore.cs`,
  `SecondScreenService.cs`, `NativeOsd.cs`, `MemoryTrimmer.cs`, `ShellIntegration.cs`,
  `MemoryOptimizerService.cs`, `StorageOptimizerService.cs`,
  `WindowsToastInterceptor.cs`, `TrayIcons.cs`, `VideoWallpaperDecoder.cs`
  (Media Foundation), and GDI+ image decoding (`FaviconCache.DecodeToNormalized64`,
  `QuickLookPreviewForm.DecodeImageFast`).
- **UI and rendering orchestration:** `IslandMainForm*.cs`, `IslandTabsRenderer*.cs`,
  `SettingsWindow*.cs`, `OnboardingWindow`, `QuickStartWindow`, `WhatsNewWindow`,
  `PhoneTransferQrWindow`, `DesktopWidgets`, `LiquidGlassRenderer`, `SkiaLiquidGlass`
  (Skia calls only; pixel blurs/sampling already run in Rust), `UiFonts`, `BrandLogo`,
  `AppIcons`, accessibility code.
- **Networking/TLS/HTTP/WebSocket:** `LocalNetworkServers` servers/TLS,
  `DiscordService` RPC/voice, `AiChatService` HTTP, `GitHubService` fetch,
  `StockQuotes` / `WeatherService` / `OnlineFriendsService` HTTP, `AutoUpdater`
  network/download/install, `IosDeckWebApp`, `WebViewWindow` (WebView2).
- **Security boundaries:** `UpdateVerification.cs` (URL allowlist + SHA-256
  digest/verify), `CredentialStore.cs`, pairing/TLS trust code. Keep audited BCL crypto
  in C#.
- **State/persistence orchestration:** `AppStateAndConfig.cs` I/O (except pure digest
  helpers), `Localization*.cs` tables (hot dictionary lookups; UTF-8 marshaling would
  be slower), `ConfigProfiles` mapping unless parity-tested.
- **Android app (`App/`):** stays Java/Android.

## Suggested first ports

1. QR encoder (A1) — self-contained, highest confidence, parity fixtures easy.
2. Lyrics parsing (A2) and GitHub HTML parsing (A3) — pure string scanners with
   immediate allocation wins.
3. AI usage scanning (A7) — activate existing `op_scan_jsonl_tokens` and expand it
   carefully with parity tests.
