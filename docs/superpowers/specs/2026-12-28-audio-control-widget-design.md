# 音频控制中心小组件（Audio Control Center Widget）设计规格文档

**日期**：2026-12-28  
**目标项目**：DesktopWidgets（.NET 10 + WPF，Windows 11 Dark Smoked Liquid Glass）  
**定位**：内置原生液态玻璃小组件（WidgetId: `"audio"`），与「音乐媒体控制」「无线设备电量」组成完整桌面音频体验，纯原生 Windows Core Audio COM 零外部依赖实现。

---

## 1. 设计目标与核心功能

- **实时展示当前输出设备与系统音量**：毫秒级事件驱动同步 Windows 主音量、静音状态与默认播放设备（按键盘音量键或系统托盘修改即时反映，空闲 0% CPU）。
- **一键快速切换输出设备**：支持在蓝牙耳机、头戴耳麦、桌面音箱、显示器扬声器（HDMI/DisplayPort）等活跃设备间免 UAC 瞬时切换（同步切换多媒体与通信默认角色）。
- **直觉化桌面操控**：鼠标滚轮直接微调音量（`±2%`，静音态向上滚自动恢复声音）；单击喇叭图标快速静音/恢复；点击或拖动定制液态玻璃滑条直达目标音量。
- **麦克风静音状态显示与一键切换**：顶部麦克风状态按钮实时反映系统默认麦克风是否静音（静音态珊瑚红高亮斜杠），单击即可切换静音。
- **互斥展开式分应用独立音量混音**：点击混音按钮平滑展开正在发声与活跃应用列表，将 Chrome/Edge 等多标签会话智能聚合成单一滑条，每行支持独立拖动、滚轮调节与单独静音；展开与收起自动触发 `VerticalCollisionResolver` 推开与回拢下方卡片。

---

## 2. 视觉布局与交互设计

### 2.1 默认紧凑态（约 `108px` 高，宽度跟随全局 `CardWidth` 默认 `280px`）

```text
╭────────────────────────────────────────╮  ← 20px 超圆角 GPU 液态玻璃
│ [🎧 WH-1000XM5 ▾]        [🎤]  [🎚]    │  ← 顶部栏：当前设备切换胶囊 + 麦克风状态/静音钮 + 混音器钮
│                                        │
│ ╭────────────────────────────────────╮ │  ← 深烟熏主音量凹槽（整槽支持滚轮调节）
│ │ [🔊] ━━━━━━━━━━●───────────  68%  │ │  ← 单击喇叭静音 | 点击/拖动液态滑条 | Tabular 百分比
│ ╰────────────────────────────────────╯ │
╰────────────────────────────────────────╯
```

### 2.2 互斥展开双抽屉（一次仅展开一个，避免卡片过高）

- **抽屉 A：输出设备切换列表（点击左侧设备胶囊）**
  - 仅列出当前已连接可用（`DEVICE_STATE_ACTIVE`）的播放端点；
  - 每行显示形态矢量图标（蓝牙/耳机/耳麦/显示器/音箱）+ 清洗后的设备短名 + 类型标签，完整 Windows 设备名显示在 `ToolTip`；
  - 当前默认设备以浅青微光胶囊与激活圆点高亮，单击任意其他行立即切换系统默认输出设备。
- **抽屉 B：分应用独立音量混音（点击右上角混音按钮）**
  - 按进程/可执行文件聚合音频会话（避免 Chrome/Edge 出现多行重复项），按「正在发声应用 → 静默应用 → 系统声音置底」稳定排序；
  - 每行包含：应用图标（提取 exe 图标缓存并安全销毁 `HICON`，失败回退矢量图标，单击独立静音）+ 应用名 + 迷你液态滑条 + Tabular 百分比；
  - 光标悬停在任意应用行上滚动滚轮直接调节该应用音量（事件标为 `e.Handled = true`，不误调主音量）；
  - 抽屉最大高度 `210px`（超约 5 个应用时出现极细暗色滚动条），展开/收起自动带动下方卡片平滑避让与回拢。

### 2.3 拖拽防冲突机制

- 在 `WidgetWindowBase` 新增附加属性 `IsInteractiveControl` 并扩展 `IsInsideInteractiveControl(DependencyObject)`，放行 `ButtonBase`、`Slider`、`Thumb`、`ScrollBar` 与自定义 `LiquidVolumeSlider`，确保锁定态和编辑态下拖动音量条、滚动混音列表绝不会误拖整张卡片。

---

## 3. 分层架构与核心模块

### 3.1 `DesktopWidgets.Core`（纯逻辑、零 WPF/Win32 依赖）

1. **`Models/AudioSnapshot.cs`**
   - `AudioDeviceKind`：`Speakers`、`Headphones`、`Headset`、`Bluetooth`、`Monitor`、`Digital`、`Unknown`
   - `AudioOutputDevice(Id, FriendlyName, ShortName, Kind, IsDefault)`
   - `RawAudioSession(SessionId, ProcessId, ExecutablePath, ProcessName, DisplayName, IsSystemSounds, IsActive, Volume, IsMuted)`
   - `AudioAppVolumeItem(GroupKey, DisplayName, ExecutablePath, IsSystemSounds, IsActive, VolumePercent, IsMuted, SessionIds)`
   - `AudioStateSnapshot(...)`（含 `Empty` 默认静态实例）
2. **`Providers/IProviders.cs`**
   - 新增 `IAudioControlProvider : IDisposable`：事件 `StateChanged`、`Current`、`Initialize()`、`RefreshSessions()`、`SetMasterVolume(int)`、`ToggleMasterMute()`、`ToggleMicrophoneMute()`、`SwitchOutputDevice(string)`、`SetAppGroupVolume(string, int)`、`ToggleAppGroupMute(string)`。
3. **`Services/AudioDeviceClassifier.cs`**
   - `Classify(int endpointFormFactor, string friendlyName, string deviceDesc)`：结合 `EndpointFormFactor`（`Speakers=1`, `Headphones=3`, `Headset=5`, `SPDIF=8`, `DigitalAudioDisplayDevice=9`）与蓝牙/HDMI/DisplayPort 关键词判断设备类型；
   - `CleanDeviceShortName(string friendlyName, string deviceDesc)`：去除冗长括号前缀与 `(R)`/`Stereo`/`Hands-Free AG Audio` 等噪音，使 280px 卡片显示简洁干练。
4. **`Services/AudioSessionAggregator.cs`**
   - 按 `IsSystemSounds` 或归一化可执行文件路径/进程名分组；忽略 `@%SystemRoot%...` 未展开资源名；组音量取首个活跃会话（否则首个会话）百分比，组静音仅在全部子会话均静音时为 `true`；排序规则确定稳定。
5. **`Services/AudioVolumeMath.cs`**
   - `ApplyWheelStep(int currentPercent, bool isMuted, int wheelDelta, int stepPercent = 2)`：滚轮每 120 delta 增减 `stepPercent`，钳位 `0..100`，静音态向上滚自动取消静音。
6. **`Config/AppConfig.cs` & `Localization/AppStrings.cs`**
   - `AppConfig` 新增 `WidgetPlacement AudioWidget = new() { Enabled = true, ClickThroughWhenLocked = false };`；
   - `AppStrings` 新增中英文全部音频卡片、设备类型、麦克风状态、系统声音、托盘与设置页文案。

### 3.2 `DesktopWidgets.Win32`（纯原生 COM 互操作，零第三方 NuGet）

1. **`Interop/CoreAudioInterop.cs`**
   - 精确声明 Windows SDK 标准 COM 接口与常量：`IMMDeviceEnumerator`、`IMMDeviceCollection`、`IMMDevice`、`IPropertyStore`、`PROPVARIANT` + `PropVariantClear`、`IMMNotificationClient`、`IAudioEndpointVolume`、`IAudioEndpointVolumeCallback`、`IAudioSessionManager2`、`IAudioSessionEnumerator`、`IAudioSessionControl`、`IAudioSessionControl2`、`ISimpleAudioVolume`、`IPolicyConfig`（`CLSID_CPolicyConfigClient` + `IID_IPolicyConfig`）。
2. **`Providers/Win32CoreAudioProvider.cs`**
   - 实现 `IAudioControlProvider`，全部 COM 读写经单一互斥锁保护并在 `try/catch` 中本地降级（日志写入 `AppLogger`），无未捕获异常；
   - 订阅 `IMMNotificationClient` 与当前输出/麦克风端点的 `IAudioEndpointVolumeCallback`，回调仅触发 35ms 去抖刷新并派发 `StateChanged`；
   - 切换设备时通过 `IPolicyConfig.SetDefaultEndpoint` 依次设置 `ERole.Console`、`ERole.Multimedia`、`ERole.Communications`；
   - `SetAppGroupVolume` / `ToggleAppGroupMute` 对匹配该 `groupKey` 的全部活跃/非过期 `ISimpleAudioVolume` 同步写入，确保 Chrome 多标签声音一致联动。

### 3.3 `DesktopWidgets.App`（液态控件、卡片与生命周期）

1. **`Views/LiquidVolumeSlider.xaml(.cs)`**：自定义液态玻璃音量滑条控件（支持鼠标按下拖拽、滚轮、静音变暗样式、平滑圆角填充与悬停微放大滑块）。
2. **`Views/AudioWidget.xaml(.cs)`**：继承 `WidgetWindowBase("audio")`，内置设备矢量图标生成器、应用 EXE 图标安全缓存提取（`ExtractAssociatedIcon` + `Imaging.CreateBitmapSourceFromHIcon` + `DestroyIcon`）、乐观滑条交互与互斥双抽屉动画展开。
3. **`Services/WidgetManager.cs`、`Services/TrayController.cs`、`Views/SettingsWindow.xaml(.cs)`**：
   - 在默认右侧纵列将 `audio` 紧挨 `media` 下方、`battery` 上方排布，形成「音乐 → 音频控制 → 无线电量」一站式音频区；
   - 仅当 `AudioWidget.IsMixerExpanded == true` 且非全屏休眠时，每 1.5 秒轻量刷新应用会话（平时收起态 0 轮询，纯靠 COM 事件驱动）；
   - 托盘「显示小组件」子菜单与设置窗「卡片与布局」页完整同步开关、锁定穿透与双语热切换。

---

## 4. 容错与测试验证

- 无播放设备 / 无麦克风 / 设备热拔插失败均安全降级显示状态文案并记录 `AppLogger.Warn`，零崩溃。
- 新增 `tests/DesktopWidgets.Tests/AudioControlCoreTests.cs` 覆盖设备分类、短名清洗、会话聚合去重排序、滚轮静音逻辑及 `AppConfig.AudioWidget` 兼容性。
- 最终满足 `dotnet build DesktopWidgets.sln -c Release -m:1`（0 警告 0 错误）、全量 `dotnet test` 100% 通过，并实机启动验证 Core Audio COM 初始化与日志零异常。
