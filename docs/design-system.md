# DesktopWidgets 统一 UI 与布局设计规范（基于 Apple HIG Layout）

- **版本**：2.0（统一基准）
- **最后更新**：2026-12-30
- **权威设计参考**：[Apple Human Interface Guidelines — Layout](https://developer.apple.com/design/human-interface-guidelines/layout)

> **强制约束**：本文档是 **DesktopWidgets** 全项目唯一的 UI 视觉、布局结构与微交互统一标准。今后所有**新增小组件、现有卡片改版、伴生浮层与设置界面设计**，必须优先对照本文档执行，以保持整套桌面小组件在视觉节奏、同心几何与交互体验上的长期一致。

---

## 1. 设计总则

DesktopWidgets 运行在 Windows 11 + Wallpaper Engine 动态壁纸之上，本质是一组常驻桌面的轻量级液态玻璃信息卡片。项目以 **Apple Human Interface Guidelines — Layout** 为布局哲学核心，结合桌面端 Dark Smoked Liquid Glass 材质，确立四条不可妥协的设计总纲：

1. **清晰优先于装饰**：用户扫一眼就能读取首要信息；玻璃材质和环境光服务于层次区分，绝不喧宾夺主或降低文字可读性。
2. **统一节奏高于单卡个性**：所有卡片共享同一宽度、同心圆角公式、4pt 间距网格、文字层级与微交互物理，使整列小组件像同一套系统原生组件。
3. **默认克制、按需披露**：常驻态只展示高频核心信息；次级详情、设备/会话列表、单日日程与完整歌词通过受控披露模式按需展开。
4. **平台原生稳健**：吸取 Apple HIG 的跨平台布局原则，同时尊重 Windows 11 DWM / WPF / Win32 特性（如独立伴生窗口防改宽跳动、免 UAC 置底保活、静止 0% CPU）。

---

## 2. Apple HIG Layout 核心原则与项目落地规范

### 2.1 视觉层级（Visual Hierarchy）

对应 [Apple HIG · Layout — Visual hierarchy](https://developer.apple.com/design/human-interface-guidelines/layout#Visual-hierarchy)：

| HIG 原则 | DesktopWidgets 强制落地标准 |
| :--- | :--- |
| **按阅读顺序排布重要性**<br>（从上到下、从首端 Leading 到尾端 Trailing） | • 最核心内容固定置于卡片顶部左侧（如天气的城市与 `36px` 主气温、媒体封面与歌名、系统监控的 CPU/GPU 双主指标、日历的今日日期）；<br>• 辅助上下文（显卡型号、湿度/极值、状态徽章）与动作按钮置于右侧尾端。 |
| **用对齐帮助扫视，用缩进表达从属**<br>（Alignment & Indentation） | • 卡片外抬头统一采用 `Margin="4,0,4,8"`（右侧有操作钮时 `4,0,0,8`），与下方同心内槽边界形成清晰对齐线；<br>• 同级指标对齐基线或等分网格（如 CPU/GPU 双列、天气 4 时段 `UniformGrid`）；从属信息通过字号（`23–36px` → `12–13.5px` → `10–11px`）、字重与色彩层级区分，禁止随意错位。 |
| **分组去盒化**<br>（Grouping） | • 优先通过 **4pt 留白、单一连续同心磨砂槽（`InnerGlassPillStyle`）与 `1px` 发丝分隔线（`GlassHairlineDividerStyle`）** 表达信息归属；<br>• **禁止层层套框（nested boxes）**：同类多行数据（如内存/功耗/网速、无线设备列表、自定义 API 键值）必须收束进同一个连续内槽并以发丝线分隔，且消除列表末尾多余的尾部 `Margin` 以保证上下对称。 |
| **渐进式披露**<br>（Progressive Disclosure） | • 常驻态保持紧凑，禁止单卡无限堆砌内容；扩展内容只能采用以下 **4 种标准模式**之一：<br>  1. **原位视图切换**：保持卡宽不变，固定内容区高度（如 `MediaWidget` 歌词视图固定 `156px` 高，触发原有纵向避让）；<br>  2. **互斥内嵌抽屉**：同一卡片多个抽屉互斥展开，列表设合理 `MaxHeight` 并配细滚动条（如 `AudioWidget` 设备列表 `185px` / 应用混音 `215px`）；<br>  3. **折叠详情胶囊**：单击卡片展开次级指标，配旋转指示箭头（如 `SunMoonWidget` 天象详情）；<br>  4. **独立伴生浮层窗口**：适合需要与主视图并排对照的补充内容（如 `CalendarSideDetailWindow`），主卡坐标纹丝不动。 |
| **区分控件与内容**<br>（Differentiate Controls from Content） | • 静态读数放在深烟熏内凹槽（`InnerGlassPillStyle`）内；<br>• 可点击操作使用标准玻璃胶囊/圆形按钮（`LiquidCapsuleButtonStyle`、`GhostIconButtonStyle`、`AudioCircleButtonStyle`），并给出明确的悬停高光与按压微缩反馈；<br>• 底层壁纸透过 GPU Liquid Glass 完整延伸，不用突兀的实色不透明条块硬截背景。 |

### 2.2 几何体系：同心圆角（Concentricity）与 4pt 网格

对应 Apple Liquid Glass 与 SwiftUI `ContainerRelativeShape` 同心圆角原则：

```text
数学同心公式：InnerRadius = OuterRadius - UniformOuterPadding
CrystalLiquid 默认：24px（卡片外圆角） - 12px（四边等距外边距） = 12px（内部同心凹槽与专辑封面圆角）
```

| 几何令牌（`GlassTheme.xaml` / `ThemeManager.cs`） | `CrystalLiquid`（默认） | `SoftBlur` / `HeavyAcrylic` | 用途 |
| :--- | :---: | :---: | :--- |
| `CardCornerRadius` | **`24px`** | `8px` | 卡片外框 `CardRootBorder` 圆角 |
| `CardInnerCornerRadius` | **`22.5px`** | `6.5px` | 顶光罩与内部环境光覆盖层圆角（`radius - 1.5`） |
| 卡片四边外边距（内容根容器 `Margin`） | **`12px`** | `12px` | 全卡片统一呼吸外框，构成数学同心基础 |
| `InnerPillCornerRadius` | **`12px`** | `6px` | `InnerGlassPillStyle` 内槽、专辑封面、音频设备胶囊 |
| `MicroBadgeCornerRadius` | **`7px`** | `5px` | 温控角标、设备数量徽章、状态时间胶囊 |
| 卡片间纵向标准间距 | **`12px`** | `12px` | `SnapAlignmentCalculator.DefaultVerticalGap` |
| 主屏默认外缘安全边距 | **`20px`** | `20px` | `SnapAlignmentCalculator.DefaultEdgeMargin` |
| 伴生浮层与主卡间距 | **`10px`** | `10px` | `HorizontalExpandLayout.DefaultFlyoutGap` |

**4pt 间距网格约定**：内部元素间距严格优先选用 `4px / 8px / 12px / 16px / 20px`（仅微调文字视觉光学居中时允许 `1–2px` 修正）。卡片内容外边距与抬头间距直接复用 `WidgetContentMargin`、`WidgetHeaderMargin` 和 `WidgetActionHeaderMargin`。

### 2.3 自适应性、尺寸约束与安全区（Adaptability, Size Classes, Guides & Safe Areas）

对应 [Apple HIG · Layout — Adaptability / Size classes / Guides and safe areas / Platform considerations](https://developer.apple.com/design/human-interface-guidelines/layout#Adaptability)：

1. **按可用空间自适应宽度（对应 Size Classes）**：
   - 所有常规卡片强制共享全局 `GeneralConfig.CardWidth`（默认 `280px`，设置页连续可调 **`240px–360px`**），严禁单卡私有固定宽度破坏纵列齐平；
   - 内部排版必须采用 `Grid` 星号列（`*`）与弹性对齐，确保在 **`240px` 最窄档**与 **`360px` 最宽档**下均无文字重叠、按钮裁切或留白塌陷；
   - 随宽度变化保持功能完整，不可因窄卡悄悄砍掉核心能力；长文本一律显式配置 `TextTrimming="CharacterEllipsis"` 或合理换行。
2. **文本变化与中英双语自适应（对应 Dynamic Type & Localization）**：
   - 所有用户可见文案必须成对登记在 `src/DesktopWidgets.Core/Localization/AppStrings.cs`（`ZhCN` / `EnUS`），支持免重启实时热切换；设计控件宽度时须同时验证英文较长词条不溢出；
   - 所有动态刷新数值（百分比、温度、功耗、网速、时间、音量）统一启用 `Typography.NumeralAlignment="Tabular"` 等宽数字防止水平抖动；
   - **清晰度红线**：`≤ 12px` 正文与标签**严禁**挂载 `DropShadowEffect`（位图光栅化会破坏像素对齐导致发糊），统一使用 `TextOptions.TextFormattingMode="Display"`；`DropShadowEffect`（`ReadableTextShadow`）仅限 `≥ 22px` 大号主数字（`PrimaryValueTextStyle`）。
3. **安全区与多屏边界（对应 Guides & Safe Areas）**：
   - 所有坐标计算严格基于显示器 `WorkingArea`（自动避开 Windows 任务栏），由 `WindowBoundsClamper` 钳位，防止跨屏断开或拖出屏幕；
   - 首次启动或重置布局采用 `SnapAlignmentCalculator.BuildDefaultRightStack`，贴主屏右侧 `20px` 边距纵向排列，超屏高时自动向左开启整齐新列；
   - 拖拽编辑时自动开启 `10px` 阈值边缘与 `12px` 纵距磁吸。
4. **平台专项考量（桌面窗口 + 紧凑空间）**：
   - **不将关键信息悬于易遮挡的底边**（对应 HIG macOS 指引）：主要操作与状态尽量位于卡片中上部，底部仅放辅助预览或可安全折叠区域；
   - **紧凑同行控件数量上限**（对应 HIG 紧凑交互指引）：单行并排图标按钮原则上 **≤ 3 枚**（如媒体上一首/播放/下一首三联钮、日历顶栏双图标钮、音频顶栏两枚圆钮），并排文字按钮 **≤ 2 枚**，保证点击目标清晰不误触；
   - **补充内容优先采用独立邻窗**（对应 HIG visionOS / macOS 邻窗原则 + Windows DWM 实践）：当详情需横向展开且与主视图并排时，使用独立伴生窗口（`HorizontalExpandLayout.ComputeFlyoutBounds`，贴右向左展、贴左向右展，距工作区边缘保留 `8px` 安全区），避免单 HWND 同步改宽改 `Left` 引起的瞬移闪烁；
   - **纵向弹性避让与自动隐藏补位**：卡片高度变化经 `WidgetWindowBase.SizeChanged` → `VerticalCollisionResolver` 统一求解，同列保持 `12px` 标准间距。连续堆叠判定阈值为 `64px`，独立堆叠保留原有留白。条件隐藏统一调用 `WidgetWindowBase.SetAutoHidden(bool)`。
   - **抽屉展开时原列放不下**：音频的设备或混音抽屉展开后，先在原列向下避让。若天气等下方卡片会越过工作区底边并与上方卡片重叠，优先借用同屏靠内侧列中可容纳整张卡的空位。借位保持卡宽，收起抽屉后恢复到原列的原有位置，临时坐标不写入用户布局。

---

## 3. 材质、色彩与共享样式令牌

新界面优先复用 `src/DesktopWidgets.App/Themes/GlassTheme.xaml` 与 `src/DesktopWidgets.App/Services/ThemeManager.cs` 中的动态资源键（`{DynamicResource ...}`），确保 `LiquidGlass`、`DarkFrost`、`LightFrost` 三套主题及自定义强调色无缝切换：

| 类别 | 标准资源键 / 样式 | 默认深色液态玻璃取值与规范 |
| :--- | :--- | :--- |
| **外框与光学层** | `CardRootBorderStyle`、`LiquidLensSheenBrush`、`TopCausticBrush` | `24px` 超圆角、`1.25px` 棱镜高光描边、顶部 `1px` 焦散线（`Margin="18,0"`）；默认低亮度通透（`Opacity = 0.14`）不抢壁纸风头 |
| **内部容器与分隔** | `InnerGlassPillStyle`、`GlassHairlineDividerStyle` | 深烟熏内凹槽（`#38080B12` + `0.85px` 细边 `#20DCE8FF`）；发丝分隔线 `1px`（`#16E2ECFF`） |
| **三级文字层级** | `PrimaryTextBrush`、`SecondaryTextBrush`、`MutedTextBrush` | 主字柔和银白 `#E2E8F2`、副字 `#B4C0D4`、次级/标签 `#B0C8D4E8`；避免刺眼纯白 `#FFFFFF` 大面积铺字 |
| **排版样式** | `WidgetTitleStyle`、`PrimaryValueTextStyle`、`TabularBodyTextStyle` | 字体栈 `Segoe UI Variable / Microsoft YaHei UI`；大号主值用 `Display` + `Ideal` + 阴影，中小字号用 `Text` + `Display` + 无阴影 |
| **语义状态色** | `AccentBrush`、`SuccessBrush`、`WarningBrush`、`DangerBrush` | 强调色默认冰蓝 `#7DD3FC`（可自定义）；正常/下载/充电 `#4ADE80`；告警/离线/温热 `#FBBF24`；高温/静音/危险 `#FB7185` |
| **标准控件** | `ThinProgressBarStyle`、`GhostIconButtonStyle`、`LiquidCapsuleButtonStyle`、`GlassTextButtonStyle`、`SlimWidgetScrollBarStyle` | `4px` 圆角细进度条、`28×28` 图标钮、`32×32` 主操作钮、自适应宽度的文字胶囊、`5px` 竖向滚动条 |
| **图标与环境光** | WPF `<Path>` / Fluent Icons；`SetLensAmbientGlow(...)` | 禁止使用易退化为黑白线框的 Unicode Emoji；需要氛围感时通过 GPU `GlowLayout (c5)` 注入低饱和动态色光（如专辑主色、天体位置光、临近日程微光） |

### 3.1 设置窗口（Apple Liquid Glass 小组件画廊 + 就地配置）

- 设置窗口采用**无标题栏通透液态玻璃大窗**（`WindowChrome(GlassFrameThickness="-1", CaptionHeight="0")` + Win11 原生圆角 `DWMWCP_ROUND` + DWM 桌面亚克力 `DWMSBT_TRANSIENTWINDOW`），顶栏空白支持拖拽移动，右上角提供极简悬浮最小化/关闭圆钮。
- **信息架构（方案 A）**：
  - 左侧通透边栏顶部配胶囊搜索框（支持中英文关键词实时过滤），中间按「所有小组件 + 7 大内置小组件 + 自定义 API」呈现苹果风彩色圆角图标项，底部常驻「通用设置」与实时 `中文 | EN` 切换胶囊。
  - 默认进入「所有小组件」画廊，展示高保真 `22px` 圆角液态玻璃预览卡（优先显示本机实时天气、无线设备、日出日落与当月日历），支持点按右上角 `+ / ✓` 开关、点按进入该组件详情页，或直接**拖出窗口落位到桌面任意坐标**。
  - 单个小组件详情页上方展示大图预览卡与「显示在桌面 / 锁定穿透」开关，下方就地承接该组件专属的精简配置；「通用设置」收纳窗口外观（跟随系统 / 明亮 / 深色，默认跟随 Windows）、小组件全局外观、系统行为与工具。
  - 底部通透操作栏左侧默认提示「将小组件拖放到桌面，或点按添加…」（有操作反馈时原地替换），右侧配「取消」与苹果蓝胶囊主按钮「完成」。
- 明亮模式使用高透光冰蓝/纯白玻璃画布与发光预览卡、对角棱镜高光边框和深海军蓝主文字（`#17263A`）；深色模式保留烟熏液态玻璃基调。关闭 Windows 透明效果时由不透明底色保持可读对比度。
- 页面切换使用 `180ms` 的 `4px` 轻滑和 `160ms` 淡入，预览卡悬停 `1.022×` 微浮，开关滑块 `150ms` 缓动，并遵循 Windows 动画偏好设置。
- 验收时在最小窗口尺寸（`780×560`）下检查明亮、深色与中英文的全部 10 个视图、搜索过滤、下拉菜单、设备表格与无损取消机制。详细方案见 [2026-12-30-widget-gallery-settings-design.md](./superpowers/specs/2026-12-30-widget-gallery-settings-design.md)。

---

## 4. 动效、触觉反馈与交互防冲突规范

1. **卡片级阻尼弹簧（`WidgetWindowBase` + `DampedSpring`）**：
   - 悬停微浮：`1.008×`；点击按压微缩：`0.982×`；编辑模式拖拽抬起：`1.015×`；
   - 磁吸视差：克制在水平 `±2px`、垂直 `±1.5px`（沉稳跟手，绝不轻飘抖动）；
   - 弹簧静止后自动解绑 `CompositionTarget.Rendering`，维持 **0% 空闲 CPU**。
2. **按钮与滑条触觉微交互**：
   - 圆形图标按钮按下微缩 **`0.90×`**；
   - 主操作胶囊按钮（`LiquidCapsuleButtonStyle`）悬停 **`1.05×`**、按下 **`0.91×`**；次级动作胶囊按下 **`0.92×`**；
   - `LiquidVolumeSlider`：悬停/拖拽时主滑轨由 `5px → 7px`（紧凑模式 `4px → 5.5px`）平滑增粗，滑块微放大（悬停 `1.10×`、拖拽 `1.18×`，`140ms CubicEase`）。
3. **渐进式披露动画**：
   - 卡片内展开面板（抽屉、详情区、歌词区）统一调用 `WidgetWindowBase.AnimateDisclosureReveal`（`210ms` 淡入 + `220ms` `-6 → 0px` `CubicEase` 轻滑），由 `SizeToContent` 一次计算展开后的高度。同列常规避让采用 `240ms` 缓动。
   - **换列和回位**：`VerticalCollisionResolver` 用移动路径覆盖的矩形检查工作区和其他卡片的位置。路径空闲时，卡片从当前位置以 `260ms CubicEase EaseOut` 滑至目标；路径被占用时，选目标列附近的一段空闲路径，短滑最多 `36px`，配合 `160ms` 由 `0.55` 到 `1` 的淡入。目标附近无空闲路径时原位淡入。需要腾出通道的原列卡片先在同一次布局更新中让位。切换两个抽屉时，已借位的卡片若需在临时列再次移动，也使用安全路径。Windows 关闭客户区动画时，卡片直接到位。
   - 折叠箭头统一调用 `WidgetWindowBase.AnimateChevronRotation`（`210ms CubicEase`）。
4. **交互防拖拽冲突**：
   - `WidgetWindowBase.IsInsideInteractiveControl` 自动放行 `ButtonBase`、`Slider`、`Thumb`、`ScrollBar`；
   - 任何自定义可点击、可拖动或可滚轮滚动的子控件（如 `LiquidVolumeSlider`、自定义 `ScrollViewer`），必须在 XAML 声明 `local:WidgetWindowBase.IsInteractiveControl="True"`，杜绝操作控件时误拖卡片。

---

## 5. 现有 8 类卡片落位对照（设计样板）

新增或调整卡片时，直接对标以下已落地样板：

| 卡片 | 视觉层级（首端 → 尾端） | 分组去盒化方式 | 渐进式披露模式 | 交互与环境光 |
| :--- | :--- | :--- | :--- | :--- |
| **系统监测**<br>`SystemMonitorWidget` | 左「系统监测」/ 右显卡名（悬停切 `任务管理器 ↗`）→ CPU/GPU 双胶囊 → 底部综合槽 | 内存 / 功耗 / 网速合并入单一 `12px` 内槽 + 发丝分隔线 | 功耗不可用时整节连同分隔线优雅隐藏 | 单击直达任务管理器；温度徽章三段语义色 |
| **音乐媒体**<br>`MediaWidget` | 左 `68×68` 同心封面 + 歌名/歌手 / 右上角歌词切换钮 → 通栏进度条、播放时间与三联钮 | 播放态紧凑布局；空闲态居中单槽；歌词区固定 `156px` 单槽 | 原位切换播放器 ↔ 歌词视图（封面缩至 `36×36`） | 封面主色 GPU 环境光；手动滚动浮现「回到当前句」 |
| **音频控制**<br>`AudioWidget` | 左 `12px` 设备胶囊 / 右麦克风 + 混音器双圆钮 → 主音量凹槽 | 双抽屉各自使用单一内槽 + 细滚动条 | 互斥双抽屉（输出设备 / 分应用混音），原列放不下时下方卡按工作区换列 | 滚轮直调音量；悬停增粗滑条；静音态珊瑚红指示 |
| **无线电量**<br>`BatteryWidget` | 左「无线电量」/ 右台数微徽章 → 设备列表单槽 | 全部设备收束于单一连续内槽 + 发丝分隔线 + `26×26` 圆形图标徽章 | 无设备时可走 `SetAutoHidden` 自动隐身补位 | 低电量（≤20%）高亮；充电绿色闪电标记 |
| **日月轨迹**<br>`SunMoonWidget` | 左天象状态点+名称 / 右城市+折叠箭头 → 轨迹弧线 → 起落时间与倒计时单槽 | 底部时间胶囊单槽；详情区 3 列等分 + 发丝线 + 月相摘要 | 单击整卡平滑展开/收起天象详情胶囊 | GPU `GlowLayout` 动态追踪太阳/月亮弧线坐标发光 |
| **天气预报**<br>`WeatherWidget` | 左上城市（悬停 `↗`）+ `36px` 主气温 / 右上矢量图标、天气、最高/最低温和独立湿度行 → 4 时段槽 | 4 时段合并为单一 `12px` 水平等分内槽 | 单击直达权威天气网站；离线显示琥珀色微点 | 遵循 Apple Weather 标准阅读顺序 |
| **日历同步**<br>`CalendarWidget` & `CalendarSideDetailWindow` | 左今日日期+农历 / 右刷新与切视图双圆钮 → 6×7 月历槽 | 月历内嵌导航与彩色微横线；日程列表单槽 | 三态切换 + 单击日期弹出独立伴生浮层（主卡不动） | 临近日程注入对应日历原生色低饱和玻璃微光 |
| **自定义 API**<br>`CustomApiWidget` | 左标题 / 右离线点+更新时间微徽章 → 键值列表单槽 | 所有字段合并为单一连续内槽 + 发丝分隔线 | 字段按需动态增高，自动避让下方卡片 | 配置热更新，零代码复用标准液态玻璃骨架 |

---

## 6. 新功能与 UI 改版强制验收清单

在编写或评审任何新卡片、新弹窗与 UI 改动时，逐项确认以下 10 条全部满足：

- [ ] **权威规范对照**：结构布局符合 [Apple HIG · Layout](https://developer.apple.com/design/human-interface-guidelines/layout) 的阅读顺序、对齐、去盒化分组与渐进式披露原则；
- [ ] **同心圆角与 4pt 网格**：外框使用 `CardRootBorderStyle`（`24px`），四边统一 `12px` 外边距，内槽使用 `InnerGlassPillStyle`（`12px`），间距落于 4pt 网格；
- [ ] **宽度自适应**：共享全局 `CardWidth`，并在 `240px`（最窄）与 `360px`（最宽）下均验证无裁切、无重叠；
- [ ] **去盒化与尾部对称**：多行列表使用单一连续内槽 + `GlassHairlineDividerStyle`，列表末尾无多余空白边距；
- [ ] **排版锐利无抖动**：动态数字全部启用 `Tabular`，`≤12px` 文本未挂 `DropShadowEffect`，长文本配 `CharacterEllipsis` 或受控换行；
- [ ] **全量双语支持**：新增文案全部同步写入 `AppStrings.cs`（`ZhCN` / `EnUS`），中英热切换无溢出；
- [ ] **控件与拖拽隔离**：同行按钮数量克制（图标钮 ≤ 3 / 文字钮 ≤ 2），自定义可交互子控件已标记 `IsInteractiveControl="True"`；
- [ ] **动效与零空闲开销**：展开面板走 `AnimateDisclosureReveal` / `AnimateChevronRotation`，无多余常驻渲染循环；
- [ ] **布局协同与安全区**：高度变化自动兼容 `VerticalCollisionResolver`，条件隐藏必走 `SetAutoHidden`，横向补充信息优先独立伴生浮层。桌面实测应覆盖列底接近任务栏时打开音频抽屉、切换两个抽屉和收起，确认天气等下方卡片换列无重叠、收起后回位，并尊重 `WorkingArea` 安全区；
- [ ] **多主题与工程门槛**：在 `LiquidGlass` / `DarkFrost` / `LightFrost` 下均清晰可读，满足 `0 警告 0 错误` 与全量单元测试通过。
