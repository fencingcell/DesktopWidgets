# 中键下拉快速搜索（Pull-Down Spotlight Search）设计规格文档

**日期**：2026-12-30  
**目标项目**：DesktopWidgets（.NET 10 + WPF，Windows 11 Dark Smoked Liquid Glass）  
**权威设计基准**：[docs/design-system.md](../../design-system.md)（Apple HIG Layout × Dark Smoked Liquid Glass）  
**性能优化基准**：[docs/superpowers/plans/2026-12-28-desktop-widgets-performance.md](../plans/2026-12-28-desktop-widgets-performance.md)  
**工程规范**：[PROJECT_GUIDE.md](../../../PROJECT_GUIDE.md) / [AGENTS.md](../../../AGENTS.md)

---

## 1. 产品定位与核心目标

为搭配 Wallpaper Engine 动态壁纸的 DesktopWidgets 提供类似 iOS 主屏下拉唤起 Spotlight 的**轻量级液态玻璃快速搜索**：

- **触发手势**：按住**鼠标中键并向下拖动**，跟手阻尼滑出液态玻璃搜索胶囊；过阈值高亮提示「松手开始搜索」，松开中键即锁定并聚焦输入框；未达阈值或上拉回原位松手则弹性取消。全链路纯观察不拦截任何系统鼠标消息，杜绝桌面蓝框、右键菜单与卡键风险。
- **触发范围**：默认**仅在桌面空白处生效**（天然避开浏览器中键开链接/关标签页与 3D 建模软件视角操作）；设置页提供「允许全局触发（全屏自动禁用）」开关，并支持按进程名排除特定软件。
- **退出机制**：按 `Esc`、点击搜索框外部任意区域（含桌面空白处）、或切换到任意普通/最大化/全屏软件窗口时立即淡出收起。
- **轻量三件套搜索能力（零常驻全盘索引）**：
  1. **本机应用启动**：懒加载扫描开始菜单 `.lnk/.url`、桌面 `.lnk` 与 `shell:AppsFolder`（UWP / 商店应用），支持中英模糊匹配、词首缩写与常用频次衰减加权。
  2. **离线数学计算器**：纯 `Core` 递归下降解析器，支持四则、括号、右结合幂、常用科学函数、常量与全角符号容错，回车一键复制结果。
  3. **网页搜索与网址直达**：支持可配置默认引擎（Bing / Google / 百度 / 自定义模板）、显式短前缀（`g ` / `b ` / `bing ` / `bd ` / `gh ` / `bl `）以及 `http/https` 域名直达。
  4. **可选键盘快捷键备用**：默认关闭（避免抢占已有工具），开启后默认 `Alt + Space`，免 UAC 注册。
- **性能与安全底线**：
  - 未唤出常驻态维持 **≈ 0% CPU / 0% GPU / 0 额外壁纸像素写入 / 0 后台定时扫描**；
  - 全程免管理员权限（`asInvoker`）；
  - 严禁记录用户输入的搜索关键词或计算表达式至磁盘或日志。

---

## 2. 总体架构与模块边界

### 2.1 关键窗口解耦决策
- `SpotlightOverlayWindow` **不继承 `WidgetWindowBase`**。
  - `WidgetWindowBase` 专为桌面常驻卡片服务（`HWND_BOTTOM` 置底、`DesktopPinGuard` `Win+D` 压底、共享 `240–360px` 统一定宽、`VerticalCollisionResolver` 纵向补位、`WidgetOcclusionDetector` 遮挡休眠）。
  - Spotlight 是瞬时唤出的 **`Topmost` 聚焦交互浮层**（宽 `560dp`、可激活接收键盘输入、失焦或 `Esc` 即隐藏、平时不占任何卡片列位）。
- 对 `DesktopBackdropService` 抽象极简接口 **`IBackdropTarget`**（位于 `DesktopWidgets.App/Services/`），仅暴露 `NeedsBackdrop`、`IsBackdropMoving` 与 `GetBackdropSample()`，由 `WidgetWindowBase` 与 `SpotlightOverlayWindow` 共同实现，实现零污染复用 GPU HLSL 折射与 P0 局部区域规划。

### 2.2 四项目职责划分

| 分层 | 新增 / 扩展模块 | 职责说明 |
| :--- | :--- | :--- |
| **`DesktopWidgets.Core`**<br>（零 WPF/Win32/NuGet） | `Search/PullSearchGestureMachine.cs`<br>`Search/ExpressionEvaluator.cs`<br>`Search/AppEntryMatcher.cs`<br>`Search/SearchQueryRouter.cs`<br>`Search/SearchModels.cs`<br>`Search/SearchUsageStore.cs`<br>`Config/AppConfig.cs`<br>`Services/RefreshChanges.cs`<br>`Localization/AppStrings.cs` | • 双键下拉纯状态机、阻尼曲线与滞回判定<br>• 离线数学计算器<br>• 应用模糊匹配评分与频次衰减加权<br>• 引擎前缀、URL 校验与结果路由<br>• `SearchUsageStore` 原子落盘（只存 `AppKey`、次数与时间）<br>• `SearchConfig` 归一化、配置变更隔离与中英双语词条 |
| **`DesktopWidgets.Win32`**<br>（免 UAC） | `Input/MouseChordGestureHook.cs`<br>`Input/GlobalHotkeyService.cs`<br>`Search/WindowsAppCatalogProvider.cs`<br>`Search/ShellIconExtractor.cs`<br>`Interop/NativeMethods.cs`（扩展）<br>`Windowing/DesktopWindowHost.cs`（扩展） | • 独立轻线程运行 `WH_MOUSE_LL`，微秒级非跟踪快路径、桌面空白处/全屏/黑名单判定、`WM_CANCELMODE` 与右键抬起抑止<br>• `RegisterHotKey` 可选全局快捷键<br>• 懒加载枚举开始菜单、桌面与 `FOLDERID_AppsFolder` UWP 应用<br>• 可见结果图标按需抽取（`32×32`）与安全句柄释放 |
| **`DesktopWidgets.App`**<br>（WPF 界面与编排） | `Services/IBackdropTarget.cs`<br>`Services/DesktopBackdropService.cs`（泛化）<br>`Services/SpotlightCoordinator.cs`<br>`Views/SpotlightOverlayWindow.xaml(.cs)`<br>`Services/WidgetManager.cs`<br>`Services/TrayController.cs`<br>`Views/SettingsWindow.xaml(.cs)` | • 编排手势线程、快捷键、全屏/锁屏/息屏联动、懒加载索引与材质切换<br>• 双相单窗液态玻璃浮层（下拉胶囊 → 激活聚焦 + 渐进披露结果槽）<br>• 托盘快捷入口与深色 Fluent 设置页「快速搜索」分组 |
| **`DesktopWidgets.Tests`** | `PullSearchGestureMachineTests.cs`<br>`ExpressionEvaluatorTests.cs`<br>`SearchQueryRouterAndMatcherTests.cs`<br>`SearchUsageStoreTests.cs`<br>`ConfigStoreTests.cs` / `RefreshChangesTests.cs` / `LocalizationTests.cs` | • 覆盖全部纯状态机、数学求值、模糊排序、协议校验、使用频次持久化、旧配置兼容与双语完整性 |

### 2.3 配置模型（`SearchConfig`）
挂在 `AppConfig.Search`，通过 `Normalize()` 补齐默认值，**保持 `GeneralConfig.CurrentConfigVersion = 3` 不递增**，避免重置老用户主题与卡片布局：

| 字段 | 类型 | 默认值 | 说明 |
| :--- | :--- | :--- | :--- |
| `Enabled` | `bool` | `true` | 总开关；关闭时彻底卸载钩子与快捷键并清空图标缓存 |
| `AllowGlobalTrigger` | `bool` | `false` | `false` 仅桌面空白处；`true` 允许普通应用窗口上方触发（全屏与黑名单放行） |
| `TriggerDistancePx` | `int` | `84` | 触发下拉距离逻辑像素（钳位 `48–160`） |
| `DefaultEngine` | `SearchWebEngine` | `Bing` | 枚举：`Bing` / `Google` / `Baidu` / `Custom` |
| `CustomSearchUrlTemplate` | `string` | `""` | 仅接受含 `{query}` 或可安全拼接的 `http://`/`https://` URL |
| `EnableHotkey` | `bool` | `false` | 备用快捷键开关，默认关闭防抢占 |
| `HotkeyGesture` | `string` | `"Alt+Space"` | 可选预设组合键（如 `Alt+Space` / `Ctrl+Alt+Space` / `Win+Alt+Space` 等标准组合） |
| `ExcludedProcesses` | `List<string>` | `[]` | 全局模式排除进程名列表（自动去空格、去 `.exe`、大小写不敏感去重） |

常用频次独立存储于 `%AppData%\DesktopWidgets\search-usage.json`（若处于便携模式则跟随 `config.json` 同目录），写盘走 `.tmp` 原子替换。

---

## 3. 双键下拉手势状态机与 Win32 输入防冲突

### 3.1 `PullSearchGestureMachine`（纯 `Core` 状态机）

```text
Idle ──(首键按下)──► SingleButtonDown ──(≤260ms 且位移≤12dp 内按下另一键 + 允许触发)──► ChordArmed
                                                                                       │
                              ┌──(未过死区松手 / 非向下划动)────────────────────────────┤
                              ▼                                                        ▼ (位移>16dp 且 dy>=|dx|*1.35)
                         Passthrough / Idle                                         Pulling ◄───┐
                                                                                    │  ▲        │ (阻尼进度更新)
                                                                 (rawDy ≥ 阈值)     │  │        │
                                                                                    ▼  │        │
                                                                             ArmedToCommit ─────┘
                                                                        (上拉回退 < 阈值-14dp)
                                                                                    │
                                                                          (任一键先松开)
                                                                                    ▼
                                                                      Commit(打开聚焦) / Cancel(弹性收回)
                                                                                    │
                                                                      (DrainingRelease 等另一键松开/450ms超时)
                                                                                    ▼
                                                                                   Idle
```

核心参数与数学定义（全部基于逻辑像素 `dp`，由 Win32 层按当前显示器 DPI 换算）：
- **成对时间窗**：`ChordWindowMs = 260`；**首键移动容差**：`ChordMoveToleranceDp = 12`。超过即落入 `Passthrough`，绝不劫持正常拖拽或右键手势。
- **起手死区**：`DeadzoneDp = 16`；**向下扇区约束**：`dy > 0 && dy >= Math.Abs(dx) * 1.35`（约 ±36°）。
- **iOS 风格阻尼曲线**：
  - `rawDy = Math.Max(0, dy - DeadzoneDp)`
  - `visualOffsetDp = MaxVisualTravelDp * (1.0 - 1.0 / (1.0 + rawDy / DampingConstantDp))`（`MaxVisualTravelDp = 52`，`DampingConstantDp = 72`）
  - `progress = Math.Clamp(rawDy / triggerDistanceDp, 0.0, 1.4)`
- **滞回防抖**：进入 `ArmedToCommit` 需 `rawDy >= triggerDistanceDp`（默认 `84dp`）；回落取消需 `rawDy < triggerDistanceDp - 14dp`。
- **首键松开即结算 + 残余释放吸收**：进入 `Pulling`/`ArmedToCommit` 后，任一鼠标键先松开立即触发 `Commit` 或 `Cancel`，随后进入 `DrainingRelease`（最长 `450ms` 安全兜底）吸收另一键的抬起事件再回到 `Idle`。

### 3.2 Win32 输入层：`MouseChordGestureHook` 与防冲突机制
1. **独立高优先级 Win32 消息线程**：专用线程运行 `GetMessage` 泵并安装 `WH_MOUSE_LL`，彻底与 WPF UI 渲染线程解耦。
2. **微秒级非跟踪快路径**：`WM_MOUSEMOVE` 先读单个状态字段，非跟踪态直接 `CallNextHookEx` 返回（0 堆分配、0 P/Invoke 窗口查询），不卡 1000Hz–8000Hz 鼠标；下拉中用 `Interlocked` 合并最新坐标快照，按帧投递 UI 线程。
3. **命中范围检查（仅在第二键按下瞬间执行一次）**：
   - 桌面模式：通过 `WindowFromPoint` + `GetAncestor(GA_ROOT)` + 类名/进程名确认位于桌面/壁纸壳层（`Progman`、`WorkerW`、`SHELLDLL_DefView`、隶属于桌面根窗的 `SysListView32`、`wallpaper32`/`wallpaper64`/`webwallpaper32`），且排除自身进程窗口。
   - 全局模式：排除自身进程窗口、排除 `FullscreenDetector.IsFullscreenActive()`（沿用 `FullscreenRules`）以及 `Search.ExcludedProcesses` 命中进程。
   - 始终忽略带 `LLMHF_INJECTED` 标记的合成输入；锁屏、息屏或窗口已打开时强制归位 `Idle`。
4. **彻底消灭桌面蓝框与右键上下文菜单**：
   - 仅当越过 `16dp` 死区正式进入 `Pulling` 时：向最初收到按下消息的 `targetHwnd` 异步投递 `PostMessage(targetHwnd, WM_CANCELMODE, 0, 0)` 中止可能的框选/拖拽捕获；
   - 在 `Pulling` / `ArmedToCommit` / `DrainingRelease` 期间，精准拦截本次手势关联的 `WM_RBUTTONUP`（以及需要配对吸收的 `WM_LBUTTONUP` 与下拉期 `WM_MOUSEMOVE`），确保松手绝不弹出右键菜单。
5. **多屏高 DPI 适配**：通过 `MonitorFromPoint` + `GetDpiForMonitor` 读取触发所在屏幕的真实 DPI 和 `rcWork` 安全区，手势距离与浮层定位均归属当前屏。

---

## 4. Apple HIG 液态玻璃浮层 UI、动效与材质自适应

严格遵循 `docs/design-system.md`：

### 4.1 几何与视觉规范
- **尺寸与落位**：宽 **`560dp`**（若当前屏 `WorkingArea.Width < 640dp` 则钳位为 `WorkingArea.Width - 40dp`），水平居中于当前屏、稳态锚定在工作区顶部下方 **`20%`** 处。
- **同心几何**：
  - 外框：`CardRootBorderStyle`（`CrystalLiquid` 为 `24px`，`SoftBlur`/`HeavyAcrylic` 为 `8px`）+ `LiquidLensSheenBrush` + `TopCausticBrush`；
  - 四边呼吸边距：**`12px`**；
  - 输入槽与结果槽：`InnerGlassPillStyle`（`24 - 12 = 12px` 同心圆角）；
  - 选中行高亮：位于结果槽内四周留 `4px` 间距、圆角 **`8px`**（二次同心 `12 - 4 = 8px`），低饱和 `AccentSoftBrush` + `1px` 强调描边；
  - 微徽章：`MicroBadgeCornerRadius`（`7px`）；结果行分隔线：`1px` `GlassHairlineDividerStyle`。
- **排版与清晰度红线**：全部使用 `Segoe UI Variable / Microsoft YaHei UI` + `TextFormattingMode="Display"`；计算结果数字启用 `Typography.NumeralAlignment="Tabular"`；`≤ 12px` 文本**严禁**挂载 `DropShadowEffect`；长标题与副标题统一 `CharacterEllipsis`。

### 4.2 双相单窗流程
1. **阶段一：下拉预览态（`Pulling` / `ArmedToCommit`）**
   - `ShowActivated="False"` + 临时 `WS_EX_NOACTIVATE` 出现，不抢焦点；
   - 仅显示 `68dp` 紧凑胶囊（放大镜 `<Path>` 矢量图标 + 「继续下拉搜索」/ 达阈值后强调色点亮 + 顶部中心 `GlowLayout` 柔光 + 「松手开始搜索」）；
   - HWND 紧贴胶囊高度，下拉期仅用 `SetWindowPos(SWP_NOACTIVATE | SWP_NOSIZE | SWP_NOZORDER)` 平滑移动 `Top`（零布局重排、无 Acrylic 透明边距灰框）；
   - 取消松手：`160ms CubicEase(EaseIn)` 淡出并立刻 `Visibility = Visibility.Hidden`。
2. **阶段二：激活聚焦态（`Active`）**
   - 松手确认或快捷键唤出：移除 `WS_EX_NOACTIVATE`、激活窗口并聚焦 `TextBox`、平滑归位至稳态锚点；
   - **空输入态保持纯粹单栏**（克制无噪音）；
   - 输入非空且存在结果时，以 `AnimateDisclosureReveal`（`210ms` 淡入 + `-6 → 0px` 轻滑）向下披露**单一连续结果槽**（`MaxHeight = 336dp` + 细滚动条，最多展示 6 可见行、末尾零多余底边距）；
   - 键鼠操作：`↑`/`↓` 循环切换、`Enter` 执行（计算结果复制到剪贴板并轻提示「已复制」后收起）、`Esc` 一键关闭、稳态下 `Deactivated` `130ms` 淡出收起。

### 4.3 方案 A 场景自适应玻璃材质
- **桌面触发 + `CrystalLiquid`**：挂载 `LiquidGlassLensEffect`，通过 `IBackdropTarget` 接入 `DesktopBackdropService`；下拉期自动复用瞬态 `_moving` 帧实现每帧实时折射，稳定 `250ms` 后落回 `BackdropRegionPlanner` 紧凑局部条带；收起瞬间摘除注册。
- **全局触发覆于普通窗口上方 / 或 `SoftBlur` / `HeavyAcrylic` 模式**：自动关闭 `LiquidGlassLensEffect` 且**不请求壁纸捕获**，改用 Win11 原生 `DesktopWindowHost.ApplyBackdrop`（下拉滑移期 `SoftBlur` 防掉帧，稳态切深烟熏 `HeavyAcrylic` / `SoftBlur`），折射下方真实应用窗口。
- 全量兼容 `LiquidGlass` / `DarkFrost` / `LightFrost` 三主题与 `ZhCN` / `EnUS` 实时热切换。

---

## 5. 轻量三件套搜索管线

### 5.1 查询路由优先级（`SearchQueryRouter`，`Core`）
输入实时内存匹配（`< 2ms`），最多输出 **8 条**结果：
1. **显式引擎前缀**（不区分大小写，前缀 + 空格 + 查询词）：`g `（Google）、`b ` / `bing `（Bing）、`bd `（百度）、`gh `（GitHub）、`bl `（B站）。命中时输入栏右侧微徽章切换对应引擎名，首行直达搜索。
2. **离线数学计算器（`ExpressionEvaluator`）**：支持 `+ - * / % ^`（右结合）、括号、一元正负号、`sqrt/abs/round/floor/ceil/sin/cos/tan/ln/log10`、`pi/e` 及中文全角符号（`＋ － × ÷ （ ）`）。纯数字不触发；规整浮点尾差（如 `0.1 + 0.2 = 0.3`）；拦截除零/`NaN`/`Infinity`、长度 `> 256`、递归深度 `> 64`。
3. **本机应用匹配（`WindowsAppCatalogProvider` + `AppEntryMatcher`）**：
   - 来源：公共与用户开始菜单（`.lnk/.url`，过滤 `Uninstall`/`卸载`/`Readme`/`帮助`）、公共与用户桌面（`.lnk`，按目标去重）、原生 Shell COM 遍历 `FOLDERID_AppsFolder`（UWP / 商店应用）。
   - 懒加载：启动时 0 扫描；首次唤出异步建表；之后仅在**再次唤出且距上次建表 > 10 分钟**时后台静默刷新，无后台定时器和常驻 `FileSystemWatcher`。设置页支持手动刷新索引。
   - 图标按需缓存：`ShellIconExtractor` 仅在条目进入可见结果时抽取 `32×32` 冻结 `BitmapSource`，上限 `64` 条 LRU。
   - 评分：`精确前缀 > 词首/驼峰缩写 > 连续子串 > 有序模糊子序列`，同时匹配显示名与可执行文件名/包名，叠加 `search-usage.json` 频次时间衰减分。
4. **网址直达与默认引擎兜底**：识别显式 `http://`/`https://` 与常见域名/`localhost:port` 形态（拒绝 `file://`、`javascript:` 等非白名单协议）；末尾始终提供默认引擎搜索兜底，无其他命中时自动置顶。

### 5.2 安全执行与隐私边界
- 所有网页和自定义模板经 `http`/`https` 白名单校验与 `Uri.EscapeDataString` 编码；UWP `AppUserModelId` 校验合法字符集后交由 `explorer.exe shell:AppsFolder\<AUMID>` 启动；所有启动调用本地异常捕获，零崩溃弹窗。
- `search-usage.json` 仅存 `AppKey`、启动次数与时间戳，**绝不持久化、也绝不向日志写入搜索词或计算式**。

---

## 6. P0 性能预算与验收标准

### 6.1 性能预算
- **未唤出常驻态**：额外 CPU `≈ 0.00%`、额外 GPU `0.00%`、额外壁纸写入 `0 bytes`、遮挡休眠零干扰；启动未唤出时增量内存 `≈ 0 MiB`，首次唤出后索引 + 64 条 LRU 图标总计 `< 2 MiB`。
- **桌面态联动**：若因卡片全部被遮挡导致 `DesktopBackdropService` 暂停，桌面唤出 Spotlight 时由 `WidgetManager` 临时唤醒采样，收起瞬间自动归还暂停态；全局态覆于普通应用时绝不唤醒壁纸采集。
- **配置热更新隔离**：`RefreshChanges` 不因修改 `SearchConfig` 而误触天气、日历、电量或自定义 API 的刷新。

### 6.2 工程与真机验收清单
- [ ] `dotnet build DesktopWidgets.sln -c Release -m:1`：**0 警告 0 错误**；
- [ ] `dotnet test tests\DesktopWidgets.Tests\DesktopWidgets.Tests.csproj -c Release --no-build`：**100% 通过**（原 158 项 + 新增搜索/手势全套单元测试）；
- [ ] 桌面图标显示与隐藏两种模式下双键下拉：无蓝框、松手无右键菜单；
- [ ] 正常单击、右键菜单、拖拽图标/卡片、调节滑块与普通软件内操作完全不受干扰；
- [ ] 全局模式：普通应用上方真窗口 Acrylic 模糊，全屏游戏与黑名单进程自动放行；
- [ ] 多屏与高 DPI（100% / 125% / 150%）手势距离一致、浮层落位于当前屏安全区；
- [ ] 三套主题与 `中文 | EN` 实时热切换清晰可读，满足 `docs/design-system.md` §6 全部 10 条验收项；
- [ ] 运行 `.\scripts\Measure-WidgetPerformance.ps1` 确认常驻与遮挡指标相比 P0 基线无回退；
- [ ] 提交前按 `AGENTS.md` 完成敏感信息全面自检。
