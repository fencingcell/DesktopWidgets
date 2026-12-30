# 双键下拉快速搜索（Pull-Down Spotlight Search）Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build the Apple HIG × Dark Smoked Liquid Glass pull-down Spotlight search triggered by holding Left + Right mouse buttons and dragging downward (desktop blank area by default, optional global mode with fullscreen/process exclusion), providing lazy-indexed app launch, offline calculator, web search/URL launch, and optional hotkey fallback with zero idle CPU/GPU overhead.

**Architecture:** Align the `vibrant-archimedes` worktree to latest baseline `640094a` first. Pure gesture state machine, expression evaluator, fuzzy app matcher, query router, usage store, config, and bilingual strings live in `DesktopWidgets.Core` with full xUnit TDD coverage. `DesktopWidgets.Win32` adds an isolated-thread low-level mouse chord hook (microsecond non-tracking fast path, desktop/fullscreen/blacklist detection, `WM_CANCELMODE` + button-up suppression), `RegisterHotKey` service, lazy Start Menu/Desktop/`AppsFolder` app catalog, and on-demand icon extractor. `DesktopWidgets.App` extracts `IBackdropTarget` so a standalone `Topmost` two-phase `SpotlightOverlayWindow` reuses `DesktopBackdropService` HLSL refraction on desktop while falling back to native Win11 Acrylic over normal windows, wired via `SpotlightCoordinator` into `WidgetManager`, `TrayController`, and `SettingsWindow`.

**Tech Stack:** .NET 10 (`net10.0` Core/Tests, `net10.0-windows10.0.22621.0` Win32/App), WPF, Win32 P/Invoke & Shell COM (`FOLDERID_AppsFolder`), HLSL `ps_3_0`, xUnit.

## Global Constraints

- `DesktopWidgets.Core` MUST have zero WPF, WinForms, Win32, or external NuGet dependencies.
- Entire process runs as `level="asInvoker"` (zero UAC); never spawn PowerShell subprocesses for UWP discovery.
- Keep `GeneralConfig.CurrentConfigVersion = 3`; initialize `AppConfig.Search` safely in `Normalize()` so existing users' themes and widget layouts are preserved.
- Follow `docs/design-system.md`: `24px` outer corner radius (`CrystalLiquid`), `12px` uniform outer margin, `12px` concentric inner pills (`InnerGlassPillStyle`), `8px` concentric selected row inside `4px` padding, `7px` micro badges, `1px` `GlassHairlineDividerStyle`, `Tabular` numerals on dynamic numbers, zero `DropShadowEffect` on `<= 12px` text, `TextFormattingMode="Display"`, full `ZhCN` / `EnUS` live localization in `AppStrings.cs`.
- Follow `docs/superpowers/plans/2026-12-28-desktop-widgets-performance.md`: zero idle CPU/GPU/backdrop traffic when Spotlight is hidden, no background timers or permanent `FileSystemWatcher`, lazy app index with 10-minute stale refresh on open, LRU-64 frozen `32x32` icon cache, never wake `DesktopBackdropService` in global-over-app Acrylic mode.
- Privacy & security (`AGENTS.md`): never log or persist user search queries or expressions (`search-usage.json` stores only `AppKey`, `LaunchCount`, `LastUsedUtc`); allow only `http://` and `https://` for URL/web launches; sanitize `AppUserModelId`.
- Final verification gate: `dotnet build DesktopWidgets.sln -c Release -m:1` (0 warnings, 0 errors) and `dotnet test tests\DesktopWidgets.Tests\DesktopWidgets.Tests.csproj -c Release --no-build` (100% pass).

---

## File Map

- **Create**:
  - `src/DesktopWidgets.Core/Search/SearchModels.cs` — immutable models (`AppIndexEntry`, `SearchResultKind`, `SearchResultItem`, `SearchUsageRecord`, `PullGesturePhase`, `PullGestureSnapshot`, `PullGestureUpdate`).
  - `src/DesktopWidgets.Core/Search/PullSearchGestureMachine.cs` — pure state machine for Left+Right chord pull-down, rubber-band curve, hysteresis, commit/cancel, `DrainingRelease`.
  - `src/DesktopWidgets.Core/Search/ExpressionEvaluator.cs` — pure recursive-descent offline calculator with full-width operator normalization and safety limits.
  - `src/DesktopWidgets.Core/Search/AppEntryMatcher.cs` — fuzzy/prefix/acronym/subsequence scoring with frequency + recency decay boost.
  - `src/DesktopWidgets.Core/Search/SearchQueryRouter.cs` — explicit engine prefix routing, calculator integration, app matching, URL validation, default web search fallback.
  - `src/DesktopWidgets.Core/Search/SearchUsageStore.cs` — atomic `.tmp` persistence of app launch counts (`search-usage.json`), zero query text stored.
  - `src/DesktopWidgets.Win32/Input/MouseChordGestureHook.cs` — dedicated Win32 message-loop thread running `WH_MOUSE_LL`, desktop/global/fullscreen/blacklist gating, DPI lookup, `WM_CANCELMODE` + button-up suppression.
  - `src/DesktopWidgets.Win32/Input/GlobalHotkeyService.cs` — `RegisterHotKey` wrapper for optional Spotlight keyboard shortcut.
  - `src/DesktopWidgets.Win32/Search/WindowsAppCatalogProvider.cs` — lazy enumeration of Start Menu, Desktop `.lnk/.url`, and `FOLDERID_AppsFolder` UWP apps via native Shell COM + safe launch helpers.
  - `src/DesktopWidgets.Win32/Search/ShellIconExtractor.cs` — on-demand `32x32` icon extraction (`IShellItemImageFactory` / `SHGetFileInfo`) returning BGRA pixel payload or `HBITMAP` cleanly disposed.
  - `src/DesktopWidgets.App/Services/IBackdropTarget.cs` — minimal backdrop sampling interface shared by `WidgetWindowBase` and `SpotlightOverlayWindow`.
  - `src/DesktopWidgets.App/Views/SpotlightOverlayWindow.xaml` & `SpotlightOverlayWindow.xaml.cs` — standalone `Topmost` two-phase Apple HIG Liquid Glass overlay with adaptive desktop HLSL / global Acrylic backdrop.
  - `src/DesktopWidgets.App/Services/SpotlightCoordinator.cs` — orchestrates gesture hook, hotkey, lazy catalog refresh, LRU-64 icon cache, usage store, fullscreen/power resets, and backdrop wake handshake.
  - `tests/DesktopWidgets.Tests/PullSearchGestureMachineTests.cs`
  - `tests/DesktopWidgets.Tests/ExpressionEvaluatorTests.cs`
  - `tests/DesktopWidgets.Tests/SearchQueryRouterAndMatcherTests.cs`
  - `tests/DesktopWidgets.Tests/SearchUsageStoreTests.cs`
- **Modify**:
  - `src/DesktopWidgets.Core/Config/AppConfig.cs` — add `SearchWebEngine` enum and `SearchConfig` with normalization.
  - `src/DesktopWidgets.Core/Localization/AppStrings.cs` — add all `ZhCN` / `EnUS` strings for Spotlight, tray, and settings.
  - `src/DesktopWidgets.Win32/Interop/NativeMethods.cs` — add mouse hook, `PostMessage`, `WindowFromPoint`, `GetAncestor`, `MonitorFromPoint`, `GetDpiForMonitor`, `RegisterHotKey` P/Invokes.
  - `src/DesktopWidgets.Win32/Windowing/DesktopWindowHost.cs` — add `ApplyOverlayStyle` / `SetOverlayNoActivate` / `MoveTopmostNoActivate` helpers for `SpotlightOverlayWindow`.
  - `src/DesktopWidgets.App/Views/WidgetWindowBase.cs` — implement `IBackdropTarget`.
  - `src/DesktopWidgets.App/Services/DesktopBackdropService.cs` — accept `IReadOnlyList<IBackdropTarget>` instead of `IReadOnlyList<WidgetWindowBase>`.
  - `src/DesktopWidgets.App/Services/WidgetManager.cs` — instantiate & wire `SpotlightCoordinator`, backdrop wake callback, pause/lock/display resets, live config & language sync, clean disposal.
  - `src/DesktopWidgets.App/Services/TrayController.cs` — add "Open Quick Search" and "Enable Pull-Down Search" items.
  - `src/DesktopWidgets.App/Views/SettingsWindow.xaml` & `SettingsWindow.xaml.cs` — add "Quick Search" sidebar nav & dark Fluent settings page.
  - `tests/DesktopWidgets.Tests/ConfigStoreTests.cs`, `RefreshChangesTests.cs`, `LocalizationTests.cs` — extend tests for `SearchConfig`.

---

### Task 0: Align Worktree Baseline to `640094a`

**Files:**
- Sync tracked working tree files from `640094a` while keeping `docs/superpowers/specs/2026-12-30-pull-down-spotlight-search-design.md` and `docs/superpowers/plans/2026-12-30-pull-down-spotlight-search.md`.

- [ ] **Step 1: Apply `640094a` tree to current worktree**
  Run:
  ```powershell
  git checkout 640094a -- .
  git status --short
  ```
  Expected: `docs/design-system.md`, `docs/superpowers/plans/2026-12-28-desktop-widgets-performance.md`, and the 64 updated files from `640094a` are now present alongside the two new `2026-12-30` spec/plan docs.

- [ ] **Step 2: Verify clean Release build and existing 158 tests pass before feature edits**
  Run:
  ```powershell
  dotnet build DesktopWidgets.sln -c Release -m:1
  dotnet test tests\DesktopWidgets.Tests\DesktopWidgets.Tests.csproj -c Release --no-build
  ```
  Expected: `0 Warning(s)`, `0 Error(s)`, all existing tests PASS.

---

### Task 1: Core Config, Refresh Isolation & Bilingual Strings (`AppConfig` + `AppStrings`)

**Files:**
- Modify: `src/DesktopWidgets.Core/Config/AppConfig.cs`
- Modify: `src/DesktopWidgets.Core/Localization/AppStrings.cs`
- Test: `tests/DesktopWidgets.Tests/ConfigStoreTests.cs`
- Test: `tests/DesktopWidgets.Tests/RefreshChangesTests.cs`
- Test: `tests/DesktopWidgets.Tests/LocalizationTests.cs`

**Interfaces:**
- Produces:
  - `public enum SearchWebEngine { Bing, Google, Baidu, Custom }`
  - `public sealed class SearchConfig { Enabled, AllowGlobalTrigger, TriggerDistancePx, DefaultEngine, CustomSearchUrlTemplate, EnableHotkey, HotkeyGesture, ExcludedProcesses }`
  - `AppConfig.Search` property normalized in `AppConfig.Normalize()`.
  - All Spotlight/Settings/Tray properties on `LocalizedStrings` (`ZhCN` and `EnUS`).

- [ ] **Step 1: Write failing tests in `ConfigStoreTests.cs` and `RefreshChangesTests.cs`**
  Add test in `ConfigStoreTests.cs`:
  ```csharp
  [Fact]
  public void SearchConfig_DefaultsAndLegacyJsonNormalization_WorkSafely()
  {
      var tempFile = Path.Combine(Path.GetTempPath(), $"dw-search-cfg-{Guid.NewGuid():N}.json");
      try
      {
          File.WriteAllText(tempFile, """{"General":{"ConfigVersion":3,"Theme":"DarkFrost","CardWidth":300}}""");
          var store = new ConfigStore(tempFile);
          var cfg = store.Load();

          Assert.Equal(WidgetTheme.DarkFrost, cfg.General.Theme);
          Assert.Equal(300, cfg.General.CardWidth);
          Assert.NotNull(cfg.Search);
          Assert.True(cfg.Search.Enabled);
          Assert.False(cfg.Search.AllowGlobalTrigger);
          Assert.Equal(84, cfg.Search.TriggerDistancePx);
          Assert.Equal(SearchWebEngine.Bing, cfg.Search.DefaultEngine);
          Assert.False(cfg.Search.EnableHotkey);
          Assert.Equal("Alt+Space", cfg.Search.HotkeyGesture);
          Assert.Empty(cfg.Search.ExcludedProcesses);

          cfg.Search.TriggerDistancePx = 999;
          cfg.Search.ExcludedProcesses = [" Blender.exe ", "CS2", "blender", ""];
          cfg.Search.CustomSearchUrlTemplate = "javascript:alert(1)";
          cfg.Normalize();

          Assert.Equal(160, cfg.Search.TriggerDistancePx);
          Assert.Equal(["Blender", "CS2"], cfg.Search.ExcludedProcesses);
          Assert.Equal(string.Empty, cfg.Search.CustomSearchUrlTemplate);
      }
      finally
      {
          if (File.Exists(tempFile)) File.Delete(tempFile);
      }
  }
  ```
  Add test in `RefreshChangesTests.cs`:
  ```csharp
  [Fact]
  public void SearchConfigChange_DoesNotTriggerUnrelatedWidgetRefreshes()
  {
      var before = AppConfig.CreateDefault();
      var after = AppConfig.CreateDefault();
      after.Search.AllowGlobalTrigger = true;
      after.Search.TriggerDistancePx = 100;
      after.Search.DefaultEngine = SearchWebEngine.Google;

      var changes = RefreshChanges.Compare(before, after);
      Assert.False(changes.Weather);
      Assert.False(changes.Calendar);
      Assert.False(changes.CustomApis);
      Assert.False(changes.Battery);
  }
  ```

- [ ] **Step 2: Run tests to verify RED**
  Run: `dotnet test tests\DesktopWidgets.Tests\DesktopWidgets.Tests.csproj --filter "ConfigStoreTests|RefreshChangesTests"`
  Expected: FAIL to compile (`SearchConfig` / `SearchWebEngine` not defined).

- [ ] **Step 3: Implement `SearchWebEngine`, `SearchConfig`, normalization, and `AppStrings` bilingual entries**
  - Add `SearchWebEngine` enum and `SearchConfig` class in `src/DesktopWidgets.Core/Config/AppConfig.cs`, plus `public SearchConfig Search { get; set; } = new();` on `AppConfig`.
  - In `AppConfig.Normalize()`:
    - Initialize `Search ??= new SearchConfig();`
    - Clamp `Search.TriggerDistancePx = Math.Clamp(Search.TriggerDistancePx, 48, 160);`
    - Sanitize `Search.CustomSearchUrlTemplate` (keep only trimmed `http://` or `https://` URI templates; otherwise empty string).
    - Normalize `Search.HotkeyGesture` (fallback to `"Alt+Space"` if blank).
    - Normalize `Search.ExcludedProcesses`: trim, strip trailing `.exe` (case-insensitive), remove blanks, deduplicate case-insensitively.
  - Add all bilingual Spotlight strings (`TrayOpenSearch`, `TraySearchEnabled`, `NavSearch`, `PageSearchTitle`, `SecSearchGesture`, `SecSearchEngine`, `SecSearchHotkey`, `SearchPullHint`, `SearchReleaseHint`, `SearchPlaceholder`, `SearchBadgeApp`, `SearchBadgeCalc`, `SearchBadgeWeb`, `SearchBadgeUrl`, `SearchActionCopyHint`, `SearchCopiedToast`, `SearchOpenUrlHint`, `SearchWebHintFormat`, `SearchNoResults`, `SearchIndexingHint`, `BtnRefreshAppIndex`, `MsgAppIndexRefreshedFormat`, `MsgHotkeyConflict`, etc.) to `LocalizedStrings`, `AppStrings.ZhCN`, and `AppStrings.EnUS`.

- [ ] **Step 4: Run tests to verify GREEN**
  Run: `dotnet test tests\DesktopWidgets.Tests\DesktopWidgets.Tests.csproj --filter "ConfigStoreTests|RefreshChangesTests|LocalizationTests"`
  Expected: PASS.

---

### Task 2: Core Gesture State Machine (`PullSearchGestureMachine`)

**Files:**
- Create: `src/DesktopWidgets.Core/Search/SearchModels.cs`
- Create: `src/DesktopWidgets.Core/Search/PullSearchGestureMachine.cs`
- Create: `tests/DesktopWidgets.Tests/PullSearchGestureMachineTests.cs`

**Interfaces:**
- Produces:
  - `PullGesturePhase`: `Idle`, `SingleButtonDown`, `Passthrough`, `ChordArmed`, `Pulling`, `ArmedToCommit`, `DrainingRelease`
  - `MouseChordButton`: `Left`, `Right`
  - `PullGestureAction`: `None`, `PullUpdated`, `Commit`, `Cancel`
  - `PullGestureUpdate(PullGestureAction Action, PullGesturePhase Phase, double Progress, double VisualOffsetDp, bool IsArmed, bool SuppressInput, bool SendCancelMode)`
  - `PullSearchGestureMachine` methods:
    - `OnButtonDown(MouseChordButton button, double xDp, double yDp, long timestampMs, Func<bool> canStartChord) -> PullGestureUpdate`
    - `OnMove(double xDp, double yDp, long timestampMs) -> PullGestureUpdate`
    - `OnButtonUp(MouseChordButton button, long timestampMs) -> PullGestureUpdate`
    - `Reset() -> PullGestureUpdate`
    - `UpdateTriggerDistance(double triggerDistanceDp)`
    - `IsTrackingActive` (`bool` — fast-path flag for hook thread)
    - `ComputeRubberBandOffset(double rawDyDp)` (`static double`)

- [ ] **Step 1: Write failing tests in `tests/DesktopWidgets.Tests/PullSearchGestureMachineTests.cs`**
  Cover all state transitions and edge cases:
  1. Left down then Right down within `260ms` and `<= 12dp` movement, drag down past `16dp` deadzone enters `Pulling` with `SendCancelMode = true` once; dragging to `>= 84dp` enters `ArmedToCommit`; releasing either button immediately emits `Commit` and enters `DrainingRelease`; releasing second button returns `Idle` with `SuppressInput = true`.
  2. Right down first then Left down within `260ms` works symmetrically.
  3. Second button pressed after `> 260ms` or after dragging `> 12dp` stays `Passthrough` and never hijacks drag.
  4. Dragging horizontally or upward past `16dp` transitions to `Passthrough` (never enters `Pulling`), returning `Idle` once both buttons released.
  5. Hysteresis: once `ArmedToCommit` at `rawDy = 86dp`, pulling slightly back to `rawDy = 76dp` (`>= 84 - 14`) stays armed; pulling back to `rawDy = 68dp` (`< 70dp`) disarms back to `Pulling`; releasing then emits `Cancel`.
  6. Rubber-band curve `ComputeRubberBandOffset` is strictly monotonic for `rawDy >= 0`, equals `0` at `0`, and stays strictly below `52dp` cap.
  7. `canStartChord() == false` (e.g., over app in desktop-only mode or fullscreen) keeps state in `Passthrough` and never suppresses input.
  8. `DrainingRelease` auto-resets after `450ms` timeout if a second button-up was lost, and `Reset()` during `Pulling` emits `Cancel` and returns to `Idle`.

- [ ] **Step 2: Run tests to verify RED**
  Run: `dotnet test tests\DesktopWidgets.Tests\DesktopWidgets.Tests.csproj --filter PullSearchGestureMachineTests`
  Expected: FAIL to compile.

- [ ] **Step 3: Implement `SearchModels.cs` and `PullSearchGestureMachine.cs`**
  Implement exact constants: `ChordWindowMs = 260`, `ChordMoveToleranceDp = 12.0`, `DeadzoneDp = 16.0`, `DownwardSlopeRatio = 1.35`, `HysteresisDp = 14.0`, `MaxVisualTravelDp = 52.0`, `DampingConstantDp = 72.0`, `DrainTimeoutMs = 450`. Track `_leftDown` / `_rightDown` bitflags cleanly so `DrainingRelease` exits as soon as both buttons are up or timeout elapses.

- [ ] **Step 4: Run tests to verify GREEN**
  Run: `dotnet test tests\DesktopWidgets.Tests\DesktopWidgets.Tests.csproj --filter PullSearchGestureMachineTests`
  Expected: PASS.

---

### Task 3: Offline Calculator (`ExpressionEvaluator`)

**Files:**
- Create: `src/DesktopWidgets.Core/Search/ExpressionEvaluator.cs`
- Create: `tests/DesktopWidgets.Tests/ExpressionEvaluatorTests.cs`

**Interfaces:**
- Produces:
  - `public readonly record struct ExpressionEvaluationResult(double Value, string FormattedDisplay, string CopyText)`
  - `public static bool TryEvaluate(string? input, out ExpressionEvaluationResult result)`

- [ ] **Step 1: Write failing tests in `tests/DesktopWidgets.Tests/ExpressionEvaluatorTests.cs`**
  Cover:
  1. Precedence & parentheses: `2 + 3 * 4 -> 14`, `(2 + 3) * 4 -> 20`, `-5 + 3 -> -2`.
  2. Right-associative power: `2 ^ 3 ^ 2 -> 512`.
  3. Floating-point cleanup: `0.1 + 0.2 -> CopyText == "0.3"`.
  4. Full-width Chinese IME operators: `（１２＋８）×３÷５ -> 12` / `(12＋8)×3÷5 -> 12`.
  5. Functions & constants: `sqrt(144) -> 12`, `abs(-7.5) -> 7.5`, `round(pi, 2)` or `round(3.6) -> 4`, `sin(0) -> 0`, `log10(1000) -> 3`, `2 * pi`.
  6. Non-trigger & safety guards: `"2026"` -> `false`, `"360"` -> `false`, `"1/0"` -> `false`, `"hello + world"` -> `false`, depth `> 64` nested parens -> `false`, length `> 256` -> `false`.

- [ ] **Step 2: Run tests to verify RED**
  Run: `dotnet test tests\DesktopWidgets.Tests\DesktopWidgets.Tests.csproj --filter ExpressionEvaluatorTests`
  Expected: FAIL to compile.

- [ ] **Step 3: Implement `ExpressionEvaluator.cs`**
  Pure recursive-descent tokenizer + parser (`Expression -> Term -> Power -> Unary -> Primary`), enforcing `MaxLength = 256`, `MaxDepth = 64`, requiring at least one operator or function/constant evaluation (`hasCalculation`) so bare numbers do not trigger, rejecting `NaN`/`Infinity`, and formatting clean decimal output (`G12` / rounded decimal cleanup with thousand-separated `FormattedDisplay` and raw numeric `CopyText`).

- [ ] **Step 4: Run tests to verify GREEN**
  Run: `dotnet test tests\DesktopWidgets.Tests\DesktopWidgets.Tests.csproj --filter ExpressionEvaluatorTests`
  Expected: PASS.

---

### Task 4: Fuzzy App Matcher, Query Router & Usage Store (`AppEntryMatcher` + `SearchQueryRouter` + `SearchUsageStore`)

**Files:**
- Create: `src/DesktopWidgets.Core/Search/AppEntryMatcher.cs`
- Create: `src/DesktopWidgets.Core/Search/SearchQueryRouter.cs`
- Create: `src/DesktopWidgets.Core/Search/SearchUsageStore.cs`
- Create: `tests/DesktopWidgets.Tests/SearchQueryRouterAndMatcherTests.cs`
- Create: `tests/DesktopWidgets.Tests/SearchUsageStoreTests.cs`

**Interfaces:**
- Produces:
  - `AppEntryMatcher.Rank(string query, IReadOnlyList<AppIndexEntry> catalog, IReadOnlyDictionary<string, SearchUsageRecord> usage, DateTimeOffset nowUtc, int maxResults = 6) -> IReadOnlyList<AppMatchResult>`
  - `SearchQueryRouter.BuildResults(string rawQuery, SearchConfig config, IReadOnlyList<AppIndexEntry> catalog, IReadOnlyDictionary<string, SearchUsageRecord> usage, DateTimeOffset nowUtc, AppLanguage language) -> SearchQueryOutput` (containing `IReadOnlyList<SearchResultItem> Items` and `string ActiveEngineBadge`)
  - `SearchQueryRouter.TryBuildSafeWebUrl(string input, out string normalizedUrl)` (`http`/`https` only)
  - `SearchQueryRouter.BuildEngineSearchUrl(SearchWebEngine engine, string customTemplate, string query) -> string`
  - `SearchUsageStore(string? explicitPath = null)` with `Load()`, `RecordLaunch(string appKey, DateTimeOffset nowUtc)`, `GetSnapshot()` (atomic `.tmp` write, stores ONLY `AppKey`, `LaunchCount`, `LastUsedUtc`).

- [ ] **Step 1: Write failing tests in `SearchQueryRouterAndMatcherTests.cs` and `SearchUsageStoreTests.cs`**
  Cover:
  1. Prefix > acronym (`vsc` matches `Visual Studio Code`) > substring > subsequence; executable alias (`wechat` matches `微信` with alias `WeChat.exe`).
  2. Frequency + recency decay boosts frequently launched app above equal-score peer.
  3. Explicit prefixes (`g query`, `b query`, `bing query`, `bd query`, `gh query`, `bl query`) prioritize web search directly and update `ActiveEngineBadge` without noisy app hits.
  4. Calculator result appears at top when valid expression entered alongside web fallback.
  5. Safe URL detection: `github.com`, `https://example.com/a`, `localhost:3000` produce URL item; `javascript:alert(1)` and `file:///C:/Windows` are rejected as URLs.
  6. Custom search template properly URL-encodes query (`Uri.EscapeDataString`).
  7. `SearchUsageStore` round-trip persistence, corrupt JSON graceful fallback, and confirmation that serialized JSON contains only app keys/counts/timestamps.

- [ ] **Step 2: Run tests to verify RED**
  Run: `dotnet test tests\DesktopWidgets.Tests\DesktopWidgets.Tests.csproj --filter "SearchQueryRouterAndMatcherTests|SearchUsageStoreTests"`
  Expected: FAIL to compile.

- [ ] **Step 3: Implement `AppEntryMatcher.cs`, `SearchQueryRouter.cs`, and `SearchUsageStore.cs`**
  Ensure zero WPF/Win32 dependencies, clean immutable records, and strict `http`/`https` validation.

- [ ] **Step 4: Run tests to verify GREEN**
  Run: `dotnet test tests\DesktopWidgets.Tests\DesktopWidgets.Tests.csproj --filter "SearchQueryRouterAndMatcherTests|SearchUsageStoreTests"`
  Expected: PASS.

---

### Task 5: Win32 Input Hook, Global Hotkey & Overlay Host Helpers (`DesktopWidgets.Win32`)

**Files:**
- Modify: `src/DesktopWidgets.Win32/Interop/NativeMethods.cs`
- Modify: `src/DesktopWidgets.Win32/Windowing/DesktopWindowHost.cs`
- Create: `src/DesktopWidgets.Win32/Input/MouseChordGestureHook.cs`
- Create: `src/DesktopWidgets.Win32/Input/GlobalHotkeyService.cs`

**Interfaces:**
- Produces:
  - `MouseChordGestureHook : IDisposable`:
    - `Start()`, `Stop()`, `UpdateSettings(bool allowGlobalTrigger, int triggerDistanceDp, IReadOnlyCollection<string> excludedProcesses)`
    - `SetSuspended(bool suspended)` (for fullscreen/lock/display-off/already-open)
    - `ResetGesture()`
    - Events: `event Action<PullGestureDispatchState>? GestureUpdated` (carries `Action`, `Phase`, `Progress`, `VisualOffsetDp`, `IsArmed`, `TriggeredOnDesktop`, `MonitorWorkRectDip`, `MonitorDpiScale`).
  - `GlobalHotkeyService : IDisposable`:
    - `bool TryRegister(string gesture, out string? errorReason)` / `Unregister()`
    - `event Action? HotkeyPressed`
  - `DesktopWindowHost`:
    - `ApplyOverlayStyle(IntPtr hwnd, bool noActivate, bool useDarkMode, GlassBackdropMode backdropMode)`
    - `SetOverlayNoActivate(IntPtr hwnd, bool noActivate)`
    - `MoveOverlayTopmost(IntPtr hwnd, int xPx, int yPx, bool noActivate)`

- [ ] **Step 1: Add Win32 P/Invokes in `NativeMethods.cs` and overlay helpers in `DesktopWindowHost.cs`**
  Add `WH_MOUSE_LL (14)`, `WM_MOUSEMOVE/LBUTTONDOWN/LBUTTONUP/RBUTTONDOWN/RBUTTONUP/CANCELMODE/HOTKEY/QUIT`, `LLMHF_INJECTED`, `MSLLHOOKSTRUCT`, `POINT`, `MSG`, `SetWindowsHookEx`, `UnhookWindowsHookEx`, `CallNextHookEx`, `GetMessage`, `TranslateMessage`, `DispatchMessage`, `PostThreadMessage`, `PostMessage`, `WindowFromPoint`, `GetAncestor`, `MonitorFromPoint`, `GetDpiForMonitor`, `RegisterHotKey`, `UnregisterHotKey`, `HWND_TOPMOST (-1)`.

- [ ] **Step 2: Implement `MouseChordGestureHook.cs`**
  - Dedicated background thread (`Name = "DesktopWidgets.MouseHook"`, `Priority = ThreadPriority.AboveNormal`) running Win32 message loop and installing `WH_MOUSE_LL` (keep delegate field rooted to prevent GC collection).
  - Hot path on `WM_MOUSEMOVE`: if `!_machine.IsTrackingActive`, immediately return `CallNextHookEx` (zero allocations, zero Win32 window queries).
  - On second button down candidate: query `WindowFromPoint` -> `GetAncestor(GA_ROOT)`, process name, class name, monitor DPI (`GetDpiForMonitor`) & `rcWork`. Evaluate desktop blank area vs global mode (`!isOwnProcess`, `!isFullscreen()`, `!isExcludedProcess`).
  - On `SendCancelMode`: `PostMessage(_downTargetHwnd, WM_CANCELMODE, IntPtr.Zero, IntPtr.Zero)`.
  - On `SuppressInput`: return `(IntPtr)1` to swallow gesture button-up / pull motion cleanly.
  - Coalesce UI progress notifications using `Interlocked.Exchange` + 16ms / single-pending gate so WPF dispatcher is never flooded.
  - Clean `Stop()` / `Dispose()` posts `WM_QUIT` to hook thread, unhooks, and joins with bounded timeout.

- [ ] **Step 3: Implement `GlobalHotkeyService.cs`**
  - Parses standard gestures (`Alt+Space`, `Ctrl+Alt+Space`, `Ctrl+Shift+Space`, etc.) to `MOD_*` + virtual key; registers/unregisters via dedicated hidden message window or hook callback without UAC; exposes registration conflict status cleanly.

- [ ] **Step 4: Build solution to verify Win32 compiles cleanly with 0 warnings**
  Run: `dotnet build DesktopWidgets.sln -c Release -m:1`
  Expected: `0 Warning(s)`, `0 Error(s)`.

---

### Task 6: Win32 Lazy App Catalog & On-Demand Shell Icon Extractor (`DesktopWidgets.Win32`)

**Files:**
- Create: `src/DesktopWidgets.Win32/Search/WindowsAppCatalogProvider.cs`
- Create: `src/DesktopWidgets.Win32/Search/ShellIconExtractor.cs`

**Interfaces:**
- Produces:
  - `WindowsAppCatalogProvider`:
    - `Task<IReadOnlyList<AppIndexEntry>> ScanAsync(CancellationToken ct)` — scans Start Menu (Common + User), Desktop (Common + User), and `FOLDERID_AppsFolder` (native Shell COM `SHGetKnownFolderItem` + `IEnumShellItems` + `IShellItem2` `PKEY_AppUserModel_ID`), deduplicates by normalized target/AUMID, filters installer/uninstall/readme noise.
    - `bool TryLaunchApp(AppIndexEntry entry, out string? error)` — safe `asInvoker` launch for `.lnk`/`.exe` or sanitized `explorer.exe shell:AppsFolder\<AUMID>`.
    - `bool TryOpenUrl(string url, out string? error)` — validates `http`/`https` and launches default browser.
  - `ShellIconExtractor`:
    - `IconPixelData? TryExtractIcon(AppIndexEntry entry, int sizePx = 32)` — returns BGRA32 pixel buffer (`Width`, `Height`, `Stride`, `Pixels`) via `IShellItemImageFactory` (supports both `.lnk`/`.exe` and `shell:AppsFolder\<AUMID>` UWP tiles!) with guaranteed `DeleteObject` cleanup of native `HBITMAP` so `App` converts directly to frozen WPF `BitmapSource` with zero GDI leaks.

- [ ] **Step 1: Implement `WindowsAppCatalogProvider.cs`**
  - Native COM interop for `IShellLinkW` (resolve `.lnk` target path / icon / working dir / exe alias without spawning WSH/PowerShell), `FOLDERID_AppsFolder` (`1E87508D-89C2-42F0-8A7E-645A0F50CA58`) for UWP apps, and `.url` parser.
  - Strict character validation on `AppUserModelId` before launching `shell:AppsFolder\<AUMID>`.

- [ ] **Step 2: Implement `ShellIconExtractor.cs`**
  - Use `SHCreateItemFromParsingName` (for filesystem paths and `shell:AppsFolder\<AUMID>`) -> `IShellItemImageFactory.GetImage(SIZE(32, 32), SIIGBF_BIGGERSIZEOK | SIIGBF_ICONONLY)` -> `GetDIBits` into `byte[]` BGRA32 -> `DeleteObject(hBitmap)` in `finally`.

- [ ] **Step 3: Build solution to verify 0 warnings / 0 errors**
  Run: `dotnet build DesktopWidgets.sln -c Release -m:1`
  Expected: `0 Warning(s)`, `0 Error(s)`.

---

### Task 7: Backdrop Abstraction & Two-Phase Liquid Glass Overlay (`IBackdropTarget` + `SpotlightOverlayWindow`)

**Files:**
- Create: `src/DesktopWidgets.App/Services/IBackdropTarget.cs`
- Modify: `src/DesktopWidgets.App/Views/WidgetWindowBase.cs`
- Modify: `src/DesktopWidgets.App/Services/DesktopBackdropService.cs`
- Create: `src/DesktopWidgets.App/Views/SpotlightOverlayWindow.xaml`
- Create: `src/DesktopWidgets.App/Views/SpotlightOverlayWindow.xaml.cs`

**Interfaces:**
- Produces:
  - `IBackdropTarget`: `bool NeedsBackdrop { get; }`, `bool IsBackdropMoving { get; }`, `BackdropSample? GetBackdropSample();`
  - `SpotlightOverlayWindow : Window, IBackdropTarget`:
    - `UpdatePullPreview(PullGestureDispatchState state)`
    - `ActivateAndFocus(bool triggeredOnDesktop, Rect monitorWorkDip, double dpiScale)`
    - `CancelPullPreview()`
    - `Dismiss(bool animate = true)`
    - `ApplyPresentation(GeneralConfig general, AppLanguage language)`
    - `RenderResults(SearchQueryOutput output, Func<AppIndexEntry, ImageSource?> iconResolver)`
    - `ShowCopiedFeedbackAndDismiss()`
    - Events: `QueryChanged`, `ResultExecuted`, `Dismissed`, `BackdropDemandChanged`

- [ ] **Step 1: Add `IBackdropTarget` and update `WidgetWindowBase` + `DesktopBackdropService`**
  - Have `WidgetWindowBase` implement `IBackdropTarget` (`IsBackdropMoving => IsUserDragging || IsReflowing`).
  - Update `DesktopBackdropService.RequestCaptureAsync(IReadOnlyList<IBackdropTarget> targets)` cleanly without changing any P0 region-grouping or `CaptureGate` semantics.

- [ ] **Step 2: Create `SpotlightOverlayWindow.xaml` and `SpotlightOverlayWindow.xaml.cs`**
  - Strictly apply `docs/design-system.md`:
    - Outer `CardRootBorder` (`CardRootBorderStyle`, `24px`/`8px`) + `LiquidLensSheenBrush` + `TopCausticBrush` + `12px` uniform outer margin.
    - Top `44dp` `InnerGlassPillStyle` input capsule (`12px` concentric): `<Path>` search icon + pull-state prompt / borderless `15px` `TextBox` (`TextFormattingMode="Display"`) + clear button (`×`) + active mode micro-badge (`7px`).
    - Below (`8px` gap): collapsible single continuous `InnerGlassPillStyle` result container (`MaxHeight="336"`, slim scrollbar, zero bottom tail margin), items separated by `1px` `GlassHairlineDividerStyle`, selected row `8px` radius inside `4px` padding (`AccentSoftBrush`), `28x28` icon well, `13.5px` title + `11px` muted subtitle (`CharacterEllipsis`, zero `DropShadowEffect`), `Tabular` numerals on calculator output, right-aligned micro-badge & `↵` cue.
  - Adaptive material:
    - Desktop + `CrystalLiquid`: mount `LiquidGlassLensEffect` + subscribe to `DesktopBackdropService.BackdropUpdated` + `GlowLayout` soft top-center accent glow when armed;
    - Global-over-app or `SoftBlur`/`HeavyAcrylic`: detach shader, never set `NeedsBackdrop = true`, apply `DesktopWindowHost.ApplyBackdrop` (`SoftBlur` while pulling, settled mode when active).
  - Keyboard (`Up`/`Down`/`Enter`/`Esc`), click-to-execute, hover selection, safe `Deactivated` dismissal (ignored during pull preview and during launch transition).

- [ ] **Step 3: Build solution to verify 0 warnings / 0 errors**
  Run: `dotnet build DesktopWidgets.sln -c Release -m:1`
  Expected: `0 Warning(s)`, `0 Error(s)`.

---

### Task 8: Coordinator, WidgetManager, Tray & Dark Fluent Settings Integration

**Files:**
- Create: `src/DesktopWidgets.App/Services/SpotlightCoordinator.cs`
- Modify: `src/DesktopWidgets.App/Services/WidgetManager.cs`
- Modify: `src/DesktopWidgets.App/Services/TrayController.cs`
- Modify: `src/DesktopWidgets.App/Views/SettingsWindow.xaml`
- Modify: `src/DesktopWidgets.App/Views/SettingsWindow.xaml.cs`

**Interfaces:**
- Produces:
  - `SpotlightCoordinator : IDisposable`:
    - `IBackdropTarget OverlayBackdropTarget`
    - `bool IsBackdropDemanded` + `event Action? BackdropDemandChanged`
    - `ApplyConfig(AppConfig config)`, `ApplyLanguage(AppLanguage language)`, `SetSystemPaused(bool paused)`, `OpenManually()`, `RefreshCatalogAsync()`, `int IndexedAppCount`, `string? HotkeyStatusWarning`

- [ ] **Step 1: Implement `SpotlightCoordinator.cs`**
  - Wires `MouseChordGestureHook`, `GlobalHotkeyService`, `WindowsAppCatalogProvider`, `ShellIconExtractor` (with bounded LRU-64 frozen `BitmapSource` cache), `SearchUsageStore`, and `SpotlightOverlayWindow`.
  - Lazy-loads catalog on first open; refreshes silently in background only when opened again and `> 10 min` stale.
  - When `Search.Enabled == false`, disposes/stops hook & hotkey and clears icon cache (zero resident overhead).
  - Handles `ResultExecuted`: launches app (recording `AppKey` usage only), copies calculator `CopyText` to clipboard with feedback toast, or opens validated URL.

- [ ] **Step 2: Integrate into `WidgetManager.cs`**
  - Create `SpotlightCoordinator`, include `OverlayBackdropTarget` in `DesktopBackdropService.RequestCaptureAsync(...)` only when `IsBackdropDemanded == true`, and include `IsBackdropDemanded` in `RefreshVisibility()` so desktop Spotlight temporarily wakes backdrop sampling if all widgets were occluded and restores sleep immediately on dismiss.
  - Forward `ApplyConfig`, `ApplyLanguageToAllOpenWidgets`, `OnPauseChanged`, `OnSessionSwitch`, display off, and `Dispose()`.

- [ ] **Step 3: Integrate into `TrayController.cs` and `SettingsWindow.xaml(.cs)`**
  - Tray: add "Quick Search" action item and "Pull-Down Search" check toggle, synced bilingually.
  - Settings: add "Quick Search" sidebar radio button + dark Fluent page with toggles/slider/combobox/excluded processes input/hotkey option + conflict hint + manual "Refresh App Index" button showing indexed count.

- [ ] **Step 4: Build Release & Run Full Test Suite**
  Run:
  ```powershell
  dotnet build DesktopWidgets.sln -c Release -m:1
  dotnet test tests\DesktopWidgets.Tests\DesktopWidgets.Tests.csproj -c Release --no-build
  ```
  Expected: `0 Warning(s)`, `0 Error(s)`, 100% tests PASS.

---

### Task 9: Self-Review, Docs Update & Privacy Audit (`AGENTS.md`)

**Files:**
- Modify: `PROJECT_GUIDE.md` / `README.md` (briefly document the pull-down Spotlight search capability & settings).

- [ ] **Step 1: Run full Release build & test verification**
  Run:
  ```powershell
  dotnet build DesktopWidgets.sln -c Release -m:1
  dotnet test tests\DesktopWidgets.Tests\DesktopWidgets.Tests.csproj -c Release --no-build
  ```
  Expected: 0 warnings, 0 errors, 100% tests pass.

- [ ] **Step 2: Sensitive-data audit per `AGENTS.md`**
  Inspect `git status` and `git diff` to verify zero personal emails, credentials, private URLs, local usernames/paths, or runtime config/log/cache artifacts.

- [ ] **Step 3: Real-machine Windows 11 verification checklist**
  Confirm desktop icons shown & hidden pull-down (zero blue marquee, zero context menu), normal mouse clicks/drags unaffected, global mode Acrylic over normal apps + fullscreen/blacklist suppression, multi-DPI alignment, 3 themes + bilingual live switch, and `.\scripts\Measure-WidgetPerformance.ps1` P0 non-regression.
