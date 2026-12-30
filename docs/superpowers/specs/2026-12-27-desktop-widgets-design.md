# DesktopWidgets — Windows 11 动态壁纸叠加透明小组件设计文档

**日期**：2026-12-27（2026-12-29 补充统一视觉基准索引）
**目标平台**：Windows 11（重点兼容 24H2 / 25H2 Build 26200 Raised Desktop 架构）  
**技术栈**：.NET 10 + WPF（单进程、免管理员权限运行、原生 Win32 + WinRT）

> **统一 UI 与布局设计基准说明**：本文档记录了项目初版（V1）的总体架构设计。自 V2 起，全项目的视觉、布局、同心圆角与交互规范已统一升级并收口至 [docs/design-system.md](../../design-system.md)（权威基线：[Apple Human Interface Guidelines — Layout](https://developer.apple.com/design/human-interface-guidelines/layout)）。**后续所有新功能与界面改动均以 `docs/design-system.md` 为唯一设计基准。**

---

## 1. 背景与设计目标

Wallpaper Engine 同一块屏幕同时只能运行一个壁纸，且内置网页壁纸受限于沙箱无法直接读取系统硬件、原生蓝牙/2.4G 外设电量，也无法自由叠加在创意工坊的任意视频/场景壁纸之上。

**DesktopWidgets** 作为独立的极轻量原生桌面小组件宿主，与 Wallpaper Engine 并行协作：
- **完全解耦**：Wallpaper Engine 负责底层动态壁纸，DesktopWidgets 将多张独立透明小卡片稳定叠加在壁纸上方、普通应用窗口下方；任意切换创意工坊壁纸均不影响小组件。
- **零打扰与防掉帧**：全程免管理员权限（无 UAC 弹窗），不进任务栏与 `Alt + Tab`，支持一键锁定防误触与全屏游戏自动休眠，空闲目标内存 40–70 MB、CPU < 0.3%。
- **四大核心小组件**：
  1. 系统硬件监控（CPU / GPU 占用率、GPU 温度 [免提权支持范围]、内存、实时网速）
  2. 音乐播放信息与媒体控制（Windows 原生 SMTC）
  3. 无线设备剩余电量（多协议可插拔管线：蓝牙 PnP/BLE + 无线手柄 + 罗技 2.4G HID++ 2.0 + 通用 HID）
  4. 天气与自定义 API 信息卡片（Open-Meteo 免 Key 天气 + 多实例自定义 JSON API 映射卡片）

---

## 2. 总体架构与模块划分

解决方案采用单进程、清晰分层的多项目结构（`Core` 与 `Tests` 目标框架为 `net10.0`，`Win32` 与 `App` 目标框架为 `net10.0-windows10.0.22621.0`）：

```text
DesktopWidgets.sln
├── src/
│   ├── DesktopWidgets.Core/     # 纯逻辑与领域模型（零 WPF/Win32 强耦合，便于单元测试）
│   ├── DesktopWidgets.Win32/    # Win32/WinRT 原生能力与各硬件/蓝牙/HID/媒体采集器实现
│   └── DesktopWidgets.App/      # WPF 透明卡片窗口、托盘管理器、设置界面与玻璃拟态主题
└── tests/
    └── DesktopWidgets.Tests/    # xUnit 单元测试（纯算法、报文解析、聚合去重、JSON 路径、配置容错）
```

### 各模块职责与边界

| 模块 | 核心职责 | 对外接口 / 依赖方向 |
| :--- | :--- | :--- |
| `DesktopWidgets.Core` | 配置模型与序列化、数据契约、网速与 CPU 差分计算、无线电量聚合去重、HID++ / DualSense 报文纯解析、JSONPath 提取器、多屏坐标钳位、全屏自适应轮询调度器、Open-Meteo 天气与通用 HTTP 客户端 | 仅依赖 .NET BCL，不依赖 WPF 或 Win32 |
| `DesktopWidgets.Win32` | 窗口置底与 `Win + D` 保活、点击穿透、DWM 圆角/亚克力背景、全屏游戏检测、当前用户开机自启、系统指标采集（`GetSystemTimes` / `GlobalMemoryStatusEx` / `NetworkInterface` / NVML / PDH GPU）、SMTC 媒体、蓝牙 PnP / BLE GATT / Gamepad / 罗技 HID++ / 通用 HID 采集器 | 依赖 `DesktopWidgets.Core` |
| `DesktopWidgets.App` | 无主窗体托盘驻留宿主、`WidgetManager` 生命周期协调、各独立透明卡片窗口与 ViewModel、轻量设置窗口、主题与热重载 | 依赖 `DesktopWidgets.Core` 与 `DesktopWidgets.Win32` |
| `DesktopWidgets.Tests` | 覆盖 Core 纯逻辑与协议帧解析的自动化测试 | 依赖 `DesktopWidgets.Core` |

---

## 3. Win11 桌面置底、交互与防掉帧设计

### 3.1 窗口层级（Z-Order）与 `Win + D` 保活
- **窗口样式与真毛玻璃合成**：每张小组件卡片均为独立 WPF `Window`：`WindowStyle="None"`、`ResizeMode="NoResize"`、`ShowInTaskbar="False"`、`Background="Transparent"`，配合 `WindowChrome(GlassFrameThickness=-1, CaptionHeight=0, ResizeBorderThickness=0)` 开启 DWM 全客户区透明合成；通过 `DwmSetWindowAttribute` 启用 Win11 原生圆角（`DWMWA_WINDOW_CORNER_PREFERENCE = DWMWCP_ROUND`）并控制细边框颜色（`DWMWA_BORDER_COLOR`）。
  - 启用模糊时调用 `SetWindowCompositionAttribute(ACCENT_ENABLE_ACRYLICBLURBEHIND)`，使卡片即使处于**非焦点置底状态**仍保持真实动态壁纸高斯模糊（避免 `DWMWA_SYSTEMBACKDROP_TYPE` 失焦变纯灰块的问题）；拖拽期间临时切换为轻量化合成状态以避免 Win11 Acrylic 拖拽掉帧，松手立即恢复。
  - 关闭模糊时无需重建窗口，直接切换为 `ACCENT_DISABLED` + WPF 半透明纯玻璃底。
- **隐身与强制置底**：窗口句柄创建后通过 `SetWindowLongPtr` 附加 `WS_EX_TOOLWINDOW` 并移除 `WS_EX_APPWINDOW`，彻底隐藏出任务栏与 `Alt + Tab`；通过 `HwndSource.AddHook` 拦截 `WM_WINDOWPOSCHANGING (0x0046)`，将 `WINDOWPOS.hwndInsertAfter` 强制覆写为 `HWND_BOTTOM`。无论用户点击卡片还是切换其他软件，卡片始终压在所有常规应用窗口下方。
- **`Win + D` 防消失（兼容 Win11 24H2 / 25H2）**：
  - 不采用旧式 `SetParent` 硬挂到顶层 `WorkerW`（在 Win11 24H2/25H2 Raised Desktop 架构中易与 Wallpaper Engine 冲突且导致高 DPI 坐标漂移和按钮失灵）。
  - 采用非侵入式保活守卫（`DesktopPinGuard`）：通过 `SetWinEventHook` 监听 `EVENT_SYSTEM_FOREGROUND (0x0003)` 与 `EVENT_SYSTEM_MINIMIZESTART (0x0016)`。一旦检测到桌面窗口（`Progman` / `WorkerW`）获得焦点或系统试图批量最小化窗口，立即以 `SW_SHOWNOACTIVATE` + `SetWindowPos(..., HWND_BOTTOM, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE)` 将所有启用的卡片无感拉回可见并压回底层。
- **完全兼容「隐藏桌面图标」**：由于小组件是独立的置底顶层窗口，**不挂靠在 `SHELLDLL_DefView`（桌面图标层）内部**，也不依赖其可见状态；Windows 关闭「显示桌面图标」时仅隐藏 `SysListView32` 图标列表，**完全不会隐藏小组件**，反而能让桌面更纯净、避免图标与卡片冲突。

### 3.2 编辑模式与锁定模式
- **编辑模式（首次启动默认开启，方便立即排版）**：卡片显示 1px 强调色微亮边框，按住卡片任意空白区域即可拖拽移动；拖拽时提供**同宽边缘磁吸对齐**（自动吸附到其他卡片的左右边与 `12px` 标准纵向间距，轻松排成整齐一列）；松手时经 `WindowBoundsClamper` 校验并写入配置（多显示器换屏或断开副屏时自动钳位回主屏安全可见区域）。
- **锁定模式**（托盘一键切换）：禁用拖拽与边框提示；对于纯展示卡片（硬件监控、无线电量、天气、自定义 API），默认附加 `WS_EX_TRANSPARENT` 实现鼠标完全穿透；媒体控制卡片默认保持 `WS_EX_TRANSPARENT` 关闭，以保留上一首/播放暂停/下一首按钮点击能力（用户可在设置里按卡片单独切换穿透行为）。

### 3.3 全屏游戏自动休眠
- `FullscreenDetector` 每 2 秒执行一次零提权检测：
  1. 调用 `SHQueryUserNotificationState`，若返回 `QUNS_RUNNING_D3D_FULL_SCREEN`、`QUNS_BUSY` 或 `QUNS_PRESENTATION_MODE` 则直接判定为全屏；
  2. 补充检查当前前台窗口（排除 `Progman`、`WorkerW`、`Shell_TrayWnd` 及本进程）矩形是否完全覆盖所在显示器边界。
- 命中全屏时，`AdaptivePollingScheduler` 发出休眠信号：暂停 1 秒级硬件轮询与媒体进度条定时器，冻结 UI 重绘；退出全屏后立刻恢复。

---

## 4. 四大核心小组件数据采集与容错设计

### 4.1 系统硬件监控（1 秒刷新，免提权）
- **CPU 总占用率**：调用 `GetSystemTimes` 比较连续两次采样间隔内的 Idle / Kernel / User 时间差，由纯函数 `CpuUsageCalculator` 计算百分比（启动快、无性能计数器损坏问题）。
- **内存占用**：调用 `GlobalMemoryStatusEx`，计算已用 GB、总容量 GB 与百分比。
- **实时网速**：枚举 `NetworkInterface.GetAllNetworkInterfaces()`，过滤 Loopback、Tunnel、未连接及常见虚拟适配器，汇总有效物理网卡收发字节增量，换算 `B/s` / `KB/s` / `MB/s` 并做指数移动平均平滑。
- **GPU 占用率与 GPU 温度（多级回退）**：
  - **优先（NVIDIA）**：动态 `NativeLibrary.TryLoad("nvml.dll")`（系统显卡驱动自带，免管理员权限），调用 `nvmlDeviceGetUtilizationRates`、`nvmlDeviceGetMemoryInfo`、`nvmlDeviceGetTemperature` 读取 GPU 占用、显存与核心温度。
  - **通用回退（AMD / Intel / 核显）**：通过 Windows 原生 PDH `GPU Engine`（汇总 3D 引擎利用峰值）与 `GPU Adapter Memory` 读取占用与显存；取不到温度时 `GpuTemperatureCelsius` 为 `null`，界面自动隐藏温度角标。

### 4.2 音乐播放信息与媒体控制（事件驱动）
- 通过 WinRT `GlobalSystemMediaTransportControlsSessionManager.RequestAsync()` 接入系统统一媒体控制（SMTC），兼容网易云音乐、QQ 音乐、Spotify、Apple Music、Chrome/Edge 网页播放等。
- 订阅 `CurrentSessionChanged`、`MediaPropertiesChanged`、`PlaybackInfoChanged`、`TimelinePropertiesChanged` 事件驱动更新，避免高频轮询。
- 专辑封面从 `IRandomAccessStreamReference` 异步读取并通过 `BitmapImage.DecodePixelWidth = 128` 限幅解码并 `Freeze()`，严控内存。
- 控制按钮调用 `TrySkipPreviousAsync`、`TryTogglePlayPauseAsync`、`TrySkipNextAsync`。
- 支持配置 `HideWhenIdle`：无活跃媒体会话时可自动淡出隐藏或显示极简待机占位。

### 4.3 无线设备剩余电量（可扩展 `IBatteryProvider` 管线）
定义统一模型 `WirelessDeviceBattery(DeviceId, Name, Category, Percentage, IsCharging, SourceProvider, LastUpdatedUtc)`，每 30 秒并行采集一次，并在监听到系统 `WM_DEVICECHANGE`（USB/蓝牙插拔）时节流触发立即刷新：

1. **`BluetoothPnpBatteryProvider`**（蓝牙主力）：利用 Win32 `CfgMgr32` 枚举已存在且在线的蓝牙 PnP 设备节点（`CM_GET_DEVICE_INTERFACE_LIST_PRESENT` / `CM_LOCATE_DEVNODE_NORMAL`），读取 `DEVPKEY_Bluetooth_Battery`（`{104EA319-6EE2-4701-BD47-8DDBF425BBE5}, 2`）及友好名称、设备类别，剔除已断开的历史设备。
2. **`BleGattBatteryProvider`**（BLE 补充）：针对已连接但未上报 PnP 属性的 BLE 设备，使用 WinRT `BluetoothLEDevice` 查询标准 Battery Service（`0x180F` / Characteristic `0x2A19`），并带超时保护。
3. **`GamepadBatteryProvider`**（无线手柄）：
   - Xbox 无线手柄（蓝牙 / 2.4G 适配器）：通过 `Windows.Gaming.Input.Gamepad.TryGetBatteryReport()` 与 `XInputGetBatteryInformation` 互备读取；
   - DualSense / DualShock 4：在蓝牙 PnP 未上报时，通过只读 HID 报告解析电量字段与充电标志。
4. **`LogitechHidppBatteryProvider`**（罗技 2.4G Unifying / Bolt / Lightspeed）：通过只读 HID 通信发送 **HID++ 2.0** 协议查询（按优先级探测 `0x1004` Unified Battery、`0x1000` Battery Status、`0x1001` Battery Voltage），直接获取百分比与充电状态，无需安装 G HUB。
5. **`GenericHidBatteryProvider`**（通用 2.4G HID 兜底）：读取声明了标准 HID Power/Battery Usage Page 的无线外设电量。

**聚合与诊断**：
- `BatteryAggregator` 按优先级 `LogitechHidpp > Gamepad > BluetoothPnp > BleGatt > GenericHid` 对相同硬件 ID / 规范化名称去重合并。
- 设置界面提供**无线设备诊断页**，展示各 Provider 原始发现结果及当前系统无线 HID 设备的 VID/PID，并支持对设备重命名或隐藏。
- 对未公开私有协议且不上报标准 HID 电量的少数 2.4G 接收器，界面保持静默不报错，后续可按单型号快速追加新的 `IBatteryProvider`。

### 4.4 天气与自定义 API 卡片（联网缓存 + 容错）
- **天气卡片（`OpenMeteoWeatherProvider`）**：
  - 使用免 API Key 的 Open-Meteo Geocoding API（城市名检索经纬度，首次默认城市为 `Shanghai`，可在设置页一键搜索切换任意城市）与 Forecast API（当前温度、体感温度、湿度、WMO 天气码转中文描述与图标、今日高低温、未来 4 个整点预报）。
  - 默认每 20 分钟刷新一次。
- **自定义 API 信息卡片（`CustomApiClient` + `JsonPathExtractor`）**：
  - 支持用户配置 1 张或多张独立自定义卡片，每张卡片配置：标题、GET URL、可选请求头、刷新秒数（下限 10 秒）以及字段映射列表（标签 + JSON 点路径/数组下标如 `data.rates[0].value` + 前缀/后缀）。
  - 内置 `JsonPathExtractor` 使用 `System.Text.Json.JsonDocument` 安全提取字符串/数值/布尔值，缺字段时显示 `--` 而不抛异常。
- **网络容错**：单次请求超时 5 秒，失败后保留上次成功缓存数据并在卡片角落显示微弱琥珀色离线指示点，按指数退避重试，绝不弹窗打断用户。

---

## 5. 视觉设计、配置管理与托盘交互

### 5.1 视觉规范（已升级为 Apple HIG Layout × Dark Smoked Liquid Glass）

> **注意**：以下为 V1 初版草稿说明；现行强制视觉与布局统一标准（`24px` 同心超圆角、`12px` 四边等距与 `12px` 内槽、4pt 网格、去盒化发丝分组、渐进式披露、独立伴生浮层与微交互规范）请一律参照 [docs/design-system.md](../../design-system.md) 及 [Apple Human Interface Guidelines — Layout](https://developer.apple.com/design/human-interface-guidelines/layout)。

- **两套内置主题**：
  - **深烟灰玻璃（DarkFrost，默认）**：半透明暗底（默认不透明度 `0.62`，用户可在 `0.00–0.90` 间连续调节）+ `1px` 内高光描边（`#24FFFFFF`）+ Win11 原生圆角 + 轻微文字阴影，保证亮/暗动态壁纸下文字均清晰可读；默认开启实时 Acrylic 背景模糊并可一键关闭。
  - **浅色霜白（LightFrost）**：适配纯浅色/极简壁纸。
- **防抖排版**：界面字体使用 `Segoe UI Variable` / `Microsoft YaHei UI`，所有动态数字启用 OpenType 等宽数字（`Typography.NumeralAlignment="Tabular"`），刷新时不产生水平抖动。
- **统一宽度与默认纵向列排版**：
  - 所有小组件卡片统一采用相同的全局宽度 **`CardWidth`（默认 `280px`，可在设置中 `240px–360px` 统一调节）**，保证纵向堆叠时左右边缘严格齐平、观感利落。
  - 首次启动或“重置布局”时，卡片默认沿主屏右侧边缘纵向整齐排列（距右/上边缘 `20px`，卡片间统一垂直间距 `12px`），同时每个卡片依然可独立拖拽拆分到任意位置。
  - 各卡片高度保持紧凑：
    - 硬件监控卡：`280 × 154`（CPU/GPU 双列指标 + 温度角标 + 内存条 + 实时下载/上传网速）
    - 媒体控制卡：`280 × 96`（左侧 `60×60` 圆角封面 + 右侧歌名/歌手/细进度条/三枚控制按钮）
    - 无线电量卡：`280 × 自适应高度`（单行设备项：品类矢量图标 + 短名 + 细进度条 + 百分比 + 充电标记，≤20% 低电高亮）
    - 天气卡：`280 × 146`（当前大号温度与图标 + 城市/体感/湿度 + 底部 4 时段横向简报）
    - 自定义 API 卡：`280 × 自适应高度`（标题栏 + 状态点 + 键值对列表）

### 5.2 配置持久化与托盘控制
- **配置路径**：若程序同目录存在 `config.json` 则优先启用便携模式，否则读写 `%AppData%\DesktopWidgets\config.json`；配置损坏时自动备份为 `config.json.bak` 并以默认配置恢复。
- **日志路径**：`%AppData%\DesktopWidgets\logs\app.log`（滚动单文件上限 2 MB，记录采集降级与异常，不弹出报错窗）。
- **系统托盘菜单**：
  - 锁定 / 解锁卡片布局（单击托盘图标或菜单首项快速切换）
  - 单个卡片显隐勾选子菜单
  - 立即刷新全部数据
  - 打开设置窗口（4 个标签页：外观与通用、天气与自定义 API、无线设备诊断、卡片布局）
  - 重置所有卡片到主屏默认位置
  - 退出程序
- **开机自启**：写入 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`，零管理员权限。

---

## 6. 测试与验收计划

### 6.1 自动化单元测试（`DesktopWidgets.Tests`）
1. `CpuUsageCalculator` 与 `NetworkSpeedFormatter`：正常差分、计数器回绕/零间隔保护、单位阶梯换算与平滑滤波。
2. `BatteryAggregator` 与协议解析器：多 Provider 优先级合并与去重、离线设备过滤、低电量边界判定、HID++ 2.0 报文（`0x1004`/`0x1000`/`0x1001`）与 DualSense HID 电量报文解析测试。
3. `JsonPathExtractor`：嵌套对象、数组索引、缺字段/类型异常容错、自定义前后缀拼接。
4. `WindowBoundsClamper`、`SnapAlignmentCalculator` 与 `ConfigStore`：多显示器越界钳位、同宽纵向磁吸对齐计算、坏 JSON 备份与默认值回退。
5. `AdaptivePollingScheduler`：进入/退出全屏休眠状态切换及事件通知验证。

### 6.2 本机真机集成验收（Windows 11 25H2）
1. `dotnet test` 全量通过，`dotnet build` / 发布零错误。
2. 启动后 4 张透明卡片正常显示在壁纸上方，不出现在任务栏与 `Alt + Tab`。
3. 实测连续按 `Win + D`（显示桌面/恢复桌面）：卡片不消失、不闪烁错位。
4. 点击普通窗口与卡片：卡片始终压在所有常规应用下方，不会浮到浏览器/编辑器前面。
5. 切换锁定/编辑模式：编辑模式拖拽丝滑并记住重启后的位置；锁定模式纯展示卡片鼠标完全穿透，媒体卡片按钮正常切歌/暂停。
6. 核对本机真实数据：CPU/内存/网速/GPU 占用与温度（若支持）、媒体播放联动、实际蓝牙/无线设备电量读取及诊断面板输出、天气与自定义 API 抓取与断网缓存。
7. 核对任务管理器资源占用：空闲时内存与 CPU 保持轻量，全屏窗口下采集自动暂停。
