# 音频控制中心小组件（Audio Control Center Widget）Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build the zero-dependency native Windows Core Audio **Audio Control Center Widget** (`WidgetId = "audio"`) featuring real-time output device switching, wheel & click-mute master volume, clickable microphone mute indicator, and an expandable grouped per-app volume mixer.

**Architecture:** All pure logic (device form-factor classification, short-name cleanup, multi-session app aggregation & sorting, wheel volume stepping, config & localization) lives in `DesktopWidgets.Core` with xUnit TDD coverage. `DesktopWidgets.Win32` implements event-driven native COM interop (`IMMDeviceEnumerator`, `IAudioEndpointVolume`, `IMMNotificationClient`, `IAudioSessionManager2`, `ISimpleAudioVolume`, `IPolicyConfig`). `DesktopWidgets.App` adds a reusable `LiquidVolumeSlider`, extends `WidgetWindowBase` interactive drag exclusion, renders `AudioWidget` with mutually exclusive drawers, and integrates lifecycle, tray, and Settings UI.

**Tech Stack:** .NET 10, WPF, Windows Core Audio COM (`mmdeviceapi`, `endpointvolume`, `audiopolicy`, `IPolicyConfig`), xUnit.

## Global Constraints

- Zero external NuGet dependencies added; zero UAC elevation.
- `DesktopWidgets.Core` MUST have zero WPF/WinForms/Win32 dependencies.
- Keep `GeneralConfig.CurrentConfigVersion = 3`; initialize `AppConfig.AudioWidget` in `Normalize()` without overwriting existing user themes/positions.
- All `PROPVARIANT` and COM objects strictly cleaned up in `try/finally`; every COM call wrapped locally so missing devices or hot-unplug never crashes the app.
- Final gate: `dotnet build DesktopWidgets.sln -c Release -m:1` (0 warnings, 0 errors), `dotnet test ... -c Release --no-build` (100% pass), and live Win11 COM startup verification.

---

### Task 1: Core Config, Bilingual Strings, Models & Pure Audio Services (TDD)

**Files:**
- Create: `src/DesktopWidgets.Core/Models/AudioSnapshot.cs`
- Create: `src/DesktopWidgets.Core/Services/AudioDeviceClassifier.cs`
- Create: `src/DesktopWidgets.Core/Services/AudioSessionAggregator.cs`
- Create: `src/DesktopWidgets.Core/Services/AudioVolumeMath.cs`
- Modify: `src/DesktopWidgets.Core/Providers/IProviders.cs`
- Modify: `src/DesktopWidgets.Core/Config/AppConfig.cs`
- Modify: `src/DesktopWidgets.Core/Localization/AppStrings.cs`
- Create: `tests/DesktopWidgets.Tests/AudioControlCoreTests.cs`
- Modify: `tests/DesktopWidgets.Tests/ConfigStoreTests.cs`

- [ ] **Step 1: Write failing unit tests in `AudioControlCoreTests.cs` & `ConfigStoreTests.cs`**
  Cover device classification (Bluetooth headset, HDMI/DP monitor, speakers, headphones), short-name cleanup, multi-session grouping (Chrome multi-tab -> single row, system sounds last, active apps first, `@%SystemRoot%` fallback), wheel step & unmute on scroll-up, and `AppConfig.AudioWidget` defaults.
- [ ] **Step 2: Run tests to verify RED**
- [ ] **Step 3: Implement `AudioSnapshot.cs`, `AudioDeviceClassifier.cs`, `AudioSessionAggregator.cs`, `AudioVolumeMath.cs`, `IAudioControlProvider`, `AppConfig.AudioWidget`, and `AppStrings` entries**
- [ ] **Step 4: Run tests to verify GREEN**

---

### Task 2: Win32 Core Audio COM Interop & Event-Driven Provider

**Files:**
- Create: `src/DesktopWidgets.Win32/Interop/CoreAudioInterop.cs`
- Create: `src/DesktopWidgets.Win32/Providers/Win32CoreAudioProvider.cs`

- [ ] **Step 1: Implement `CoreAudioInterop.cs`**
  Define exact COM interfaces (`IMMDeviceEnumerator`, `IMMDeviceCollection`, `IMMDevice`, `IPropertyStore`, `PROPVARIANT` + `PropVariantClear`, `IMMNotificationClient`, `IAudioEndpointVolume`, `IAudioEndpointVolumeCallback`, `IAudioSessionManager2`, `IAudioSessionEnumerator`, `IAudioSessionControl`, `IAudioSessionControl2`, `ISimpleAudioVolume`, `IPolicyConfig`) and PKEY constants (`PKEY_Device_FriendlyName`, `PKEY_Device_DeviceDesc`, `PKEY_AudioEndpoint_FormFactor`).
- [ ] **Step 2: Implement `Win32CoreAudioProvider.cs`**
  - Register `IMMNotificationClient` + output/mic `IAudioEndpointVolumeCallback` with 35ms debounced snapshot rebuild on background worker.
  - Implement `SwitchOutputDevice` using `IPolicyConfig.SetDefaultEndpoint` for `Console`, `Multimedia`, and `Communications` roles.
  - Implement `RefreshSessions`, `SetAppGroupVolume`, `ToggleAppGroupMute`, `SetMasterVolume`, `ToggleMasterMute`, `ToggleMicrophoneMute`.
  - Safe process executable path / friendly description lookup without throwing on protected system processes.

---

### Task 3: Interactive Drag Guard, Reusable `LiquidVolumeSlider` & `AudioWidget`

**Files:**
- Modify: `src/DesktopWidgets.App/Views/WidgetWindowBase.cs`
- Create: `src/DesktopWidgets.App/Views/LiquidVolumeSlider.xaml`
- Create: `src/DesktopWidgets.App/Views/LiquidVolumeSlider.xaml.cs`
- Create: `src/DesktopWidgets.App/Views/AudioWidget.xaml`
- Create: `src/DesktopWidgets.App/Views/AudioWidget.xaml.cs`

- [ ] **Step 1: Extend `WidgetWindowBase.cs` interactive element detection**
  Add `IsInteractiveControlProperty` attached property and check `ButtonBase`, `Slider`, `Thumb`, `ScrollBar`, and `IsInteractiveControl` in `OnCardMouseLeftButtonDown` & `OnCardMouseDoubleClick`.
- [ ] **Step 2: Create `LiquidVolumeSlider.xaml(.cs)`**
  Reusable liquid-glass volume track with smooth pill fill, muted visual state, hover/drag thumb, click-to-seek, drag scrubbing (`CaptureMouse`), and `ValueChangedByUser` / `WheelStepped` events.
- [ ] **Step 3: Create `AudioWidget.xaml(.cs)`**
  - Compact top header: clickable device pill (dynamic vector icon + cleaned short name + chevron) + clickable mic status button (normal silver / muted coral-red slash / unavailable dim) + mixer toggle button.
  - Master volume pill (`InnerGlassPillStyle`): clickable speaker mute button (dynamic 0/low/high/muted vector icon) + `LiquidVolumeSlider` + Tabular percentage readout; wheel anywhere on master pill adjusts system volume.
  - Mutually exclusive drawers: Output Devices list + Per-App Volume Mixer list (cached exe icons with `DestroyIcon` cleanup + vector fallback, per-row mute button, mini `LiquidVolumeSlider`, per-row wheel control, `MaxHeight="210"` scroll viewer).

---

### Task 4: Wire Lifecycle, Tray, Settings & Full Verification

**Files:**
- Modify: `src/DesktopWidgets.App/Services/WidgetManager.cs`
- Modify: `src/DesktopWidgets.App/Services/TrayController.cs`
- Modify: `src/DesktopWidgets.App/Views/SettingsWindow.xaml`
- Modify: `src/DesktopWidgets.App/Views/SettingsWindow.xaml.cs`

- [ ] **Step 1: Wire `Win32CoreAudioProvider` & `AudioWidget` into `WidgetManager.cs`**
  - Add lifecycle hooks (`ReconcileAllWidgets`, `GetAllOpenWidgets` positioned right after `MediaWidget` and before `BatteryWidget`, `GetPlacementForWidget("audio")`, `ResetRightStackLayout`, `EstimateDefaultHeight("audio" => 112)`, `ToggleBuiltInWidget("audio")`, `ApplyLanguageToAllOpenWidgets`, `Dispose`).
  - Subscribe `_audioProvider.StateChanged` -> dispatch to `_audioWidget.UpdateSnapshot(...)`.
  - Add lightweight 1.5s `_audioSessionTimer` that ONLY runs `RefreshSessions()` while `_audioWidget.IsMixerExpanded` is true and `!_scheduler.IsPaused`.
- [ ] **Step 2: Wire `TrayController.cs` and `SettingsWindow.xaml(.cs)`**
  - Add Audio Control Center toggle item in Tray Widgets submenu and Page 4 (`LayoutPage`) with enable & click-through switches.
- [ ] **Step 3: Stop running instance, run full Release build (0 warnings 0 errors), full xUnit test suite, and live launch verification**
