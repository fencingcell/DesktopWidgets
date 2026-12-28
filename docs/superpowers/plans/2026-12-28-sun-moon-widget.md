# 日月轨迹小组件（Sun & Moon Arc Widget）Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build the offline-capable, GPU-ambient-glow-tracking **Sun & Moon Arc Widget** (`WidgetId = "sunmoon"`) integrated into DesktopWidgets' Dark Smoked Liquid Glass suite, reusing `WeatherConfig` geolocation and supporting bilingual Chinese/English live switching.

**Architecture:** All astronomical math (NOAA solar equations, Meeus lunar phase, cross-midnight sunrise countdown, polar fallback, continuous color/lighting interpolation) lives in `DesktopWidgets.Core` with xUnit TDD coverage. `DesktopWidgets.App` adds a backward-compatible `c5` dynamic glow center register to `LiquidGlassLensEffect`, fixes `WidgetWindowBase` R/G ambient sync, renders a responsive vector arc & phase disc (`SunMoonArcView`) inside an expandable Liquid Glass card (`SunMoonWidget`), and wires lifecycle, shared IP geolocation, tray toggles, and Settings UI.

**Tech Stack:** .NET 10 (`net10.0` Core/Tests, `net10.0-windows10.0.22621.0` Win32/App), WPF, HLSL `ps_3_0` via `d3dcompiler_47.dll`, xUnit.

## Global Constraints

- `DesktopWidgets.Core` MUST have zero WPF, WinForms, or Win32 dependencies.
- Zero UAC / zero external NuGet packages added.
- Keep `GeneralConfig.CurrentConfigVersion = 3` so existing users' themes/layouts are never reset; initialize `AppConfig.SunMoonWidget` safely in `Normalize()`.
- Follow `PROJECT_GUIDE.md` typography rules: no `DropShadowEffect` on `<= 12px` text; use `TabularBodyTextStyle` for crisp time/metric readouts.
- `LiquidGlassLensEffect` `c5` register defaults to `(0.22, 0.50, 1.0, 1.0)` so `MediaWidget` rendering remains identical.
- Final gate: `dotnet build DesktopWidgets.sln -c Release -m:1` (0 warnings, 0 errors) and `dotnet test tests\DesktopWidgets.Tests\DesktopWidgets.Tests.csproj -c Release --no-build` (100% pass).

---

## File Map

- **Create**:
  - `src/DesktopWidgets.Core/Models/SunMoonSnapshot.cs` — immutable domain model, `SolarCyclePhase` & `MoonPhaseKind` enums.
  - `src/DesktopWidgets.Core/Services/SunMoonCalculator.cs` — NOAA solar + Meeus lunar + lighting interpolation engine.
  - `tests/DesktopWidgets.Tests/SunMoonCalculatorTests.cs` — comprehensive astronomical, cross-midnight, lighting, lunar phase, and polar edge-case tests.
  - `src/DesktopWidgets.App/Views/SunMoonArcView.xaml` & `SunMoonArcView.xaml.cs` — responsive vector dome arc, horizon, glowing solar orb, and mathematically exact `ArcSegment` moon phase disc.
  - `src/DesktopWidgets.App/Views/SunMoonWidget.xaml` & `SunMoonWidget.xaml.cs` — expandable Liquid Glass widget card with GPU + fallback dynamic ambient glow.
- **Modify**:
  - `src/DesktopWidgets.Core/Config/AppConfig.cs` — add `WidgetPlacement SunMoonWidget`.
  - `src/DesktopWidgets.Core/Localization/AppStrings.cs` — add bilingual ZhCN/EnUS strings for Sun & Moon widget, phases, tray, and settings.
  - `tests/DesktopWidgets.Tests/ConfigStoreTests.cs` — verify `SunMoonWidget` defaults and legacy JSON compatibility.
  - `src/DesktopWidgets.App/Effects/LiquidGlassLensEffect.cs` — add `c5: GlowLayout` dynamic ambient glow center/radius/strength.
  - `src/DesktopWidgets.App/Views/WidgetWindowBase.cs` — sync R/G/B + dynamic glow center/radius/strength inside `SyncShaderUniforms()`.
  - `src/DesktopWidgets.App/Services/WidgetManager.cs` — wire lifecycle, shared IP geolocation, 30s local timer, live language switch, layout reset.
  - `src/DesktopWidgets.App/Services/TrayController.cs` — add Sun & Moon toggle item to Widgets submenu.
  - `src/DesktopWidgets.App/Views/SettingsWindow.xaml` & `SettingsWindow.xaml.cs` — add Sun & Moon enable & click-through toggles and location-sharing hint.

---

### Task 1: Core Config & Bilingual Strings (`AppConfig` + `AppStrings`)

**Files:**
- Modify: `src/DesktopWidgets.Core/Config/AppConfig.cs`
- Modify: `src/DesktopWidgets.Core/Localization/AppStrings.cs`
- Test: `tests/DesktopWidgets.Tests/ConfigStoreTests.cs`
- Test: `tests/DesktopWidgets.Tests/LocalizationTests.cs`

**Interfaces:**
- Produces: `AppConfig.SunMoonWidget` (`WidgetPlacement`, default `Enabled = true`, `ClickThroughWhenLocked = false`) and all `LocalizedStrings` Sun & Moon entries (`SunMoonTitle`, phase names, 8 moon phase names, countdown & detail formats, `TraySunMoon`).

- [ ] **Step 1: Add failing test in `ConfigStoreTests.cs` for `SunMoonWidget` default and legacy JSON deserialization**
  Add assertion checking `cfg.SunMoonWidget.Enabled == true` and `cfg.SunMoonWidget.ClickThroughWhenLocked == false`, plus a test loading a v3 JSON without `"SunMoonWidget"` preserves existing theme while enabling `SunMoonWidget`.
- [ ] **Step 2: Run `dotnet test` to verify RED**
  Run: `dotnet test tests\DesktopWidgets.Tests\DesktopWidgets.Tests.csproj --filter ConfigStoreTests`
  Expected: compile error (`AppConfig` does not contain `SunMoonWidget`).
- [ ] **Step 3: Implement `AppConfig.SunMoonWidget` and `AppStrings` ZhCN/EnUS entries**
  - Add `public WidgetPlacement SunMoonWidget { get; set; } = new() { Enabled = true, ClickThroughWhenLocked = false };` to `AppConfig`.
  - In `AppConfig.Normalize()`, add `SunMoonWidget ??= new WidgetPlacement { Enabled = true, ClickThroughWhenLocked = false };` and inside the v1/v2 migration block set `SunMoonWidget.ClickThroughWhenLocked = false;`.
  - Add all Sun & Moon strings to `LocalizedStrings`, `AppStrings.ZhCN`, and `AppStrings.EnUS`, and update `SecWeatherDesc` to note that location is shared with Sun & Moon.
- [ ] **Step 4: Run `dotnet test` to verify GREEN**
  Run: `dotnet test tests\DesktopWidgets.Tests\DesktopWidgets.Tests.csproj --filter "ConfigStoreTests|LocalizationTests"`
  Expected: PASS (all properties non-empty in both locales).

---

### Task 2: Core Astronomical Model & Offline Engine (`SunMoonSnapshot` + `SunMoonCalculator`)

**Files:**
- Create: `src/DesktopWidgets.Core/Models/SunMoonSnapshot.cs`
- Create: `src/DesktopWidgets.Core/Services/SunMoonCalculator.cs`
- Create: `tests/DesktopWidgets.Tests/SunMoonCalculatorTests.cs`

**Interfaces:**
- Consumes: `RgbColor` from `DesktopWidgets.Core.Services` (`AlbumArtCropper.cs`).
- Produces:
  - `SolarCyclePhase` enum, `MoonPhaseKind` enum, `SunMoonSnapshot` record.
  - `SunMoonCalculator.Calculate(double latitude, double longitude, DateTimeOffset localTime, string cityName) -> SunMoonSnapshot`.

- [ ] **Step 1: Write failing xUnit tests in `tests/DesktopWidgets.Tests/SunMoonCalculatorTests.cs`**
  Cover:
  1. Shanghai (`31.2304, 121.4737`, `+08:00`) winter solstice (`2026-12-21 12:00+08:00`) sunrise near `06:49` (±3 min) and sunset near `16:55` (±3 min), `IsDaytime == true`, `DaylightDuration` ~10h06m.
  2. Shanghai summer solstice (`2026-06-21 12:00+08:00`) sunrise near `04:50` (±3 min) and sunset near `19:01` (±3 min).
  3. Daytime progression & sunset color shift: compare 08:30, 12:00, and 16:40 (15 min before sunset) on `2026-12-21` in Shanghai — `ArcProgress` strictly increases, solar elevation peaks at midday, and at 16:40 `OrbColor` shifts warm orange-red (`R > 220`, `B < 100`, `G < R - 70`) with `Phase` in `{GoldenHour, Sunset}`.
  4. Cross-midnight night mode:
     - `2026-12-21 22:30+08:00` (after today's sunset): `IsDaytime == false`, `PreviousSunset` is Dec 21 ~16:55, `NextSunrise` is Dec 22 ~06:49, `CountdownToNextEvent` ~8h19m, `ArcProgress` in `(0.30, 0.50)`.
     - `2026-12-22 03:30+08:00` (before today's sunrise): `IsDaytime == false`, `PreviousSunset` is Dec 21 ~16:55, `NextSunrise` is Dec 22 ~06:49, `CountdownToNextEvent` ~3h19m, `ArcProgress` in `(0.65, 0.85)` and strictly greater than 22:30.
  5. Moon phase accuracy on known astronomical dates (e.g., `2025-01-29 12:36 UTC` New Moon → `NewMoon`, illumination `< 0.03`; `2025-02-05 08:02 UTC` First Quarter → `FirstQuarter`, illumination `0.45..0.55`; `2025-02-12 13:53 UTC` Full Moon → `FullMoon`, illumination `> 0.97`; `2025-02-20 17:32 UTC` Last Quarter → `LastQuarter`, illumination `0.45..0.55`), plus southern hemisphere flag (`lat = -33.8688` → `IsSouthernHemisphere == true`).
  6. Polar day (`70.0, 25.0`, `2026-06-21 12:00+02:00`) and polar night (`70.0, 25.0`, `2026-12-21 12:00+02:00`): no exception, no `NaN`, `IsPolarDay`/`IsPolarNight` set properly, `ArcProgress` clamped `[0, 1]`.
- [ ] **Step 2: Run `dotnet test` to verify RED**
  Run: `dotnet test tests\DesktopWidgets.Tests\DesktopWidgets.Tests.csproj --filter SunMoonCalculatorTests`
  Expected: compile error (`SunMoonCalculator` not found).
- [ ] **Step 3: Implement `SunMoonSnapshot.cs` and `SunMoonCalculator.cs`**
  - Implement NOAA solar equations with 1-pass sunrise/sunset declination & EoT refinement.
  - Implement Meeus Eq. 48.4 lunar phase angle & illumination calculation.
  - Implement continuous elevation-based color & ambient glow interpolation (`ComputeLighting`).
- [ ] **Step 4: Run `dotnet test` to verify GREEN**
  Run: `dotnet test tests\DesktopWidgets.Tests\DesktopWidgets.Tests.csproj --filter SunMoonCalculatorTests`
  Expected: all tests PASS.

---

### Task 3: GPU HLSL Dynamic Glow Center & `WidgetWindowBase` Ambient Sync

**Files:**
- Modify: `src/DesktopWidgets.App/Effects/LiquidGlassLensEffect.cs`
- Modify: `src/DesktopWidgets.App/Views/WidgetWindowBase.cs`

**Interfaces:**
- Produces:
  - `LiquidGlassLensEffect.GlowLayout` (`Point4D`, register `c5`, default `(0.22, 0.50, 1.0, 1.0)`).
  - `WidgetWindowBase.SetLensAmbientGlow(RgbColor? color, double centerX = 0.22, double centerY = 0.50, double radiusScale = 1.0, double strengthScale = 1.0)`.

- [ ] **Step 1: Extend `LiquidGlassLensEffect.cs`**
  - Add `float4 GlowLayout : register(c5);` to `HlslSource`.
  - Replace hardcoded `float2(0.22, 0.5)` ambient glow center with `GlowLayout.xy`, scale radius by `max(0.35, GlowLayout.z)`, scale strength by `saturate(GlowLayout.w)`, and clamp `ambColor` safely (`<= 0.85`).
  - Register `GlowLayoutProperty` with `PixelShaderConstantCallback(5)` and default `new Point4D(0.22, 0.50, 1.0, 1.0)`.
- [ ] **Step 2: Update `WidgetWindowBase.cs`**
  - Store `_marginNormX = 0.08`, `_marginNormY = 0.12`, `_ambientGlowCenterX = 0.22`, `_ambientGlowCenterY = 0.50`, `_ambientGlowRadiusScale = 1.0`, `_ambientGlowStrengthScale = 1.0`.
  - Update `SetLensAmbientGlow` signature with backward-compatible default parameters.
  - In `UpdateLensBackdropViewbox()`, update `_marginNormX` and `_marginNormY` then call `SyncShaderUniforms()`.
  - In `SyncShaderUniforms()`, write `MarginAndGlowA` (with R, G), `GlowAndState` (with B, active flag, edit flag), AND `GlowLayout` (with centerX, centerY, radiusScale, strengthScale).
- [ ] **Step 3: Build solution to verify compilation & HLSL compatibility**
  Run: `dotnet build DesktopWidgets.sln -c Release -m:1`
  Expected: 0 warnings, 0 errors.

---

### Task 4: Vector Arc & Moon Phase Control (`SunMoonArcView`) + Card Window (`SunMoonWidget`)

**Files:**
- Create: `src/DesktopWidgets.App/Views/SunMoonArcView.xaml`
- Create: `src/DesktopWidgets.App/Views/SunMoonArcView.xaml.cs`
- Create: `src/DesktopWidgets.App/Views/SunMoonWidget.xaml`
- Create: `src/DesktopWidgets.App/Views/SunMoonWidget.xaml.cs`

**Interfaces:**
- Consumes: `SunMoonSnapshot`, `AppStrings`, `WidgetWindowBase.SetLensAmbientGlow(...)`.
- Produces:
  - `SunMoonArcView.Update(SunMoonSnapshot snapshot)` and `SunMoonArcView.OrbNormalizedPosition` (`Point` in `[0,1]x[0,1]`).
  - `SunMoonWidget` (`WidgetId = "sunmoon"`, `ApplyLanguage(AppLanguage)`, `UpdateSnapshot(SunMoonSnapshot)`).

- [ ] **Step 1: Create `SunMoonArcView.xaml` and `SunMoonArcView.xaml.cs`**
  - Responsive `Canvas` that re-renders whenever `SizeChanged` fires or `Update(SunMoonSnapshot)` is called.
  - Geometry:
    - Horizontal margin `16px`, horizon at `y = height - 12`, apex at `y = 14`.
    - Half-sine trajectory `y(t) = horizonY - (horizonY - apexY) * sin(pi * t)` sampled at 48 smooth polyline points.
    - Subtle fading horizon line (`LinearGradientBrush` transparent → `#34FFFFFF` → transparent) + small endpoint nodes (`3.5px` dots at left/right horizon anchor).
    - Full unelapsed arc (`1.0px`, `#28FFFFFF`) + elapsed arc up to `t = ArcProgress` (`1.7px`, `LinearGradientBrush` from soft warm/silver start to current `OrbColor`).
    - Daytime sun: `28px` radial glow halo (`#88 -> #24 -> #00` of `OrbColor`) + `9.5px` luminous core (`RadialGradientBrush` white-gold center → `OrbColor`).
    - Nighttime moon: `26px` cool radial halo + `14px` dark disc (`#38162033` with `#40C8DCF5` stroke) + exact `PathGeometry` (`ArcSegment` outer limb + terminator) lit in `#EEF5FF`, mirrored when `IsSouthernHemisphere == true`.
  - Expose `(double NormX, double NormY)` of the orb center in view-relative coordinates.
- [ ] **Step 2: Create `SunMoonWidget.xaml` and `SunMoonWidget.xaml.cs`**
  - Inherit `WidgetWindowBase("sunmoon")`, `HasClickAction => true`.
  - Structure matching `PROJECT_GUIDE.md` Liquid Glass skeleton (`CardRootBorder`, `AmbientGlowOverlay`, `LiquidLensSheenBrush`, `TopCausticBrush`, `Margin="14,12"`):
    - Top header: left phase/moon title (`WidgetTitleStyle` tinted delicately with `PrimaryTextBrush`), right city name + expand chevron (`▾` / `▴`).
    - Center: `<local:SunMoonArcView x:Name="ArcView" Height="70" Margin="0,4,0,6" />`.
    - Primary recessed pill (`InnerGlassPillStyle`, `Padding="10,7"`): 3-column grid (`LeftTimeText` | `CountdownText` | `RightTimeText`) using `TabularBodyTextStyle`.
    - Expandable detail pill (`x:Name="DetailsPanel"`, `Visibility="Collapsed"`, `Margin="0,8,0,0"`, `InnerGlassPillStyle`, `Padding="10,8"`):
      - Row 1: 3-column concise metrics (`DaylightLabel/Value` | `MiddleMetricLabel/Value` [Elevation or MoonAge] | `RightMetricLabel/Value` [GoldenHour or SolarNoon]).
      - Row 2: subtle separator + Moon summary line (`MoonPhaseName · Illumination% · LunarAge`).
  - `OnCardClicked()` toggles `_isExpanded`, flips chevron, shows/hides `DetailsPanel`, updates layout so `WidgetWindowBase.SizeChanged` triggers `VerticalCollisionResolver` automatically, and re-syncs ambient glow UV coordinates!
  - `SyncAmbientGlow()` maps `ArcView`'s orb position into overall card UV `(uvX, uvY)` and updates both `SetLensAmbientGlow(...)` and WPF `AmbientGlowOverlay` (`RadialGradientBrush` centered at `(uvX, uvY)`).

---

### Task 5: Wire Lifecycle, Shared Geolocation, Tray & Settings UI

**Files:**
- Modify: `src/DesktopWidgets.App/Services/WidgetManager.cs`
- Modify: `src/DesktopWidgets.App/Services/TrayController.cs`
- Modify: `src/DesktopWidgets.App/Views/SettingsWindow.xaml`
- Modify: `src/DesktopWidgets.App/Views/SettingsWindow.xaml.cs`

**Interfaces:**
- Consumes: `SunMoonWidget`, `SunMoonCalculator`, `AppConfig.SunMoonWidget`, `AppStrings` Sun & Moon entries.
- Produces: full runtime integration across startup, tray menu, Settings window, live language switching, layout reset, and 30-second paused-aware refresh.

- [ ] **Step 1: Integrate into `WidgetManager.cs`**
  - Add `_sunMoonWidget` field, `_sunMoonTimer` (`Interval = TimeSpan.FromSeconds(30)`), and `_isDetectingLocation` guard.
  - Extract `EnsureAutoLocationUpdatedAsync()` called by both `RefreshWeatherAsync()` and `RefreshSunMoonAsync()` (throttled so IP lookup doesn't double-fire on startup) so Sun & Moon works even when Weather card is disabled.
  - Implement `RefreshSunMoonDisplay()` calling `SunMoonCalculator.Calculate(_config.Weather.Latitude, _config.Weather.Longitude, DateTimeOffset.Now, _config.Weather.CityName)` and pushing to `_sunMoonWidget`.
  - Wire all 6 standard hooks: `ReconcileAllWidgets`, `GetAllOpenWidgets`, `GetPlacementForWidget("sunmoon")`, `ResetRightStackLayout`, `EstimateDefaultHeight("sunmoon" => 148)`, `ToggleBuiltInWidget("sunmoon")`, `ApplyLanguageToAllOpenWidgets`, `RefreshAllDataAsync`, `Start`, `Dispose`.
- [ ] **Step 2: Integrate into `TrayController.cs`**
  - Add `_sunMoonItem = CreateToggleItem("Sun & Moon", "sunmoon")` to `_widgetsMenu.DropDownItems`.
  - Sync text (`s.TraySunMoon`) and `Checked` (`config.SunMoonWidget.Enabled`) inside `SyncState`.
- [ ] **Step 3: Integrate into `SettingsWindow.xaml` and `SettingsWindow.xaml.cs`**
  - Add Sun & Moon row in Page 4 (`LayoutPage`) with icon, `RowSunMoonNameText`, `SunMoonEnabledCheck`, and `SunMoonClickThroughCheck`.
  - Bind in `BindDraftToUi()`, localize in `ApplyLanguageToUi()`, and persist in `OnSaveClick()`.
- [ ] **Step 4: Full Release build + full xUnit suite verification**
  Run:
  ```powershell
  dotnet build DesktopWidgets.sln -c Release -m:1
  dotnet test tests\DesktopWidgets.Tests\DesktopWidgets.Tests.csproj -c Release --no-build
  ```
  Expected: Build succeeded with 0 Warning(s), 0 Error(s); 100% tests passed.

---

## Self-Review Against Spec

- **Spec coverage**: Offline NOAA solar + Meeus lunar (Task 2), cross-midnight night switch & sunrise countdown (Task 2 & 4), sun golden-to-orange-red color curve (Task 2 & 4), GPU shader dynamic glow center `c5` + `WidgetWindowBase` R/G fix (Task 3), compact + click-expandable card with vertical collision push-away (Task 4), shared `WeatherConfig` location + independent auto-IP detection + 30s timer + tray/settings/i18n (Task 1 & 5).
- **Zero placeholders**: All types, signatures, geometry formulas, and test assertions are concrete.
- **Type consistency**: `SunMoonSnapshot`, `SolarCyclePhase`, `MoonPhaseKind`, `SunMoonCalculator.Calculate`, `SetLensAmbientGlow`, `AppConfig.SunMoonWidget`, and `WidgetId = "sunmoon"` match across every task.
