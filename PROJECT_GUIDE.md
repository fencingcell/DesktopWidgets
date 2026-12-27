# DesktopWidgets 项目标准、实现原理与新小组件开发指南

> 本文档沉淀了 **DesktopWidgets**（Windows 11 + Wallpaper Engine 叠加液态玻璃小组件套件）的工程标准、核心架构决策、真机避坑记录，以及后续扩展新小组件（或新无线设备电量协议）的标准步骤与代码模板。

---

## 一、项目标准与工程规范

### 1.1 目录与分层标准（强边界、零循环依赖）

项目采用 `.NET 10` 单进程、四项目分层架构：

```text
DesktopWidgets.sln
├── src/
│   ├── DesktopWidgets.Core/      # net10.0 —— 纯逻辑、模型、接口、算法、网络客户端（零 WPF/Win32 依赖）
│   ├── DesktopWidgets.Win32/     # net10.0-windows10.0.22621.0 —— Win32/WinRT 底层集成、HLSL 编译、硬件/蓝牙/HID/SMTC 采集
│   └── DesktopWidgets.App/       # net10.0-windows10.0.22621.0 —— WPF 液态玻璃卡片、托盘管理、设置窗、调度协调
├── tests/
│   └── DesktopWidgets.Tests/     # net10.0 —— xUnit 单元测试（仅测 Core 纯逻辑与协议解析）
├── docs/superpowers/
│   ├── specs/                    # 设计规格文档
│   └── plans/                    # 实施计划文档
├── start-widgets.bat             # 一键启动脚本（无构建产物时自动编译 Release）
├── README.md                     # 使用说明
└── PROJECT_GUIDE.md              # 本文档（项目标准与二次开发手册）
```

**强约束红线**：
1. **`Core` 层绝对禁止引入 WPF、WinForms 或 Win32 P/Invoke**：所有算法、协议帧解析、JSON 提取、布局碰撞计算、全屏判定规则必须下沉到 `Core` 并配套 xUnit 单元测试。
2. **全程零管理员权限（免 UAC）**：应用清单强制 `level="asInvoker"`；开机自启仅写当前用户注册表 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`；不依赖需要内核提权的驱动。
3. **零崩溃弹窗**：所有 Provider、网络请求、COM/WinRT 调用均本地捕获并降级，异常写入滚动日志 `%AppData%\DesktopWidgets\logs\app.log`（超过 2 MB 自动轮转 `.old`；若 `%AppData%` 不可写自动回退便携目录 `.\logs\app.log`）。
4. **配置容错与平滑升级**：配置保存于 `%AppData%\DesktopWidgets\config.json`（若 `.exe` 同目录存在 `config.json` 自动切换便携模式）。采用先写 `.tmp` 再原子替换策略；遇到损坏 JSON 自动备份为 `.bak` 并恢复默认；默认参数结构性变更时递增 `GeneralConfig.CurrentConfigVersion` 完成旧配置无感迁移。
5. **代码质量门槛**：每次提交必须满足 `dotnet build DesktopWidgets.sln -c Release -m:1` **0 警告 0 错误**，且 `dotnet test tests\DesktopWidgets.Tests\DesktopWidgets.Tests.csproj -c Release` **100% 通过**。

---

### 1.2 视觉与交互设计标准（Dark Smoked Liquid Glass）

所有小组件卡片必须严格遵守统一视觉规范，保证在深色/暗系 Wallpaper Engine 动态壁纸上融为一体：

| 规范项 | 标准值 / 要求 | 对应源码 |
| :--- | :--- | :--- |
| **统一卡片宽度** | 共享全局 `CardWidth`（默认 `280px`，设置可调 `240–360px`），禁止各卡片自定义不同宽度导致纵列参差 | `GeneralConfig.CardWidth`、`WidgetWindowBase` |
| **默认排版与间距** | 首次启动沿主屏右侧边缘（边距 `20px`）纵向齐平排列，卡片间统一 `12px` 垂直间距 | `SnapAlignmentCalculator` |
| **动态高度避让** | 卡片高度变化时，同列下方卡片自动平滑弹开（`240ms BackEase`），变矮后自动回拢至原位 | `VerticalCollisionResolver`、`WidgetManager.OnWidgetHeightChanged` |
| **玻璃渲染模式** | 默认 `CrystalLiquid`（`20px` SDF 超圆角 + GPU HLSL 斯涅尔折射 + RGB 色散 + 暗烟熏衰减 `×0.74` + 柔和菲涅尔边缘） | `LiquidGlassLensEffect.cs`、`DesktopWindowHost.cs` |
| **物理动效与休眠** | 鼠标悬停/移动/按压由 `DampedSpring` 阻尼弹簧驱动；静止平衡后自动解绑 `CompositionTarget.Rendering` 实现 **0% 空闲 CPU** | `SpringPhysics.cs`、`WidgetWindowBase.cs` |
| **锐利文字排版** | **禁止**在 `≤12px` 正文/标签上挂 `DropShadowEffect`（会破坏像素对齐导致发糊）；统一 `Tabular` 等宽数字防刷新抖动 + `TextFormattingMode="Display"`；`DropShadowEffect` 仅限 `≥22px` 大号主数字 | `GlassTheme.xaml` |
| **色彩体系** | 深烟熏内凹槽（`InnerPillBrush` `#34080B12`）+ 柔和银白主字（`#E2E8F2`）+ 副字（`#B4C0D4`），克制高光不抢壁纸风头 | `ThemeManager.cs` |
| **矢量图标优先** | 避免依赖易退化为黑白线框的 Unicode Emoji（如 `☀`），统一使用 WPF `<Path>` / `<Canvas>` 矢量图标或 Fluent Icons | `WeatherIconView.xaml`、`MediaWidget.xaml` |

---

## 二、核心技术是如何做出来的（架构与实机避坑总结）

这部分记录了本机 **Windows 11 25H2（Build 26200）+ Wallpaper Engine + RTX 5060 Laptop GPU** 上验证过的核心机制与踩过的真机坑，后续维护务必保留这些设计：

### 2.1 Win11 置底、`Win + D` 保活与隐藏桌面图标兼容
- **为什么不把窗口 `SetParent` 塞进 `WorkerW` / `Progman`？**
  Windows 11 24H2/25H2 重构了桌面合成架构（Raised Desktop），硬挂 `SetParent` 极易与 Wallpaper Engine 抢层、破坏高 DPI 坐标并丢失按钮点击事件。
- **本项目的正确做法**（`DesktopWindowHost.cs` + `DesktopPinGuard.cs`）：
  1. 窗口设为无边框 + `WS_EX_TOOLWINDOW`（移除 `WS_EX_APPWINDOW`），彻底隐藏出任务栏和 `Alt + Tab`；
  2. 拦截 `WM_WINDOWPOSCHANGING (0x0046)` 强制覆写 `hwndInsertAfter = HWND_BOTTOM`，确保点击交互时绝不会浮到浏览器/游戏前面；
  3. 用 `SetWinEventHook` 监听 `EVENT_SYSTEM_FOREGROUND`（当 `Progman` / `WorkerW` 获焦）和 `EVENT_SYSTEM_MINIMIZESTART`，在按下 `Win + D` 时以 `SW_SHOWNOACTIVATE` 瞬间恢复可见并重新压底；
  4. 由于小组件独立于桌面图标层（`SHELLDLL_DefView`），**关闭 Windows「显示桌面图标」完全不会影响小组件**。

### 2.2 原生 GPU HLSL 液态玻璃透镜（免 fxc.exe、零递归黑屏）
- **运行时编译着色器**（`HlslShaderCompiler.cs`）：调用 Windows 原生内置的 `C:\Windows\System32\d3dcompiler_47.dll` 的 `D3DCompile` 在启动时将 HLSL 编译为 `ps_3_0` 字节码（约 4 KB，耗时 < 5 ms）交给 WPF `PixelShader`。
- **零递归底层壁纸采样**（`DesktopBackdropCapturer.cs` + `DesktopBackdropService.cs`）：
  - 直接定位底层渲染壁纸的 `WorkerW` / Wallpaper Engine 窗口，通过 `PrintWindow(..., PW_RENDERFULLCONTENT = 2)` 抓取到一张全局共享的 `WriteableBitmap`（不含小组件自身，彻底避免递归套娃与闪烁）；
  - 若目标窗口返回纯黑（如受保护渲染），自动回退静态系统壁纸文件；
  - 所有卡片共享同一份纹理，只按自身物理像素坐标 + `26px` 外扩边距计算 `ImageBrush.Viewbox`（让边缘折射可以采到卡片外侧真实像素，无边界拉丝）。
  - 自适应采样率：悬停/拖拽时 ~15 FPS，空闲 ~8 FPS，全屏游戏时 **0 FPS**。

### 2.3 系统硬件监控稳定 1 秒节拍与防全屏误判
- **避坑 1（笔记本独显 NVML 阻塞）**：RTX 5060 Laptop GPU 在 Optimus 休眠/唤醒切换时 `nvml.dll` 调用偶发耗时 > 1s。因此将 GPU 轮询拆到独立后台 `PeriodicTimer(1250ms)`，主循环 `PeriodicTimer(1s)` 仅做 `< 0.5ms` 的 `GetSystemTimes` + `GlobalMemoryStatusEx` + 缓存活跃物理网卡统计，并以 `DispatcherPriority.Normal` 刷新 UI，彻底消除时快时慢。
- **避坑 2（`QUNS_BUSY` 导致关窗口后停更）**：在 Wallpaper Engine 运行或专注助手开启时，空桌面/任务栏常返回 `SHQueryUserNotificationState == QUNS_BUSY (2)`。`FullscreenRules.cs` 明确忽略 `QUNS_BUSY`，放行 `explorer / wallpaper64 / wallpaper32 / Shell_TrayWnd / Progman / WorkerW`，仅对真正的 `QUNS_RUNNING_D3D_FULL_SCREEN (3)` 或前台第三方窗口完全覆盖 `rcMonitor`（含任务栏）时进入全屏休眠。

### 2.4 多协议无线设备电量与 HID 封送避坑
- **避坑 1（蓝牙电量在 `System` 类 `Hands-Free AG` 节点上）**：蓝牙设备（如 Sony WH-1000XM5）的连接状态挂在 `BTHENUM\DEV_*` 节点的 `DEVPKEY_Device_IsConnected`，而电量 `DEVPKEY_Bluetooth_Battery` 挂在同 `ContainerId` 下的 `Hands-Free AG` 节点上。`BluetoothPnpBatteryProvider.cs` 使用纯 Win32 `CfgMgr32` 双通扫描按 `ContainerId` 关联，完全不依赖易报错的 WinRT AQS 语法。
- **避坑 2（HID 字符串 P/Invoke 封送）**：`HidD_GetProductString` 必须使用 blittable `byte[]` 再按 `Encoding.Unicode` 解码（未标 `[Out]` 的 `char[]` 不会把结果回写给托管数组）。
- **已内置 6 路 Provider 优先级**：`LogitechHidpp (100)` > `AtkVxe24G (95)` > `Gamepad (80)` > `BluetoothPnp (60)` > `BleGatt (40)` > `GenericHid (20)`，经 `BatteryAggregator` 自动去重、过滤离线设备、应用自定义短别名与隐藏列表。

### 2.5 SMTC 媒体封面抓取与自动裁切
- `SmtcMediaProvider.cs` 支持 4 MB 完整流读取，取消“同 `trackKey` 跳过封面重读”，并在切歌 `650ms` 后静默复查一次以兼容网易云/QQ音乐等异步下发封面的播放器。
- `AlbumArtCropper.cs` 在 BGRA32 像素层自动检测并裁掉播放器自带的低饱和度中性白/灰/黑留白边（保护彩色封面不被误切），居中裁为 1:1 后以 `Border(CornerRadius=12)` + `ImageBrush` 实现真圆角渲染，并提取专辑主色供玻璃内环境辉光使用。

---

## 三、后续如何创造新的小组件（3 种扩展路线）

根据需求复杂度，推荐按从简到繁选择以下 3 种方式之一：

---

### 路线 A：零代码新增（自定义 JSON API 信息卡片）

适合**展示任意 HTTP GET JSON 数据**（如股票/币价、服务器在线状态、GitHub Stars、家庭 NAS 温度、快递/待办接口等）：
1. 双击右下角托盘图标 → 切到 **「天气与自定义 API」** 标签页；
2. 点击 **「+ 新增卡片」**，填写标题、GET URL、刷新秒数（≥ 10 秒）与可选请求头；
3. 在字段映射框按每行 `标签 | JsonPath | 前缀 | 后缀` 填写（支持点路径与数组下标，如 `BTC | data.items[0].price | $ | USD`）；
4. 点击 **「测试解析」** 预览结果无误后，点 **「保存并立即生效」**，系统会自动生成一张同宽液态玻璃卡片。

---

### 路线 B：扩展新的 2.4G / 蓝牙无线设备电量协议（实现 `IBatteryProvider`）

如果新买了某品牌 2.4G 无线鼠标/键盘/耳机想接入电量卡片：

1. **查看设备 VID/PID 与 UsagePage**：双击托盘 →「无线设备诊断」→「立即扫描本机无线设备」，记下该设备的 `VID:PID` 和 `UsagePage`。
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

以新增一个 **「倒计时 / 番茄钟卡片（`PomodoroWidget`）」** 为例，完整只需 6 步，**天然自动继承 GPU 液态折射、弹簧光影、统一宽度、磁吸对齐、纵向自动弹开与 `Win + D` 保活**：

#### 第 1 步：在 `Core` 添加配置与纯逻辑（先写测试）
1. 在 `src/DesktopWidgets.Core/Config/AppConfig.cs` 添加位置配置和业务配置：
   ```csharp
   public WidgetPlacement PomodoroWidget { get; set; } = new() { Enabled = true, ClickThroughWhenLocked = false };
   ```
   并在 `AppConfig.Normalize()` 中确保非空与合法默认值。
2. 若有状态计算/格式化逻辑，新建 `src/DesktopWidgets.Core/Services/PomodoroService.cs`，并在 `tests/DesktopWidgets.Tests/` 编写对应单元测试。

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

            <!-- 卡片内容区（统一 Margin="14,12"） -->
            <StackPanel Margin="14,12">
                <TextBlock Text="专注计时" Style="{StaticResource WidgetTitleStyle}" Margin="0,0,0,8" />

                <!-- 内部数据块统一使用 InnerGlassPillStyle 烟熏凹槽 -->
                <Border Style="{StaticResource InnerGlassPillStyle}" Padding="12,10">
                    <Grid>
                        <TextBlock x:Name="CountdownText"
                                   Text="25:00"
                                   FontSize="26"
                                   Style="{StaticResource PrimaryValueTextStyle}"
                                   VerticalAlignment="Center" />
                        <Button HorizontalAlignment="Right"
                                Style="{StaticResource LiquidCapsuleButtonStyle}"
                                Click="OnToggleTimerClick"
                                ToolTip="开始 / 暂停">
                            <TextBlock x:Name="ToggleGlyph" Text="▶" FontSize="11" />
                        </Button>
                    </Grid>
                </Border>
            </StackPanel>
        </Grid>
    </Border>
</local:WidgetWindowBase>
```

#### 第 3 步：编写卡片后台代码（继承 `WidgetWindowBase`）
新建 `src/DesktopWidgets.App/Views/PomodoroWidget.xaml.cs`：

```csharp
using System.Windows;

namespace DesktopWidgets.App.Views;

public partial class PomodoroWidget : WidgetWindowBase
{
    // 若希望锁定状态下整卡可点击跳转（如打开某应用/网页），改为 true 并重写 OnCardClicked()
    protected override bool HasClickAction => false;

    // 传入全局唯一 WidgetId（不可与 system / media / battery / weather / api:* 冲突）
    public PomodoroWidget() : base("pomodoro")
    {
        InitializeComponent();
    }

    private void OnToggleTimerClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        // 触发业务逻辑
    }
}
```

> **开发注意**：
> - 卡片内任何需要点击的 `<Button>`，基类 `WidgetWindowBase` 已自动识别并放行，不会与拖拽冲突；
> - 如果卡片内容高度会动态增减（例如展开待办列表），无需手动写任何避让代码，`WidgetWindowBase.SizeChanged` 会自动通知 `WidgetManager` 把下方卡片弹开；
> - 如需像媒体卡片那样给 GPU 液态玻璃注入柔和主题辉光，直接调用基类方法 `SetLensAmbientGlow(new RgbColor(r, g, b))`。

#### 第 4 步：在 `WidgetManager.cs` 接入生命周期
打开 `src/DesktopWidgets.App/Services/WidgetManager.cs`，按现有卡片模式在 6 处加上新卡片即可：
1. 字段：`private PomodoroWidget? _pomodoroWidget;`
2. `ReconcileAllWidgets(...)`：根据 `_config.PomodoroWidget.Enabled` 创建（通过 `CreateWidget(() => new PomodoroWidget())`）、应用样式 `ApplyPresentation` 与 `Show()` / `Close()`；
3. `GetAllOpenWidgets()`：非空时 `list.Add(_pomodoroWidget);`；
4. `GetPlacementForWidget(string widgetId)`：`if (widgetId == "pomodoro") return _config.PomodoroWidget;`；
5. `ResetRightStackLayout()`：清空 `_config.PomodoroWidget.Left / Top`；
6. `EstimateDefaultHeight(string widgetId)`：返回默认估算高度（如 `"pomodoro" => 110`）。

#### 第 5 步：在托盘与设置页暴露开关
- **`src/DesktopWidgets.App/Services/TrayController.cs`**：在「显示小组件」子菜单里用 `CreateToggleItem("专注计时", "pomodoro")` 加一项，并在 `SyncState` 同步勾选；在 `WidgetManager.ToggleBuiltInWidget` 加 `case "pomodoro"`。
- **`src/DesktopWidgets.App/Views/SettingsWindow.xaml(.cs)`**：在「卡片与布局」页新增启用勾选与「锁定时完全穿透」勾选，并在 `BindDraftToUi` / `OnSaveClick` 中读写 `_draft.PomodoroWidget`。

#### 第 6 步：构建、测试与验证清单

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
- [ ] 在编辑模式拖拽时能与其他卡片左右齐平磁吸；
- [ ] 按 `Win + D` 显示桌面/恢复桌面时卡片不消失、不浮到普通软件前面；
- [ ] 卡片内容高度变化时，下方卡片自动顺滑弹开与回拢；
- [ ] 检查 `%AppData%\DesktopWidgets\logs\app.log` 无新增 `ERROR` / `WARN`。
