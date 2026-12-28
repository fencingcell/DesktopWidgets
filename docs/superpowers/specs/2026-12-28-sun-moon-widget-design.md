# 日月轨迹小组件（Sun & Moon Arc Widget）设计规格文档

**日期**：2026-12-28  
**目标项目**：DesktopWidgets（.NET 10 + WPF，Windows 11 Dark Smoked Liquid Glass）  
**定位**：内置原生液态玻璃小组件（WidgetId: `"sunmoon"`），复用现有天气定位配置，全离线天文计算 + GPU 追踪环境光。

---

## 1. 设计目标与用户体验

为搭配风景类动态壁纸（Wallpaper Engine）的深色液态玻璃桌面，提供一张克制、通透、随真实时间呼吸流转的天文观景小组件：

- **精准复用位置**：直接复用 `WeatherConfig` 的经纬度、城市名与公网 IP 自动定位结果；即使关闭天气卡片，日月轨迹卡片仍可独立运作并触发自动定位。
- **日出日落与细腻太阳轨迹**：以柔和悬浮的地平线与精致穹顶弧线展现太阳运行轨迹；金色光球随真实时间沿弧线平滑移动，临近日出/日落时自然过渡为暖杏金与浓郁橘红。
- **夜间自动切换月亮、月相与日出倒计时**：日落后无缝切入夜间视图，显示基于真实天文月相角绘制的矢量月相（8 大月相 + 照明度 + 南北半球适配）、月亮沿夜弧运行的位置，以及跨午夜连续无跳变的「距下次日出倒计时」。
- **玻璃内部随时间变化的环境光（设计亮点）**：扩展 GPU HLSL 液态玻璃折射着色器，使一片柔和的环境光晕精准追随太阳/月亮在弧线上的真实坐标，从玻璃内部漫出并与弯曲边缘壁纸折射融为一体。
- **极简观景 + 单击平滑展开**：默认保持约 `146px` 紧凑高度；锁定态单击（编辑态双击）平滑展开第二枚烟熏胶囊，展示日照总时长、太阳高度角/黄金时刻、月龄与照明度，并由现有 `VerticalCollisionResolver` 自动弹性推开与回拢下方卡片。

---

## 2. 视觉与交互规范

### 2.1 卡片结构（共享全局 `CardWidth`，默认 `280px`，适配 `240–360px`）

```text
╭────────────────────────────────────────╮  ← 20px 超圆角 GPU 液态玻璃 + 追踪天体的内部环境光
│  日落余晖                       上海 ▾ │  ← 顶部轻抬头：当前天象/月相名称 + 城市名 + 展开箭头
│                                        │
│            · · · · · · · ·             │  ← 细腻弧线（已过段彩色渐变实线，未过段半透明细线）
│         ·                  ◉           │  ← 白天：双层径向发光太阳球 / 夜晚：实时矢量月相
│   ───○─────────────────────────○───    │  ← 两端淡出的微弱地平线 + 日出/日落锚点
│                                        │
│   ╭────────────────────────────────╮   │  ← 主烟熏凹槽（InnerGlassPillStyle，Tabular 数字）
│   │ ↑ 06:51    距日落 42m   17:02 ↓│   │     白天：日出 | 距日落倒计时 | 日落
│   ╰────────────────────────────────╯   │     夜晚：日落 | 距日出倒计时 | 次日日出
│  [展开态额外显示]                       │
│   ╭────────────────────────────────╮   │  ← 展开详情凹槽（高度变化自动触发下方卡片弹性避让）
│   │ 日照 10h11m · 高度 8° · 黄金 16:18│  │     白天：日照时长 · 高度角 · 黄金时刻
│   │ 月龄 11.4天 · 盈凸月 78%          │  │     夜晚：日照时长 · 月龄 · 次日正午
│   ╰────────────────────────────────╯   │
╰────────────────────────────────────────╯
```

### 2.2 昼夜视图对照

| 视觉区域 | 白天（`Sunrise ≤ now < Sunset`） | 夜晚（`now < Sunrise` 或 `now ≥ Sunset`） |
| :--- | :--- | :--- |
| 左上标题 | 实时天象阶段（`破晓晨光` / `晴昼日光` / `黄金时刻` / `日落余晖`） | 月相名称 + 照明度（如 `盈凸月 · 78%`） |
| 右上副标 | 城市名 + 展开指示符（`▾` / `▴`） | 城市名 + 展开指示符（`▾` / `▴`） |
| 弧线进度 | `(now - Sunrise) / (Sunset - Sunrise)` | `(now - PrevSunset) / (NextSunrise - PrevSunset)` |
| 已走过弧段 | 淡金 → 当前太阳色线性渐变（`1.6px`） | 淡蓝灰 → 柔和月银蓝线性渐变（`1.5px`） |
| 天体本体 | `9px` 亮核 + `24px` 径向光晕圈（无重度 `BlurEffect`） | `14px` 真实矢量月相盘（暗月底色 + `ArcSegment` 精确亮面 + `24px` 清冷月晕） |
| 主凹槽左 | `↑ HH:mm`（今日日出） | `↓ HH:mm`（上次日落） |
| 主凹槽中 | `距日落 Xh Ym`（不足 1 小时显示 `距日落 Ym`） | `距日出 Xh Ym`（不足 1 小时显示 `距日出 Ym`） |
| 主凹槽右 | `HH:mm ↓`（今日日落） | `HH:mm ↑`（下次日出） |
| 展开详情 | 日照时长 · 太阳高度角 · 黄金时刻（及今日月相一行） | 明日日照时长 · 月龄（第 X 天） · 次日正午（及月相一行） |

### 2.3 随时间变化的色彩与玻璃环境光曲线

以实时太阳高度角 `elevationDeg` 做连续分段线性插值（平滑无跳变），同时对夜间月光按照明度缩放光晕强度：

| 太阳高度角区间 | 天象阶段 | 天体色（OrbColor） | 玻璃环境光（AmbientGlowColor） | 环境光强度系数 |
| :--- | :--- | :--- | :--- | :--- |
| `< -12°` | 深夜（`DeepNight`） | `#D8E7FA`（月银白） | `#7BA7E0`（清冷月银蓝） | `0.36 + 0.34 * illumination` |
| `-12° ~ -4°` | 蓝调暮光（`Twilight`） | `#8FA4E8` → `#D8726A` | `#6D78D8` → `#C95B58` | `0.55 → 0.72` |
| `-4° ~ +4°` | 日出破晓 / 日落余晖 | `#FF6F3C`（浓郁橘红） | `#F26438`（晚霞橘红） | `0.88`（峰值氛围） |
| `+4° ~ +12°` | 黄金时刻（`GoldenHour`） | `#FFA858`（暖杏金） | `#F49D4E`（柔暖金橙） | `0.78` |
| `+12° ~ +35°` | 上午 / 下午 | `#F7CE6E`（清透琥珀金） | `#EFC46A`（淡金日光） | `0.64` |
| `> +35°` | 正午白昼（`Midday`） | `#FDE5A6`（柔和暖白金） | `#F2D896`（温润浅金） | `0.55`（避免过曝） |

- **文字排版规范**：遵循 `PROJECT_GUIDE.md` 规范，所有 `≤12px` 时间与指标文字使用 `TabularBodyTextStyle`（无 `DropShadowEffect`、`Tabular` 等宽数字、`TextFormattingMode="Display"`），保证高 DPI 锐利清晰。

---

## 3. 架构分层与核心模块

### 3.1 `DesktopWidgets.Core`（纯逻辑，零 WPF/Win32 依赖）

1. **`Models/SunMoonSnapshot.cs`**
   - 枚举 `SolarCyclePhase`：`DeepNight`、`Twilight`、`Dawn`、`Morning`、`Midday`、`GoldenHour`、`Sunset`、`Dusk`、`PolarDay`、`PolarNight`。
   - 枚举 `MoonPhaseKind`：`NewMoon`、`WaxingCrescent`、`FirstQuarter`、`WaxingGibbous`、`FullMoon`、`WaningGibbous`、`LastQuarter`、`WaningCrescent`。
   - 不可变记录 `SunMoonSnapshot`：
     - 位置与时间：`CityName`、`Latitude`、`Longitude`、`LocalTime`
     - 太阳周期：`IsDaytime`、`Phase`、`SolarElevationDeg`、`ArcProgress` (`0..1`)、`Sunrise`、`Sunset`、`PreviousSunset`、`NextSunrise`、`SolarNoon`、`GoldenHourStart`、`DaylightDuration`、`CountdownToNextEvent`、`IsPolarDay`、`IsPolarNight`
     - 月相参数：`MoonPhaseFraction` (`0..1`)、`MoonIllumination` (`0..1`)、`MoonAgeDays` (`0..29.53`)、`MoonPhase`、`IsSouthernHemisphere`
     - 光学呈现：`OrbColor` (`RgbColor`)、`AmbientGlowColor` (`RgbColor`)、`AmbientGlowStrength` (`0..1`)

2. **`Services/SunMoonCalculator.cs`**
   - 纯静态入口：`SunMoonSnapshot Calculate(double latitude, double longitude, DateTimeOffset localTime, string cityName)`。
   - **NOAA 太阳算法**：
     - 由 `localTime.ToUniversalTime()` 计算儒略日 `JD` 与儒略世纪 `T = (JD - 2451545.0) / 36525.0`；
     - 计算太阳几何平黄经 $L_0$、平近点角 $M$、地球轨道偏心率 $e$、太阳中心方程 $C$、真黄经、视黄经、真黄道倾角 $\varepsilon$、均时差 $\text{EoT}$ 与太阳赤纬 $\delta$；
     - 求解当前太阳高度角（含大气折射近似修正）、太阳正午时刻、标准日出/日落（天顶角 $90.833^\circ$，即中心高度 $-0.833^\circ$）及下午黄金时刻（太阳高度 $+6^\circ$）。
   - **跨夜连续性**：
     - 同一调用内按需计算「昨日」「今日」「明日」三个本地日期的太阳事件：
       - 若 `localTime` 处于 `[TodaySunrise, TodaySunset)`：`IsDaytime = true`，`CountdownToNextEvent = TodaySunset - localTime`，`ArcProgress = (localTime - TodaySunrise) / (TodaySunset - TodaySunrise)`；
       - 若 `localTime < TodaySunrise`：`IsDaytime = false`，`PreviousSunset = YesterdaySunset`，`NextSunrise = TodaySunrise`；
       - 若 `localTime >= TodaySunset`：`IsDaytime = false`，`PreviousSunset = TodaySunset`，`NextSunrise = TomorrowSunrise`；
       - 夜间 `CountdownToNextEvent = NextSunrise - localTime`，`ArcProgress = (localTime - PreviousSunset) / (NextSunrise - PreviousSunset)`。
   - **极昼 / 极夜安全降级**：
     - 当 `cos(H0) < -1`（极昼）：`IsPolarDay = true`、`IsDaytime = true`，`Sunrise / Sunset` 为 `null`，`DaylightDuration = 24h`，`ArcProgress` 映射当前本地时刻占 24 小时比例，避免 `NaN`；
     - 当 `cos(H0) > +1`（极夜）：`IsPolarNight = true`、`IsDaytime = false`，`DaylightDuration = 0`，切入夜间月相视图并显示极夜提示。
   - **Meeus 简化月相算法**：
     - 以 `2000-01-06 18:14:00 UTC`（新月历元 `JD = 2451550.25972`）与平均朔望月周期 `29.530588853` 天为基准，结合太阳/月球平近点角一阶修正估算真实相位角，计算 `MoonPhaseFraction ∈ [0, 1)`、`MoonAgeDays`、`MoonIllumination = (1 - cos(2π * phase)) / 2` 及 8 大月相分类。
     - `IsSouthernHemisphere = latitude < 0`（供前端决定月相左右受光方向）。
   - **连续光色映射**：`ComputeLighting(elevationDeg, moonIllumination, isDaytime, isBeforeNoon)`，纯数学插值返回 `OrbColor`、`AmbientGlowColor`、`AmbientGlowStrength`。

3. **`Config/AppConfig.cs` 与 `Localization/AppStrings.cs`**
   - `AppConfig` 新增 `public WidgetPlacement SunMoonWidget { get; set; } = new() { Enabled = true, ClickThroughWhenLocked = false };`，并在 `Normalize()` 补齐空值初始化（保持 `CurrentConfigVersion` 不变，避免重置老用户主题或布局）。
   - `AppStrings` 新增中英文全部文案（天象阶段、8 大月相、倒计时格式、展开详情标签、极昼/极夜提示、托盘与设置项名称）。

### 3.2 `DesktopWidgets.App`（GPU Shader、WPF 视图与协调器）

1. **`Effects/LiquidGlassLensEffect.cs` 与 `Views/WidgetWindowBase.cs`**
   - 着色器新增 `float4 GlowLayout : register(c5);`（`centerX, centerY, radiusScale, strengthScale`），默认 `(0.22, 0.50, 1.0, 1.0)` 完全向后兼容 `MediaWidget`。
   - `WidgetWindowBase`：
     - 缓存 `_marginNormX` / `_marginNormY` 并在 `SyncShaderUniforms()` 统一写入 `MarginAndGlowA`（含 `R, G`）、`GlowAndState`（含 `B, strength`）与 `GlowLayout`（含动态圆心与半径），同时顺带修复原有 `SetLensAmbientGlow` 未立即刷新 `R/G` 分量的隐患；
     - 新增重载 `SetLensAmbientGlow(RgbColor? color, double centerX = 0.22, double centerY = 0.50, double radiusScale = 1.0, double strengthScale = 1.0)`。

2. **`Views/SunMoonArcView.xaml(.cs)`**
   - 轻量自定义 WPF `UserControl`，内部承载矢量 `Canvas`，在 `SizeChanged` 与 `Update(SunMoonSnapshot)` 时重算几何：
     - 弧线采样为平滑半正弦穹顶（两端平滑落在水平地平线上，水平留白 `14px` 防止光晕被裁切）；
     - 绘制地平线渐变线段 + 弧线未过段 + 弧线已过段（线性渐变至当前天体色）+ 两端锚点圆点；
     - 白天绘制双层径向光晕太阳球；夜晚绘制暗月底盘 + 基于两个半椭圆 `ArcSegment` 精确构造的矢量月相亮部（按 `MoonPhaseFraction` 与 `IsSouthernHemisphere` 实时变形，从极细蛾眉月到满月无缝过渡）+ 柔和月晕；
     - 计算并返回天体中心在控件中的坐标，供 `SunMoonWidget` 换算为整卡 UV `(centerX, centerY)` 驱动 GPU 折射环境光与 WPF 兜底光罩。

3. **`Views/SunMoonWidget.xaml(.cs)`**
   - 继承 `WidgetWindowBase("sunmoon")`，`protected override bool HasClickAction => true;`；
   - `OnCardClicked()` 切换 `_isExpanded` 展开/收起详情胶囊（伴随轻量高度/透明度过渡，自动通过 `WidgetWindowBase.SizeChanged` 触发下方卡片避让）；
   - 提供 `ApplyLanguage(AppLanguage)` 与 `UpdateSnapshot(SunMoonSnapshot)`。

4. **`Services/WidgetManager.cs`、`Services/TrayController.cs`、`Views/SettingsWindow.xaml(.cs)`**
   - `WidgetManager`：
     - 完整接入 6 处生命周期 + `ToggleBuiltInWidget("sunmoon")` + `ApplyLanguageToAllOpenWidgets` + `ResetRightStackLayout` + `EstimateDefaultHeight("sunmoon" => 148)`；
     - 抽取 `EnsureAutoLocationUpdatedAsync()`，当 `WeatherWidget` 或 `SunMoonWidget` 任一启用且 `Weather.AutoDetectLocation == true` 时执行 IP 定位，定位成功后同时刷新两张卡片；
     - 新增每 30 秒的轻量 `_sunMoonTimer`（受 `_scheduler.IsPaused` 全屏休眠控制），并在启动、语言切换、设置保存、手动刷新全部数据时立即重算 `SunMoonWidget`。
   - `TrayController`：在「显示小组件」子菜单加入「日月轨迹 / Sun & Moon Arc」。
   - `SettingsWindow`：在「卡片与布局」页新增「日月轨迹」开关与「锁定时完全穿透」复选框；在「天气与 API」页定位说明中提示该坐标同时用于日月轨迹卡片。

---

## 4. 错误处理与边界条件

- **离线启动**：无需等待网络即可使用 `WeatherConfig` 当前坐标（或默认上海坐标）立即渲染完整轨迹；待 IP 自动定位完成后静默刷新坐标与城市名。
- **高纬极昼 / 极夜**：优雅展示极昼/极夜阶段文案与合法弧线进度，绝不产生 `NaN`、除零或空引用异常。
- **跨午夜 / 时区偏移**：严格基于 `DateTimeOffset` 本地偏移量计算，避免 UTC 与本地日期错位造成倒计时多/少 24 小时。
- **宽度动态缩放**：用户在设置页拖动全局 `CardWidth`（240–360px）时，弧线画布与环境光圆心同步自适应重算，不出现裁切或偏移。

---

## 5. 测试与验收计划

1. **xUnit 单元测试（`tests/DesktopWidgets.Tests/SunMoonCalculatorTests.cs`）**：
   - 验证已知日期与城市（如上海冬至/夏至/春分、纽约秋分）的日出日落时间与标准天文历误差 `< 2 分钟`；
   - 验证白天各时刻 `IsDaytime = true`、`ArcProgress` 单调递增，且临近日落时太阳颜色红移（R 分量占主导、G/B 显著降低）；
   - 验证日落后（如 23:00）与次日凌晨（如 03:00）均自动切换为夜间模式，且 `NextSunrise` 与 `CountdownToNextEvent` 连续精准；
   - 验证已知基准日期的新月、上弦月、满月、下弦月分类与照明度（新月 `< 3%`、满月 `> 97%`）以及南半球标志；
   - 验证北纬 `70°` 极昼与极夜边界零异常、无 `NaN`；
   - 验证 `AppConfig` 默认值与旧版 JSON 缺省 `SunMoonWidget` 字段时的平滑反序列化兼容。
2. **构建与真机自检**：
   - `dotnet build DesktopWidgets.sln -c Release -m:1`：**0 警告 0 错误**；
   - `dotnet test tests\DesktopWidgets.Tests\DesktopWidgets.Tests.csproj -c Release --no-build`：**100% 通过**；
   - 按 `PROJECT_GUIDE.md` 上线自检项核对统一宽度、磁吸对齐、展开避让、中英文切换、`Win + D` 保活与零日志报错。
