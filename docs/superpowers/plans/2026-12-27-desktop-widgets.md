# DesktopWidgets Implementation Plan

> **For agentic workers:** Execute task-by-task following TDD for all Core logic and protocol parsers, committing clean incremental milestones. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build a lightweight, zero-UAC Windows 11 (.NET 10 + WPF) desktop widget host that cleanly overlays Wallpaper Engine with unified-width (`CardWidth = 280px`) glassmorphism cards for System Monitoring, SMTC Media Controls, Multi-Protocol Wireless Battery Monitoring, Weather, and Custom JSON APIs.

**Architecture:** Single-process 4-project solution (`DesktopWidgets.Core` pure `net10.0`, `DesktopWidgets.Win32` native Win32/WinRT `net10.0-windows10.0.22621.0`, `DesktopWidgets.App` WPF + WinForms Tray host, and `DesktopWidgets.Tests` xUnit). Desktop widgets use `WindowChrome(GlassFrameThickness=-1)` + `DWMWA_WINDOW_CORNER_PREFERENCE=DWMWCP_ROUND` + `SetWindowCompositionAttribute(ACCENT_ENABLE_ACRYLICBLURBEHIND)` so acrylic stays translucent even when unfocused, `WM_WINDOWPOSCHANGING -> HWND_BOTTOM` to remain permanently beneath app windows, and `SetWinEventHook` (`DesktopPinGuard`) to survive `Win + D` on Win11 24H2/25H2 (including when desktop icons are hidden).

**Tech Stack:** .NET 10 SDK (`net10.0` / `net10.0-windows10.0.22621.0`), WPF, WinForms (`NotifyIcon` / `Screen`), Win32 P/Invoke (`user32`, `dwmapi`, `cfgmgr32`, `setupapi`, `hid`, `pdh`, `nvml`, `xinput1_4`, `shell32`), WinRT (`GlobalSystemMediaTransportControls`, `BluetoothLEDevice`, `Windows.Gaming.Input.Gamepad`), xUnit 2.9.2.

## Global Constraints

- Zero administrator privileges / zero UAC prompts at runtime and startup (`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`).
- Compatible with Windows 11 24H2 / 25H2 Raised Desktop and hidden desktop icons (`SHELLDLL_DefView` hidden).
- Unified card width `CardWidth` (default `280px`, configurable `240–360px`), default right-edge vertical stack with `12px` spacing and magnetic snap alignment during edit drag.
- Fullscreen game auto-pause (`SHQueryUserNotificationState` + foreground bounds check) to prevent FPS impact.
- Zero pop-up error dialogs on provider/network failure; degrade silently with rolling file logs at `%AppData%\DesktopWidgets\logs\app.log`.
- Portable config (`./config.json` if present) or `%AppData%\DesktopWidgets\config.json`, auto-backup corrupt JSON to `.bak`.

---

### Task 1: Scaffold .NET 10 Solution & Projects

**Files:**
- Create: `DesktopWidgets.sln`
- Create: `src/DesktopWidgets.Core/DesktopWidgets.Core.csproj`
- Create: `src/DesktopWidgets.Win32/DesktopWidgets.Win32.csproj`
- Create: `src/DesktopWidgets.App/DesktopWidgets.App.csproj`
- Create: `tests/DesktopWidgets.Tests/DesktopWidgets.Tests.csproj`

- [ ] **Step 1:** Create solution and all 4 project files with exact TFMs (`net10.0` for Core/Tests; `net10.0-windows10.0.22621.0` for Win32/App) and project references.
- [ ] **Step 2:** Restore packages (`dotnet restore`) and verify clean baseline compilation (`dotnet build --no-restore`).
- [ ] **Step 3:** Commit scaffold.

---

### Task 2: Core Config, Logger, Bounds Clamping & Magnetic Snap Alignment (TDD)

**Files:**
- Create: `src/DesktopWidgets.Core/Config/AppConfig.cs`
- Create: `src/DesktopWidgets.Core/Config/ConfigStore.cs`
- Create: `src/DesktopWidgets.Core/Layout/LayoutGeometry.cs`
- Create: `src/DesktopWidgets.Core/Layout/WindowBoundsClamper.cs`
- Create: `src/DesktopWidgets.Core/Layout/SnapAlignmentCalculator.cs`
- Create: `src/DesktopWidgets.Core/Logging/AppLogger.cs`
- Test: `tests/DesktopWidgets.Tests/ConfigStoreTests.cs`
- Test: `tests/DesktopWidgets.Tests/LayoutMathTests.cs`

**Interfaces:**
- Produces: `AppConfig`, `WidgetPlacement`, `CustomApiWidgetConfig`, `ConfigStore`, `ScreenRect`, `WindowBoundsClamper.Clamp(...)`, `SnapAlignmentCalculator.Snap(...)`, `SnapAlignmentCalculator.BuildDefaultRightStack(...)`, `AppLogger`.

- [ ] **Step 1:** Write failing xUnit tests for `ConfigStore` (load default, save/reload roundtrip, corrupt JSON -> `.bak` recovery, `CardWidth` range clamping `240–360`) and `LayoutMathTests` (off-screen multi-monitor clamping, magnetic left/right edge snap, `12px` vertical gap snap, default vertical stack computation).
- [ ] **Step 2:** Run `dotnet test --no-restore` and confirm failure.
- [ ] **Step 3:** Implement Core config, layout math, and rolling logger.
- [ ] **Step 4:** Run `dotnet test --no-restore` and verify all tests pass.
- [ ] **Step 5:** Commit.

---

### Task 3: Core Metrics Math, Battery Aggregation, HID Protocol Parsers & Adaptive Scheduler (TDD)

**Files:**
- Create: `src/DesktopWidgets.Core/Models/SystemMetricsSnapshot.cs`
- Create: `src/DesktopWidgets.Core/Models/MediaSessionSnapshot.cs`
- Create: `src/DesktopWidgets.Core/Models/WirelessDeviceBattery.cs`
- Create: `src/DesktopWidgets.Core/Providers/IProviders.cs`
- Create: `src/DesktopWidgets.Core/Services/CpuUsageCalculator.cs`
- Create: `src/DesktopWidgets.Core/Services/NetworkSpeedCalculator.cs`
- Create: `src/DesktopWidgets.Core/Services/BatteryAggregator.cs`
- Create: `src/DesktopWidgets.Core/Services/HidBatteryParsers.cs`
- Create: `src/DesktopWidgets.Core/Services/AdaptivePollingScheduler.cs`
- Test: `tests/DesktopWidgets.Tests/SystemMetricsMathTests.cs`
- Test: `tests/DesktopWidgets.Tests/BatteryAggregatorTests.cs`
- Test: `tests/DesktopWidgets.Tests/HidBatteryParsersTests.cs`
- Test: `tests/DesktopWidgets.Tests/AdaptivePollingSchedulerTests.cs`

**Interfaces:**
- Produces: `ISystemMetricsProvider`, `IMediaProvider`, `IBatteryProvider`, `IWeatherProvider`, `ICustomApiClient`, `CpuUsageCalculator`, `NetworkSpeedCalculator`, `BatteryAggregator`, `HidBatteryParsers` (`ParseHidppUnifiedBattery`, `ParseHidppBatteryStatus`, `ParseHidppBatteryVoltage`, `ParseDualSenseBatteryReport`, `ParseDualShock4BatteryReport`), `AdaptivePollingScheduler`.

- [ ] **Step 1:** Write failing unit tests covering CPU tick diff + zero-delta safety, network EMA + unit formatting (`B/s`, `KB/s`, `MB/s`), multi-provider battery dedup priority (`LogitechHidpp > Gamepad > BluetoothPnp > BleGatt > GenericHid`), alias/hide filtering, HID++ 2.0 & DualSense/DS4 frame parsing, and fullscreen pause/resume transitions.
- [ ] **Step 2:** Run `dotnet test --no-restore` and confirm failure.
- [ ] **Step 3:** Implement all Core models, interfaces, calculators, parsers, and scheduler.
- [ ] **Step 4:** Run `dotnet test --no-restore` and verify all tests pass.
- [ ] **Step 5:** Commit.

---

### Task 4: Core Weather (Open-Meteo) & Custom API Client + JSON Path Extractor (TDD)

**Files:**
- Create: `src/DesktopWidgets.Core/Models/WeatherSnapshot.cs`
- Create: `src/DesktopWidgets.Core/Models/CustomApiSnapshot.cs`
- Create: `src/DesktopWidgets.Core/Services/WmoWeatherCodeMapper.cs`
- Create: `src/DesktopWidgets.Core/Services/JsonPathExtractor.cs`
- Create: `src/DesktopWidgets.Core/Services/OpenMeteoWeatherProvider.cs`
- Create: `src/DesktopWidgets.Core/Services/CustomApiClient.cs`
- Test: `tests/DesktopWidgets.Tests/JsonPathExtractorTests.cs`
- Test: `tests/DesktopWidgets.Tests/WmoWeatherCodeMapperTests.cs`
- Test: `tests/DesktopWidgets.Tests/CustomApiClientTests.cs`

**Interfaces:**
- Produces: `JsonPathExtractor.Extract(JsonElement root, string path)`, `WmoWeatherCodeMapper.Map(int code)`, `OpenMeteoWeatherProvider` (city search + forecast + stale cache), `CustomApiClient` (5s timeout + stale cache + exponential backoff).

- [ ] **Step 1:** Write failing unit tests for `JsonPathExtractor` (dot chains, `[index]`, root array, missing paths, numbers/booleans/nulls), `WmoWeatherCodeMapper`, and `CustomApiClient` (mock `HttpMessageHandler` verifying success, field extraction, timeout/error stale cache fallback, and backoff).
- [ ] **Step 2:** Run `dotnet test --no-restore` and confirm failure.
- [ ] **Step 3:** Implement Weather & Custom API services.
- [ ] **Step 4:** Run `dotnet test --no-restore` and verify all tests pass.
- [ ] **Step 5:** Commit.

---

### Task 5: Win32 Desktop Pinning, Win+D Guard, Acrylic Backdrop, Fullscreen Detector & Startup Manager

**Files:**
- Create: `src/DesktopWidgets.Win32/Interop/NativeMethods.cs`
- Create: `src/DesktopWidgets.Win32/Windowing/DesktopWindowHost.cs`
- Create: `src/DesktopWidgets.Win32/Windowing/DesktopPinGuard.cs`
- Create: `src/DesktopWidgets.Win32/System/FullscreenDetector.cs`
- Create: `src/DesktopWidgets.Win32/System/StartupRegistryManager.cs`

**Interfaces:**
- Produces: `DesktopWindowHost` (attaches to `IntPtr hwnd`: `WS_EX_TOOLWINDOW`, `WM_WINDOWPOSCHANGING` -> `HWND_BOTTOM`, `SetClickThrough(bool)`, `ApplyBackdrop(bool blur, uint abgrTint, bool roundedCorners)`, `SetDragging(bool)`), `DesktopPinGuard` (`Register(IntPtr)`, `Unregister(IntPtr)` using `SetWinEventHook`), `FullscreenDetector.IsFullscreenActive(ScreenRect widgetMonitor)`, `StartupRegistryManager.IsEnabled` / `SetEnabled(bool, string exePath)`.

- [ ] **Step 1:** Implement `NativeMethods.cs` and `DesktopWindowHost.cs` with DWM rounded corners, border color, Acrylic policy (`ACCENT_ENABLE_ACRYLICBLURBEHIND` + drag-time stutter mitigation), tool-window flags, click-through toggle, and bottom-pin `WndProc` hook.
- [ ] **Step 2:** Implement `DesktopPinGuard.cs` (`EVENT_SYSTEM_FOREGROUND` + `EVENT_SYSTEM_MINIMIZESTART` recovery compatible with Win11 25H2 & hidden desktop icons), `FullscreenDetector.cs`, and `StartupRegistryManager.cs`.
- [ ] **Step 3:** Build `DesktopWidgets.Win32` (`dotnet build --no-restore`) and verify zero warnings/errors.
- [ ] **Step 4:** Commit.

---

### Task 6: Win32 Hardware, SMTC Media & Multi-Protocol Wireless Battery Providers

**Files:**
- Create: `src/DesktopWidgets.Win32/Providers/NvmlInterop.cs`
- Create: `src/DesktopWidgets.Win32/Providers/PdhGpuMonitor.cs`
- Create: `src/DesktopWidgets.Win32/Providers/Win32SystemMetricsProvider.cs`
- Create: `src/DesktopWidgets.Win32/Providers/SmtcMediaProvider.cs`
- Create: `src/DesktopWidgets.Win32/Providers/HidDeviceEnumerator.cs`
- Create: `src/DesktopWidgets.Win32/Providers/BluetoothPnpBatteryProvider.cs`
- Create: `src/DesktopWidgets.Win32/Providers/BleGattBatteryProvider.cs`
- Create: `src/DesktopWidgets.Win32/Providers/GamepadBatteryProvider.cs`
- Create: `src/DesktopWidgets.Win32/Providers/LogitechHidppBatteryProvider.cs`
- Create: `src/DesktopWidgets.Win32/Providers/GenericHidBatteryProvider.cs`
- Create: `src/DesktopWidgets.Win32/Providers/DeviceChangeWatcher.cs`

**Interfaces:**
- Produces: Concrete `ISystemMetricsProvider`, `IMediaProvider`, all 5 `IBatteryProvider` implementations, plus `HidDeviceEnumerator.EnumerateDiagnostics()` for the Settings diagnostics table.

- [ ] **Step 1:** Implement `NvmlInterop`, `PdhGpuMonitor`, and `Win32SystemMetricsProvider`.
- [ ] **Step 2:** Implement `SmtcMediaProvider` with WinRT SMTC events and transport command helpers.
- [ ] **Step 3:** Implement `HidDeviceEnumerator`, `BluetoothPnpBatteryProvider`, `BleGattBatteryProvider`, `GamepadBatteryProvider`, `LogitechHidppBatteryProvider`, `GenericHidBatteryProvider`, and `DeviceChangeWatcher`.
- [ ] **Step 4:** Build `DesktopWidgets.Win32` (`dotnet build --no-restore`) and verify zero errors.
- [ ] **Step 5:** Commit.

---

### Task 7: WPF Glass Theme, Base Card Window, 5 Widget Cards & Tray Host

**Files:**
- Create: `src/DesktopWidgets.App/Themes/GlassTheme.xaml`
- Create: `src/DesktopWidgets.App/Views/WidgetWindowBase.cs`
- Create: `src/DesktopWidgets.App/Views/SystemMonitorWidget.xaml` & `.xaml.cs`
- Create: `src/DesktopWidgets.App/Views/MediaWidget.xaml` & `.xaml.cs`
- Create: `src/DesktopWidgets.App/Views/BatteryWidget.xaml` & `.xaml.cs`
- Create: `src/DesktopWidgets.App/Views/WeatherWidget.xaml` & `.xaml.cs`
- Create: `src/DesktopWidgets.App/Views/CustomApiWidget.xaml` & `.xaml.cs`
- Create: `src/DesktopWidgets.App/Services/WidgetManager.cs`
- Create: `src/DesktopWidgets.App/Services/TrayController.cs`
- Create: `src/DesktopWidgets.App/App.xaml` & `App.xaml.cs`

- [ ] **Step 1:** Create `GlassTheme.xaml` (DarkFrost/LightFrost palettes, tabular numerals, thin animated progress bars, ghost icon buttons) and `WidgetWindowBase.cs` (WindowChrome + `DesktopWindowHost` + `DesktopPinGuard` + Edit Mode drag with live `SnapAlignmentCalculator` + `CardWidth` synchronization).
- [ ] **Step 2:** Implement all 5 widget windows with unified `CardWidth` (default `280px`), clean compact layouts, offline/stale dots, low-battery highlights, and idle fade-out option for Media.
- [ ] **Step 3:** Implement `WidgetManager`, `TrayController`, and `App.xaml(.cs)` with single-instance mutex and exception logging.
- [ ] **Step 4:** Build `DesktopWidgets.App` (`dotnet build --no-restore`) and verify zero errors.
- [ ] **Step 5:** Commit.

---

### Task 8: Settings Window (4 Tabs + Live API Tester + Wireless Diagnostics)

**Files:**
- Create: `src/DesktopWidgets.App/Views/SettingsWindow.xaml` & `.xaml.cs`
- Modify: `src/DesktopWidgets.App/Services/WidgetManager.cs` (hook Settings dialog & live apply)

- [ ] **Step 1:** Build `SettingsWindow` with 4 clean tabs:
  - 外观与通用（Theme, Accent hex, Opacity 0–90%, Acrylic Blur toggle, unified `CardWidth` 240–360 slider, Fullscreen auto-pause, Launch at startup）
  - 天气与自定义 API（City search via Open-Meteo geocoding, Custom API CRUD + field mappings + "测试解析" live preview）
  - 无线设备诊断（Live scan showing Provider, Device Name, Battery %, VID/PID, custom Alias & Hide checkbox）
  - 卡片与布局（Per-card enable/disable, Click-through when locked, Media hide-when-idle, Reset vertical stack）
- [ ] **Step 2:** Wire Settings Apply/Save -> `ConfigStore.Save` -> live `WidgetManager.ApplyConfig()` update without restart.
- [ ] **Step 3:** Build full solution (`dotnet build --no-restore`) and run all tests (`dotnet test --no-restore`).
- [ ] **Step 4:** Commit.

---

### Task 9: Full Automated Verification, Live Win11 25H2 Run & Release Build

- [ ] **Step 1:** Run `dotnet test -c Release --no-restore` and verify 100% pass.
- [ ] **Step 2:** Run `dotnet build -c Release --no-restore` and verify zero errors.
- [ ] **Step 3:** Smoke-test live Win32 providers & launch the built app on Win11 25H2 to verify startup, logs, real CPU/GPU/RAM/Net/Battery/SMTC/Weather readings, and low idle RAM/CPU footprint.
- [ ] **Step 4:** Final git status check and clean summary for the user.
