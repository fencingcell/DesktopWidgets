# DesktopWidgets 项目标准、实现原理与新小组件开发指南

> 本文档沉淀了 **DesktopWidgets**（Windows 11 + Wallpaper Engine 叠加液态玻璃小组件套件）的工程标准、核心架构决策、真机避坑记录，以及后续扩展新小组件（或新无线设备电量协议）的标准步骤与代码模板。
>
> **最后更新**：2026-12-29（覆盖 7 大内置液态玻璃组件 + 自定义 JSON API、Apple HIG Layout 统一设计规范、Apple Music / LRCLIB 歌词匹配与缓存、免提权 CPU/GPU 温度与整机功耗、中/英无重启热切换、跟随系统的明暗设置与定制图标、自动隐藏空缺补位）

---

## 一、项目标准与工程规范

### 1.1 目录与分层标准（强边界、零循环依赖）

项目采用 `.NET 10` 单进程、四项目分层架构：

```text
DesktopWidgets.sln
├── src/
│   ├── DesktopWidgets.Core/      # net10.0 —— 纯逻辑、模型、双语词条、接口、天文/功耗/音频/碰撞算法、网络客户端（零 WPF/Win32 依赖）
│   │   ├── Config/               # AppConfig、ConfigStore（原子写盘、容错备份、版本迁移）
│   │   ├── Layout/               # WindowBoundsClamper、SnapAlignmentCalculator、VerticalCollisionResolver
│   │   ├── Localization/         # AppStrings（强类型 ZhCN / EnUS 双语词条库）
│   │   ├── Models/               # 各卡片不可变快照模型
│   │   └── Services/             # Cpu/Net/Power/Battery/AlbumArt/SunMoon/Audio/Weather/CustomApi 纯逻辑
│   ├── DesktopWidgets.Win32/     # net10.0-windows10.0.22621.0 —— Win32/WinRT/COM 底层集成、HLSL 编译、硬件/温控/功耗/CoreAudio/蓝牙/HID/SMTC
│   └── DesktopWidgets.App/       # net10.0-windows10.0.22621.0 —— WPF 液态玻璃卡片、Assets 应用图标、托盘管理、Fluent 设置窗、调度协调
│       ├── Assets/               # app.ico（7 档 16–256px）与 app-icon.png（256px 透明 PNG）
│       ├── Effects/              # LiquidGlassLensEffect（HLSL ps_3_0 着色器与动态环境光）
│       ├── Services/             # WidgetManager、DesktopBackdropService、ThemeManager、TrayController
│       └── Views/                # WidgetWindowBase + 7 类卡片视图 + SettingsWindow + 定制矢量/滑条控件
├── tests/
│   └── DesktopWidgets.Tests/     # net10.0 —— xUnit 单元测试，覆盖 Core 纯逻辑与协议解析
├── docs/
│   ├── design-system.md          # 全项目统一 UI 与布局设计规范（基于 Apple HIG Layout，所有界面设计必遵）
│   ├── lyrics-matching-maintenance.md # 媒体歌词匹配与排障维护手册（Apple Music SMTC & LRCLIB）
│   └── superpowers/
│       ├── specs/                # 各功能历史设计规格文档
│       └── plans/                # 实施计划与性能实测文档
├── start-widgets.bat             # 一键启动脚本（无构建产物时自动编译 Release）
├── LICENSE                       # MIT 开源协议
├── README.md                     # 使用说明
└── PROJECT_GUIDE.md              # 本文档（项目标准与二次开发手册）
```

**强约束红线**：
1. **`Core` 层绝对禁止引入 WPF、WinForms 或 Win32 P/Invoke**：所有算法、协议帧解析、天文计算、功耗规范化、JSON 提取、布局碰撞与自动补位计算、全屏判定规则必须下沉到 `Core` 并配套 xUnit 单元测试。
2. **全程零管理员权限（免 UAC）**：应用清单强制 `level="asInvoker"`；开机自启仅写当前用户注册表 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`；不依赖需要内核提权的驱动（如 WinRing0 / PawnIO），确保不触发杀软或反作弊告警。
3. **零崩溃弹窗**：所有 Provider、网络请求、COM/WinRT/PDH/D3DKMT 调用均本地捕获并安全降级，异常写入滚动日志 `%AppData%\DesktopWidgets\logs\app.log`（超过 2 MB 自动轮转 `.old`；若 `%AppData%` 不可写自动回退便携目录 `.\logs\app.log`）。
4. **配置容错与平滑升级**：配置保存于 `%AppData%\DesktopWidgets\config.json`（若 `.exe` 同目录存在 `config.json` 自动切换便携模式）。采用先写 `.tmp` 再原子替换策略；遇到损坏 JSON 自动备份为 `.bak` 并恢复默认；默认参数结构性变更时谨慎递增 `GeneralConfig.CurrentConfigVersion`（新增可选卡片字段优先通过 `Normalize()` 补全默认值，避免重置老用户主题与布局）。
5. **全链路双语热切换**：所有新增用户可见文案（卡片、托盘、设置、天气/天象描述、提示语）必须同步登记在 `AppStrings.cs` 的 `ZhCN` 与 `EnUS` 记录中，并通过 `LocalizationTests` 校验非空与差异，禁止在 XAML/CS 中硬编码单语文本。
6. **自动隐藏必须走基类 `SetAutoHidden`**：条件隐藏类卡片（如无音乐隐藏、无无线设备隐藏）禁止直接手写 `Opacity = 0`，必须调用 `WidgetWindowBase.SetAutoHidden(bool)`，以保证 Win32 命中释放、`DesktopPinGuard` 联动与下方卡片自动上移补位。
7. **统一 UI 与布局设计基准**：所有新增小组件、现有卡片改版、伴生浮层与设置界面必须统一参照 [docs/design-system.md](./docs/design-system.md)（基于 [Apple Human Interface Guidelines — Layout](https://developer.apple.com/design/human-interface-guidelines/layout)），确保视觉层级、同心圆角、4pt 网格、去盒化分组、渐进式披露与微交互长期一致。
8. **代码质量门槛**：每次提交必须满足 `dotnet build DesktopWidgets.sln -c Release -m:1` **0 警告 0 错误**，且 `dotnet test tests\DesktopWidgets.Tests\DesktopWidgets.Tests.csproj -c Release` **100% 通过**。

---

### 1.2 视觉与交互设计标准（Dark Smoked Liquid Glass × Apple HIG Layout）

> **完整设计规范与强制验收清单**：见 [docs/design-system.md](./docs/design-system.md)（权威参考：[Apple Human Interface Guidelines — Layout](https://developer.apple.com/design/human-interface-guidelines/layout)）。今后所有界面设计与改版须优先对照该文档执行。

所有小组件卡片、设置窗与图标必须严格遵守统一视觉规范，保证在深色/暗系 Wallpaper Engine 动态壁纸上融为一体：

| 规范项 | 标准值 / 要求 | 对应源码 |
| :--- | :--- | :--- |
| **统一卡片宽度** | 共享全局 `CardWidth`（默认 `280px`，设置可调 `240–360px`），禁止各卡片自定义不同宽度导致纵列参差 | `GeneralConfig.CardWidth`、`WidgetWindowBase` |
| **默认排版与间距** | 首次启动沿主屏右侧边缘（边距 `20px`）纵向齐平排列，卡片间统一 `12px` 垂直间距 | `SnapAlignmentCalculator` |
| **双向避让与空缺收拢** | 卡片高度增减时下方卡片平滑推开/复位；卡片自动隐藏（`SetAutoHidden(true)`）时下方连续堆叠卡片自动上移补位（`240ms BackEase`），重新出现时平滑让位；跨大间距的独立堆叠互不干扰 | `VerticalCollisionResolver`、`WidgetWindowBase`、`WidgetManager` |
| **玻璃渲染与同心圆角体系** | 遵循 Apple HIG 同心圆角公式（`OuterRadius - Padding = InnerRadius`）：默认 `CrystalLiquid` 采用 **`24px` 外圆角 + 统一 `12px` 外边距 + `12px` 同心内槽（`InnerPillCornerRadius`）**，并配 `7px` 微徽章与细发丝分隔线（`GlassHairlineDividerStyle`）；支持通过 `GlowLayout (c5)` 动态追踪内部环境光 | `LiquidGlassLensEffect.cs`、`ThemeManager.cs`、`GlassTheme.xaml` |
| **物理动效、渐进披露与休眠** | 鼠标悬停/移动/按压由 `DampedSpring` 阻尼弹簧驱动（克制 `1.008x` 微浮起与 `±2px` 磁吸视差，按钮统一 `0.90–0.92x` 按压触觉回弹）；抽屉展开与悬停提示采用 `AnimateDisclosureReveal` + `AnimateChevronRotation` 平滑动画（单次高度测量防抖）；静止后自动解绑渲染实现 **0% 空闲 CPU** | `SpringPhysics.cs`、`WidgetWindowBase.cs`、`LiquidVolumeSlider.xaml.cs` |
| **交互防拖拽冲突** | 卡片内按钮、滑条、滚动条及标记 `local:WidgetWindowBase.IsInteractiveControl="True"` 的自定义控件（如 `LiquidVolumeSlider`）自动放行指针事件，绝不误拖整张卡片 | `WidgetWindowBase.IsInsideInteractiveControl` |
| **锐利文字排版** | **禁止**在 `≤12px` 正文/标签上挂 `DropShadowEffect`（会破坏像素对齐导致发糊）；统一 `Tabular` 等宽数字防刷新抖动 + `TextFormattingMode="Display"`；`DropShadowEffect` 仅限 `≥22px` 大号主数字 | `GlassTheme.xaml` |
| **色彩体系与状态色** | 深烟熏内凹槽（`InnerPillBrush` `#34080B12`）+ 柔和银白主字（`#E2E8F2`）+ 副字（`#B4C0D4`）；温控/功耗角标采用克制语义色（低温冰蓝 `<60°C` / 温热琥珀 `60–79°C` / 高温珊瑚红 `≥80°C`） | `ThemeManager.cs`、`SystemMonitorWidget.xaml.cs` |
| **设置窗口明暗外观** | 默认跟随 Windows 应用外观，支持独立选择明亮或深色。左侧导航、右侧分组、底部双语切换和标题栏共享主题。玻璃背景及动效见 [设置窗口设计规范](./docs/design-system.md#31-设置窗口) | `SettingsWindow.xaml`、`SettingsWindow.Appearance.cs` |
| **应用图标标准** | 统一采用烟熏液态玻璃超椭圆图标 `Assets/app.ico`（内置 `16/24/32/48/64/128/256` 7 档 PNG 帧）与 `app-icon.png`，贯穿 `.exe` 文件图标、设置窗标题栏、侧边栏品牌徽标与高 DPI 系统托盘 | `DesktopWidgets.App.csproj`、`TrayController.cs` |
| **矢量图标优先** | 避免依赖易退化为黑白线框的 Unicode Emoji（如 `☀`），统一使用 WPF `<Path>` / `<Canvas>` 矢量图标或 Fluent Icons | `WeatherIconView.xaml`、`SunMoonArcView.xaml`、`AudioWidget.xaml` |

---

## 二、核心技术是如何做出来的（架构与实机避坑总结）

这部分记录了本机 **Windows 11 25H2（Build 26200）+ Wallpaper Engine + ASUS TX Air（AMD Ryzen AI 7 H 350 / Radeon 860M + RTX 5060 Laptop GPU）** 上验证过的核心机制与踩过的真机坑，后续维护务必保留这些设计：

### 2.1 Win11 置底、`Win + D` 保活与隐藏桌面图标兼容
- **为什么不把窗口 `SetParent` 塞进 `WorkerW` / `Progman`？**
  Windows 11 24H2/25H2 重构了桌面合成架构（Raised Desktop），硬挂 `SetParent` 极易与 Wallpaper Engine 抢层、破坏高 DPI 坐标并丢失按钮点击事件。
- **本项目的正确做法**（`DesktopWindowHost.cs` + `DesktopPinGuard.cs`）：
  1. 窗口设为无边框 + `WS_EX_TOOLWINDOW`（移除 `WS_EX_APPWINDOW`），彻底隐藏出任务栏和 `Alt + Tab`；
  2. 拦截 `WM_WINDOWPOSCHANGING (0x0046)` 强制覆写 `hwndInsertAfter = HWND_BOTTOM`，确保点击交互时绝不会浮到浏览器/游戏前面；
  3. 用 `SetWinEventHook` 监听 `EVENT_SYSTEM_FOREGROUND`（当 `Progman` / `WorkerW` 获焦）和 `EVENT_SYSTEM_MINIMIZESTART`，在按下 `Win + D` 时以 `SW_SHOWNOACTIVATE` 瞬间恢复可见并重新压底；
  4. 由于小组件独立于桌面图标层（`SHELLDLL_DefView`），**关闭 Windows「显示桌面图标」完全不会影响小组件**。

### 2.2 原生 GPU HLSL 液态玻璃透镜与动态追踪环境光
- **运行时编译着色器**（`HlslShaderCompiler.cs`）：调用 Windows 原生内置的 `C:\Windows\System32\d3dcompiler_47.dll` 的 `D3DCompile` 在启动时将 HLSL 编译为 `ps_3_0` 字节码（约 4.4 KB，耗时 < 5 ms）交给 WPF `PixelShader`。
- **可定位内部环境光**（`LiquidGlassLensEffect.cs`）：着色器通过 `GlowLayout : register(c5)`（`centerX, centerY, radiusScale, strengthScale`）支持任意位置与半径的内部色光渲染——媒体卡片固定在专辑封面左侧发光，日月轨迹卡片则实时追踪太阳/月亮在弧线上的归一化坐标发光。
- **零递归底层壁纸采样**（`DesktopBackdropCapturer.cs` + `DesktopBackdropService.cs`）：
  - 每个采样周期用一次后台任务从壁纸窗口调用 `PrintWindow`。两个原生 DIB 轮换读写，UI 线程保留上一张有效帧。单帧在途约束持续到 UI 写入结束，失效的帧不提交。首次成功采集前使用可用的静态壁纸，后续采集失败则保留上一帧。
  - `BackdropRegionPlanner` 计算源图相对坐标，保留原有浮点取样精度和每边 26 个物理像素的折射范围。稳定时将相邻卡片合并成共享区域，直接从 DIB 按原始行跨度写入紧凑的 `WriteableBitmap`。首次显示、跨屏、拖动或自动补位期间可临时使用整帧，避免在旧区域外取样。
  - 背景定时器保持空闲 125 ms、交互 66 ms。指针动效仍使用 `CompositionTarget.Rendering`。全屏休眠、锁屏和息屏分别计入暂停原因，全部解除后再恢复。

### 2.2.1 可见性与服务生命周期

- `WidgetOcclusionDetector` 按 Z 序检查卡片上方的窗口，排除最小化、隐藏、分层、异形、桌面壳层等不确定遮挡。只要卡片仍有露出的像素就继续更新。前台、移动、显示、隐藏等事件合并检查，另有 2 秒周期校验。普通遮挡只调节相关卡片的显示工作，保留必要的数据同步。
- 新增卡片需在 `WidgetManager` 管理启用与退出，按实际需求启动定时器和订阅。用户禁用时停掉对应轮询。因无设备或无播放而自动隐藏时，保留恢复显示需要的扫描或事件。系统监控恢复时重建 CPU、网速基线。混音器仅在展开且可见时轮询。
- 外观变动不应强制发起网络请求。若新增数据源需要在配置变化后重新拉取，请同时更新 `RefreshChanges` 的比较逻辑和单元测试。性能诊断模式与测量限制见 [P0 实测记录](docs/superpowers/plans/2026-12-28-desktop-widgets-performance.md)。

### 2.3 免提权系统硬件监控（CPU/GPU 温度、整机功耗与稳态 1 秒节拍）
- **避坑 1（稳态 1 秒节拍与驱动隔离）**：独显 NVML、PDH 与 D3DKMT 调用偶发耗时波动，因此将其统一拆到独立后台 `PeriodicTimer(1250ms)`；主循环 `PeriodicTimer(1s)` 仅执行 `< 0.5ms` 的 `GetSystemTimes` + `GlobalMemoryStatusEx` + 缓存物理网卡统计，并以 `DispatcherPriority.Normal` 推送 UI，彻底消除刷新时快时慢。
- **避坑 2（`QUNS_BUSY` 导致关窗口后停更）**：在 Wallpaper Engine 运行或专注助手开启时，空桌面/任务栏常返回 `SHQueryUserNotificationState == QUNS_BUSY (2)`。`FullscreenRules.cs` 明确忽略 `QUNS_BUSY`，放行 `explorer / wallpaper64 / wallpaper32 / Shell_TrayWnd / Progman / WorkerW`，仅对真正的 `QUNS_RUNNING_D3D_FULL_SCREEN (3)` 或前台第三方窗口完全覆盖 `rcMonitor`（含任务栏）时进入全屏休眠。
- **避坑 3（核显/Eco 模式丢 GPU 温度与型号）**：笔记本切省电/核显模式关闭独显（如 RTX 5060 断电仅剩 AMD Radeon 860M）时，`nvml.dll` 不可用，若仅回退 PDH 3D 计数器会丢失 GPU 名称与温度。
  - **解决方案**（`D3dKmtGpuMonitor.cs` + `NvmlInterop.cs`）：独显可用时优先走 NVML（`nvmlDeviceGetUtilizationRates` + `nvmlDeviceGetTemperature` + `nvmlDeviceGetPowerUsage`）；核显或 AMD/Intel 平台自动结合 `PdhGpuMonitor` 与 Windows 任务管理器同款的零提权 `gdi32.dll` `D3DKMTQueryAdapterInfo(KMTQAITYPE_ADAPTERREGISTRYINFO=8 / KMTQAITYPE_ADAPTERPERFDATA=62)`，精准过滤虚拟显示器（如 `Microsoft Basic`、`GameViewer`），直接读出真实显卡名称与十分之一摄氏度温度。
- **避坑 4（免提权 CPU 温度与快充态整机功耗虚高）**：
  - **CPU 温度**（`PdhThermalPowerMonitor.cs`）：免提权读取 Windows 11 英文计数器 `PdhAddEnglishCounterW(@"\Thermal Zone Information(*)\High Precision Temperature")`（十分之一开尔文 `v/10 - 273.15`），兼容回退标准开尔文 `\Temperature`，过滤掉无效值与静态低值桩；
  - **整机功耗**（`PdhThermalPowerMonitor.cs` + `SystemPowerResolver.cs`）：
    1. 离电时优先读取 `powrprof.dll` `CallNtPowerInformation(SystemBatteryState=5)` 的实时电池放电毫瓦率（最精确整机功耗）；
    2. 插电时优先读取 Windows 11 原生 `\Energy Meter(System Power)\Power`（或 `\Power Meter(_Total)\Power`）；**关键物理修正**：USB-C PD 笔记本快充时 `System Power` 报告的是充电器总输入功率（例如 `63.6 W = 系统实际消耗 17.1 W + 电池快充 46.5 W`），因此当 `AcOnLine && Charging && SystemPower > ChargeRate + 2W` 时自动扣除 `BatteryChargeRate`，并确保不低于 `APU/Package + NVML GPU` 芯片功耗下限，最后加轻度 EMA 平滑消除采样节拍抖动；
    3. 无主板级能耗计的台式机自动回退 `RAPL/APU Package + NVML GPU` 之和，并在 UI 上如实标注为「芯片功耗 / `Package Power`」。

### 2.4 自动隐藏空缺收拢与 Win32 命中释放
- **为什么不能只把自动隐藏的卡片设成 `Opacity = 0`？**
  1. 下方卡片仍停在原 `Top`，导致整列中间出现明显空洞；
  2. 就算把下方卡片移上来，隐形窗口的 Win32 HWND 仍占在原位，会拦截鼠标悬停与点击（导致移上来的天气卡片点不动、没光影）；
  3. 在 `SoftBlur` / `HeavyAcrylic` 模式下 `Opacity = 0` 仍会残留 DWM 模糊矩形框；
  4. 若只隐藏窗口但不从 `DesktopPinGuard` 注销，按下 `Win + D` 时 `RestoreAndPinBottom` 会把它强行拉回可见。
- **本项目的正确做法**（`WidgetWindowBase.SetAutoHidden` + `VerticalCollisionResolver.Resolve`）：
  1. 隐藏前先记录 `_lastVisibleHeight`（在媒体卡片切到较矮的 `IdlePanel` 之前保存活跃态真实高度）；
  2. 注销 `DesktopPinGuard`、开启 `WS_EX_TRANSPARENT` 并置 `Visibility = Visibility.Hidden`，触发 `AutoHiddenChanged`；
  3. `VerticalCollisionResolver` 按列自上而下统一求解：识别同列连续堆叠（间隔 `≤ 64px`），把隐藏卡片下方的连续卡片自动上移收拢到 `12px` 间距，同时用 `lastVisibleBottomInStack` 隔离刻意拉开大间距的独立堆叠，并兼容上方卡片（如音频混音器/无线电量）同步展开的并发场景；
  4. `AnimateTopTo` 引入 `_topAnimGeneration` 与 `_activeTopAnimTarget` 代次防竞争机制，避免短时间多次高度/显隐切换触发 `FillBehavior.Stop` 回弹；
  5. 重新显现时平滑淡入（`180ms CubicEase`）、重新注册 `DesktopPinGuard` 与压底，下方卡片顺滑让位且零重叠。

### 2.5 多协议无线设备电量与 HID 封送避坑
- **避坑 1（蓝牙电量在 `System` 类 `Hands-Free AG` 节点上）**：蓝牙设备（如 Sony WH-1000XM5）的连接状态挂在 `BTHENUM\DEV_*` 节点的 `DEVPKEY_Device_IsConnected`，而电量 `DEVPKEY_Bluetooth_Battery` 挂在同 `ContainerId` 下的 `Hands-Free AG` 节点上。`BluetoothPnpBatteryProvider.cs` 使用纯 Win32 `CfgMgr32` 双通扫描按 `ContainerId` 关联，完全不依赖易报错的 WinRT AQS 语法。
- **避坑 2（HID 字符串 P/Invoke 封送）**：`HidD_GetProductString` 必须使用 blittable `byte[]` 再按 `Encoding.Unicode` 解码（未标 `[Out]` 的 `char[]` 不会把结果回写给托管数组）。
- **已内置 6 路 Provider 优先级**：`LogitechHidpp (100)` > `AtkVxe24G (95)` > `Gamepad (80)` > `BluetoothPnp (60)` > `BleGatt (40)` > `GenericHid (20)`，经 `BatteryAggregator` 自动去重、过滤离线设备、应用自定义短别名与隐藏列表。

### 2.6 SMTC 媒体封面抓取与自动裁切

媒体组件的播放器与歌词视图使用同一个窗口、统一宽度和播放状态。歌词区域保持固定高度，切换视图时走原有纵向补位。`LyricsLookup` 优先读取手动放入 `lyrics` 的 `.lrc`，再查 `lyrics/lrclib` 中按曲名、歌手、专辑和时长区分的缓存。在线匹配使用 LRCLIB 的读取接口，通过临时文件原子写入缓存。已配置加密密钥的 Musixmatch 可作为备用来源。切歌取消旧查询，逐行高亮沿用 SMTC 的播放位置和更新时间，仅在歌词视图可见且正在播放时细粒度刷新。

Windows 版 Apple Music 可能在歌手字段中附带专辑。歌词查询先拆分这两个字段，保留歌名中的版本标记，再按专辑与时长核对。LRCLIB 的精确查询失败时会尝试目录搜索，简繁转换由 Win32 层提供。歌手采用中文与罗马字两种写法时，只在曲名和专辑一致、时长差不超过一秒且候选明确时采用该结果。LRCLIB 查询设有总时限，超时在原歌词区提示。完整的 Apple Music 字段特性、四阶段评分规则、三层超时防线与实机排查复盘详见 [媒体歌词匹配与排查维护手册](./docs/lyrics-matching-maintenance.md)。
- `SmtcMediaProvider.cs` 支持 4 MB 完整流读取，取消“同 `trackKey` 跳过封面重读”，并在切歌 `650ms` 后静默复查一次以兼容网易云/QQ音乐等异步下发封面的播放器。
- `AlbumArtCropper.cs` 在 BGRA32 像素层自动检测并裁掉播放器自带的低饱和度中性白/灰/黑留白边（保护彩色封面不被误切），居中裁为 1:1 后以 `Border(CornerRadius=12)` + `ImageBrush` 实现真圆角渲染，并提取专辑主色供玻璃内环境辉光使用。

### 2.7 日月轨迹离线天文引擎（`SunMoonWidget`）
- `SunMoonCalculator.cs` 采用纯离线 NOAA 太阳公式（儒略世纪、均时差、太阳赤纬、大气折射修正高度角、黄金时刻 `+6°`）与 Meeus 简化月相算法（8 大月相、月龄、照明度与南北半球翻转），自动处理跨午夜「上次日落 → 次日日出」连续倒计时与高纬度极昼/极夜降级。
- 复用 `WeatherConfig` 经纬度与公网 IP 自动定位（通过 `WidgetManager._locationGate` 共享节流，关闭天气卡片时日月卡片仍可独立定位），每 30 秒本地重算 0 网络开销；单击卡片平滑展开日照/黄金时刻/月龄详情胶囊并自动避让下方卡片。

### 2.8 Windows Core Audio 零依赖音频控制中心（`AudioWidget`）
- `CoreAudioInterop.cs` + `Win32CoreAudioProvider.cs` 纯原生声明 `IMMDeviceEnumerator`、`IMMNotificationClient`、`IAudioEndpointVolume`、`IAudioSessionManager2`、`ISimpleAudioVolume` 与 `IPolicyConfig`（免 UAC 一键同步切换默认多媒体/通信输出设备），零第三方 NuGet。
- 平时收起态纯靠 COM 回调事件驱动（35ms 去抖，**0% 轮询 CPU**）；仅当分应用混音抽屉展开且非全屏休眠时每 1.5 秒轻量刷新会话；`AudioSessionAggregator` 按可执行文件自动聚合浏览器多标签会话并将系统声音置底；设备列表与混音列表采用互斥双抽屉设计防止卡片过长。

---

## 三、后续如何创造新的小组件（3 种扩展路线）

根据需求复杂度，推荐按从简到繁选择以下 3 种方式之一：

---

### 路线 A：零代码新增（自定义 JSON API 信息卡片）

适合**展示任意 HTTP GET JSON 数据**（如股票/币价、服务器在线状态、GitHub Stars、家庭 NAS 温度、快递/待办接口等）：
1. 双击右下角托盘图标 → 左侧导航切到 **「天气与 API」**；
2. 点击 **「+ 新增卡片」**，填写标题、GET URL、刷新秒数（≥ 10 秒）与可选请求头；
3. 在字段映射框按每行 `标签 | JsonPath | 前缀 | 后缀` 填写（支持点路径与数组下标，如 `BTC | data.items[0].price | $ | USD`）；
4. 点击 **「测试解析」** 预览结果无误后，点 **「保存并立即生效」**，系统会自动生成一张同宽液态玻璃卡片。

---

### 路线 B：扩展新的 2.4G / 蓝牙无线设备电量协议（实现 `IBatteryProvider`）

如果新买了某品牌 2.4G 无线鼠标/键盘/耳机想接入电量卡片：

1. **查看设备 VID/PID 与 UsagePage**：双击托盘 → 左侧导航「无线设备」→「重新扫描设备」，记下该设备的 `VID:PID` 和 `UsagePage`。
2. **在 `Core` 写纯报文解析器 + 单元测试**：
   - 在 `src/DesktopWidgets.Core/Services/HidBatteryParsers.cs` 新增纯静态方法 `ParseXxxBatteryReport(ReadOnlySpan<byte> report)`；
   - 在 `tests/DesktopWidgets.Tests/HidBatteryParsersTests.cs` 补充正常报文与损坏报文单测，运行 `dotnet test` 确认通过。
3. **在 `Win32` 新增 Provider**：
   - 在 `src/DesktopWidgets.Win32/Providers/` 新建 `XxxBatteryProvider.cs` 实现 `IBatteryProvider`（参考 `AtkVxeBatteryProvider.cs`）：
     - `Priority` 建议设为 `90–95`（高于蓝牙 PnP `60` 和通用 HID `20`）；
     - 读写务必使用 `HidDeviceEnumerator.WriteWithTimeout` / `ReadWithTimeout`（超时 ≤ 100ms），绝不阻塞线程；
     - 同步实现 `DiagnoseAsync` 方便在诊断页排查。
4. **注册进 `BatteryAggregator`**：
   - 打开 `src/DesktopWidgets.App/Services/WidgetManager.cs` 构造函数，将 `new XxxBatteryProvider()` 加入 `_batteryAggregator` 列表即可自动生效（无需改任何 UI 代码）。

---

### 路线 C：完整新建一张原生液态玻璃小组件卡片（如番茄钟 / 待办 / 倒计时）

以新增一个 **「倒计时 / 番茄钟卡片（`PomodoroWidget`）」** 为例，完整只需 7 步，**天然自动继承 GPU 液态折射、弹簧光影、统一宽度、磁吸对齐、双向自动避让/补位、中英热切换与 `Win + D` 保活**：

#### 第 1 步：在 `Core` 添加配置、双语词条与纯逻辑（先写测试）
1. 在 `src/DesktopWidgets.Core/Config/AppConfig.cs` 添加位置配置：
   ```csharp
   public WidgetPlacement PomodoroWidget { get; set; } = new() { Enabled = true, ClickThroughWhenLocked = false };
   ```
   并在 `AppConfig.Normalize()` 补齐空值初始化（无需递增 `CurrentConfigVersion`，避免重置已有用户外观）。
2. 在 `src/DesktopWidgets.Core/Localization/AppStrings.cs` 的 `LocalizedStrings`、`ZhCN` 与 `EnUS` 中补充卡片标题、托盘项、按钮提示等双语词条。
3. 若有状态计算/格式化逻辑，新建 `src/DesktopWidgets.Core/Services/PomodoroService.cs`，并在 `tests/DesktopWidgets.Tests/` 编写对应单元测试。

#### 第 2 步：在 `App/Views/` 新建卡片 XAML（直接复用标准液态玻璃骨架）
新建 `src/DesktopWidgets.App/Views/PomodoroWidget.xaml`：

```xml
<local:WidgetWindowBase x:Class="DesktopWidgets.App.Views.PomodoroWidget"
                        xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                        xmlns:local="clr-namespace:DesktopWidgets.App.Views"
                        Title="PomodoroWidget">
    <!-- 必须保留 x:Name="CardRootBorder" 与 CardRootBorderStyle，基类会自动挂载 GPU 折射透镜与弹簧光影 -->
    <Border x:Name="CardRootBorder" Style="{StaticResource CardRootBorderStyle}">
        <Grid>
            <!-- 标准顶光罩与顶部棱镜高光线（保持视觉统一） -->
            <Border CornerRadius="{DynamicResource CardInnerCornerRadius}"
                    Background="{StaticResource LiquidLensSheenBrush}"
                    IsHitTestVisible="False" />
            <Border VerticalAlignment="Top"
                    Height="1"
                    Margin="16,0"
                    Background="{DynamicResource TopCausticBrush}"
                    IsHitTestVisible="False" />

            <!-- 卡片内容区（统一 Apple HIG 12px 四边等距，与 24px 外圆角构成 12px 同心内槽） -->
            <StackPanel Margin="12">
                <TextBlock x:Name="TitleText" Text="专注计时" Style="{StaticResource WidgetTitleStyle}" Margin="4,0,4,8" />

                <!-- 内部数据块统一使用 InnerGlassPillStyle 烟熏凹槽 -->
                <Border Style="{StaticResource InnerGlassPillStyle}" Padding="12,10">
                    <Grid>
                        <TextBlock x:Name="CountdownText"
                                   Text="25:00"
                                   FontSize="26"
                                   Style="{StaticResource PrimaryValueTextStyle}"
                                   VerticalAlignment="Center" />
                        <Button x:Name="ToggleBtn"
                                HorizontalAlignment="Right"
                                Style="{StaticResource LiquidCapsuleButtonStyle}"
                                Click="OnToggleTimerClick">
                            <Path Width="10" Height="11" Stretch="Uniform"
                                  Fill="{DynamicResource PrimaryTextBrush}"
                                  Data="M1.6,0.8 C0.9,0.4 0,0.9 0,1.72 L0,10.28 C0,11.1 0.9,11.6 1.6,11.2 L9.4,6.92 C10.14,6.51 10.14,5.49 9.4,5.08 Z" />
                        </Button>
                    </Grid>
                </Border>
            </StackPanel>
        </Grid>
    </Border>
</local:WidgetWindowBase>
```

#### 第 3 步：编写卡片后台代码（继承 `WidgetWindowBase` + 实现 `ApplyLanguage`）
新建 `src/DesktopWidgets.App/Views/PomodoroWidget.xaml.cs`：

```csharp
using System.Windows;
using DesktopWidgets.Core.Config;
using DesktopWidgets.Core.Localization;

namespace DesktopWidgets.App.Views;

public partial class PomodoroWidget : WidgetWindowBase
{
    // 若希望锁定状态下整卡可点击跳转或展开抽屉，改为 true 并重写 OnCardClicked()
    protected override bool HasClickAction => false;

    // 传入全局唯一 WidgetId（不可与 system / media / audio / battery / weather / sunmoon / api:* 冲突）
    public PomodoroWidget() : base("pomodoro")
    {
        InitializeComponent();
        ApplyLanguage(AppLanguage.ZhCN);
    }

    public void ApplyLanguage(AppLanguage language)
    {
        var s = AppStrings.For(language);
        TitleText.Text = s.PomodoroTitle;
        ToggleBtn.ToolTip = s.PomodoroToggleTip;
    }

    private void OnToggleTimerClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        // 触发业务逻辑
    }
}
```

> **开发注意**：
> - 卡片内任何 `<Button>`、`<Slider>`、`<ScrollBar>`，基类 `WidgetWindowBase` 已自动放行不与拖拽冲突；若自写自定义可拖拽/可点击子控件，在其 XAML 上加上 `local:WidgetWindowBase.IsInteractiveControl="True"` 即可；
> - 卡片内容高度动态增减时（例如展开抽屉/列表），无需手写避让代码，`WidgetWindowBase.SizeChanged` 会自动通知 `WidgetManager` 推开与回拢下方卡片；
> - 若卡片需要按条件自动隐藏（例如空闲隐藏），**务必调用 `SetAutoHidden(true/false)`**，并在 `ReconcileAllWidgets` 遵循 `if (!widget.IsVisible && !widget.IsAutoHidden) widget.Show();`；
> - 如需给 GPU 液态玻璃注入柔和主题辉光，直接调用 `SetLensAmbientGlow(new RgbColor(r, g, b), centerX, centerY, radiusScale, strengthScale)`。

#### 第 4 步：在 `WidgetManager.cs` 接入生命周期
打开 `src/DesktopWidgets.App/Services/WidgetManager.cs`，按现有卡片模式在 7 处加上新卡片即可：
1. 字段：`private PomodoroWidget? _pomodoroWidget;`
2. `ReconcileAllWidgets(...)`：根据 `_config.PomodoroWidget.Enabled` 创建（通过 `CreateWidget(() => new PomodoroWidget())`）、调用 `ApplyLanguage`、`ApplyPresentation` 与 `Show()` / `Close()`；
3. `ApplyLanguageToAllOpenWidgets(AppLanguage language)`：调用 `_pomodoroWidget?.ApplyLanguage(language);`；
4. `GetAllOpenWidgets()`：非空时 `list.Add(_pomodoroWidget);`；
5. `GetPlacementForWidget(string widgetId)`：`if (widgetId == "pomodoro") return _config.PomodoroWidget;`；
6. `ResetRightStackLayout()`：清空 `_config.PomodoroWidget.Left / Top`；
7. `EstimateDefaultHeight(string widgetId)`：返回默认估算高度（如 `"pomodoro" => 110`）。

#### 第 5 步：在托盘与设置页暴露开关
- **`src/DesktopWidgets.App/Services/TrayController.cs`**：在「显示小组件」子菜单用 `CreateToggleItem(..., "pomodoro")` 加一项，并在 `SyncState` 同步双语文本与勾选状态；在 `WidgetManager.ToggleBuiltInWidget` 加 `case "pomodoro"`。
- **`src/DesktopWidgets.App/Views/SettingsWindow.xaml(.cs)`**：在左侧导航「卡片与布局」页新增启用 `ToggleSwitch` 与「锁定时完全穿透」`ToggleSwitch`，并在 `BindDraftToUi`、`ApplyLanguageToUi`、`OnSaveClick` 中读写 `_draft.PomodoroWidget`。

#### 第 6 步：补充单元测试与文档
- 在 `tests/DesktopWidgets.Tests/` 为新增 `Core` 算法和配置兼容补充单元测试；
- 同步更新 `README.md` 与 `PROJECT_GUIDE.md`（重大新卡片建议同时在 `docs/superpowers/specs/` 留存设计规格）。

#### 第 7 步：构建、测试与验证清单

```powershell
# 1. 若旧版本正在运行，先退出（右键托盘 -> 退出，或执行下行）
Stop-Process -Name DesktopWidgets -Force -ErrorAction SilentlyContinue

# 2. 编译 Release（必须 0 警告 0 错误）
dotnet build DesktopWidgets.sln -c Release -m:1

# 3. 运行全量单元测试（必须 100% 通过）
dotnet test tests\DesktopWidgets.Tests\DesktopWidgets.Tests.csproj -c Release --no-build

# 4. 启动验收
.\start-widgets.bat
```

**上线前自检项**：
- [ ] 新卡片与其他卡片宽度完全一致（`280px` 及拖动滑块改宽时同步缩放）；
- [ ] 在设置左下角实时切换 `中文 | EN` 时，新卡片、托盘菜单与设置项全部免重启同步更新；
- [ ] 在编辑模式拖拽时能与其他卡片左右齐平磁吸；
- [ ] 按 `Win + D` 显示桌面/恢复桌面时卡片不消失、不浮到普通软件前面；
- [ ] 卡片高度变化或触发 `SetAutoHidden` 自动隐藏/复现时，下方卡片自动顺滑弹开、收拢补位与归位；
- [ ] 检查 `%AppData%\DesktopWidgets\logs\app.log` 无新增 `ERROR` / `WARN`。
