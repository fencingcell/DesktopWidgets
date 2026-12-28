# 日历同步小组件（Calendar Sync Widget）设计规格文档

**日期**：2026-12-28  
**目标项目**：DesktopWidgets（.NET 10 + WPF，Windows 11 Dark Smoked Liquid Glass）  
**定位**：内置原生液态玻璃小组件（WidgetId: `"calendar"`），通过 **iCloud CalDAV 直连 + 多源 ICS 订阅** 将 iPhone 日历同步至 Windows 桌面，支持「极简月历 / 紧凑日程 / 完整展开」三态流转、离线缓存、Windows DPAPI 本地凭据加密与原生离线农历。

---

## 1. 设计目标与产品边界

在保持 **DesktopWidgets** 深烟熏液态玻璃美学、免提权（`asInvoker`）与零外部重依赖原则的前提下，为 Windows 11 + Wallpaper Engine 桌面提供稳定、私密、高颜值的 iPhone 日历同步小组件：

- **数据留在 iCloud，私密零中转**：通过 Apple ID + App 专用密码直连标准 iCloud CalDAV（`https://caldav.icloud.com/`），无需微软 Entra / 第三方云端中转服务；密码经 Windows 原生 DPAPI 加密后仅落盘密文，绝不明文保存。
- **复用引擎兼容多源 ICS 订阅**：底层共享同一套 RFC 5545（`.ics` / `RRULE`）解析与展开引擎，支持叠加任意 `.ics` / `webcal://` 订阅源（如中国法定节假日/调休、课程表、Google/Outlook 发布日历）。
- **V1 专注只读浏览，底层预留写回元信息**：V1 不含桌面编辑弹窗与冲突队列，保持轻量高稳；数据模型完整保留 `Uid`、`SourceHref` 与 `ETag`，为后续扩展 CalDAV `PUT`/`DELETE` 双向写入预留结构接口。
- **三态克制交互**：
  - 默认以 **极简月历态**（仅月历 + 每日 `2px` 锐利彩色微横线）常驻，不堆文字、不遮挡动态壁纸；
  - 单击任意日期立即平滑展开该日日程（进入 **完整展开态**），再次单击同一天或点收起箭头退回极简月历；
  - 一键切换至 **紧凑日程态**（仅展示今日与近期日程，无月历网格），并记住用户最后使用的默认收起模式；
  - 所有高度变化自动通过 `WidgetWindowBase.SizeChanged` 触发 `VerticalCollisionResolver` 弹性推开与回拢下方卡片。
- **均衡精致氛围**：保留各 iCloud 日历原生色（支持设置页分日历勾选过滤）、中文界面可选离线农历（.NET 内置 `ChineseLunisolarCalendar`）、点击单条日程原地展开地点/备注/可点击链接，并在日程进行中或距开始 ≤ 60 分钟时向 GPU 液态玻璃注入低饱和度的对应日历色微光。

---

## 2. 视觉形态与交互规范

### 2.1 三态卡片结构（共享全局 `CardWidth`，默认 `280px`，适配 `240–360px`）

#### 态 A：极简月历态（默认常驻收起态，约 `195–215px`）

```text
╭────────────────────────────────────────╮  ← 20px 超圆角 GPU 液态玻璃（临近日程漫出日历色微光）
│  12月28日 周一  十一月十九    ↻  ≡  ▾  │  ← 外抬头统一：今日日期 + 离线农历(可选) + 刷新/切视图/展开
│  ╭──────────────────────────────────╮  │  ← InnerGlassPillStyle 烟熏内凹槽
│  │  ‹     2026年 12月    今天     › │  │  ← 凹槽内月导航（240px 最窄卡宽也不拥挤；非本月高亮“今天”）
│  │  一   二   三   四   五   六   日 │  │  ← 7 列星期抬头（支持设周一/周日起始）
│  │       1    2    3    4    5    6  │  │  ← 6×7 日期格（每格约 33px 宽，Tabular 等宽数字）
│  │       ━   ━━            ━        │  │  ← 1~3 条 2px 圆角彩色微横线（按日历原生色着色）
│  │  7    8    9   10   11   12   13  │  │
│  │      ━━━                 ━       │  │
│  │ ...  [28]  29   30   31           │  │  ← 今日 AccentHex 玻璃圈高亮；点任意日期展开日程
│  │       ━━        ━                 │  │
│  ╰──────────────────────────────────╯  │
╰────────────────────────────────────────╯
```

- **微横线几何规范**：
  - 1 项/1 色日程：居中单条 `12px × 2px` 圆角短横线（`CornerRadius="1"`）；
  - 2 色日程：并排 2 条 `6px × 2px`（间距 `2px`）；
  - ≥ 3 色日程：并排 3 条 `4.5px × 2px`（间距 `2px`），取该日日程按「全天优先、开始时间升序」去重后的前 3 个日历原色；
  - 非本月填充日期以降低不透明度（`Opacity="0.32"`）弱化呈现，点击可直接切换至对应月份并选中该日。

#### 态 B：紧凑日程态（无月历网格，约 `160–205px`）

```text
╭────────────────────────────────────────╮
│  12月28日 周一  十一月十九      ↻  ⊞  │  ← 今日日期/星期 + 农历 + 手动刷新 + 切回月历
│  ╭──────────────────────────────────╮  │
│  │ ┃ 14:00-15:00  产品评审会   25m后 │  │  ← 3px 彩色竖条 + Tabular 时间 + 标题 + 临近标记
│  │ ┃ 18:30        健身房            │  │  ← 单击单行原地展开地点/备注/可点链接
│  │ ┃ 全天         元旦调休放假       │  │
│  ╰──────────────────────────────────╯  │
│  明日 · 10:00 客户电话 (+2)            │  ← 未来 N 天内下一场预告（无后续日程则隐藏）
╰────────────────────────────────────────╯
```

#### 态 C：完整展开态（迷你月历 + 选中日日程，约 `310–385px`）

```text
╭────────────────────────────────────────╮
│  12月28日 周一  十一月十九    ↻  ≡  ▴  │  ← 顶部收起箭头可一键折回态 A，切视图可直切态 B
│  ╭──────────────────────────────────╮  │
│  │  ‹     2026年 12月    今天     › │  │
│  │  [ 6×7 迷你月历 + 彩色微横线 ]     │  │  ← 选中日玻璃胶囊高亮，切换日期即时刷新下方列表
│  ╰──────────────────────────────────╯  │
│  12月28日 周一 · 3项日程               │  ← 选中日分栏抬头
│  ╭──────────────────────────────────╮  │
│  │ ┃ 14:00-15:00  产品评审会   25m后 │  │
│  │   📍 3F 会议室B                  │  │  ← 展开单条日程：地点 / 备注摘要(最多3行)
│  │   🔗 meet.example.com/abc        │  │  ← 提取的 http/https 链接（点击默认浏览器打开）
│  │ ┃ 18:30        健身房            │  │
│  ╰──────────────────────────────────╯  │
╰────────────────────────────────────────╯
```

### 2.2 交互与状态机规则

| 触发操作 | 行为结果 |
| :--- | :--- |
| 态 A 点击任意日期格 | 若点击新日期 → 选中该日并展开至 **态 C**；若在态 C 再次点击当前已选中日期 → 平滑收起回 **态 A** |
| 点击顶部收起/展开箭头（`▾` / `▴`） | 态 A ↔ 态 C 切换（展开时默认选中今日或上次选中日） |
| 点击顶部视图切换图标（`≡` / `⊞`） | 切换默认收起模式（态 A `极简月历` ↔ 态 B `紧凑日程`），持久化写入 `CalendarConfig.DefaultViewMode` |
| 点击 `<` / `>` / `今天` | 切换展示月份或回到当前年月；若目标月份超出当前缓存窗口 `[WindowStart, WindowEnd]`，自动触发一次异步窗口扩展拉取 |
| 点击单条日程行 | 手风琴式原地展开/收起该条日程的地点、备注摘要与可点击外链（同一时间仅展开 1 条，避免列表过长） |
| 单日超过 4 条日程 | 默认展示前 4 条 + 底部「展开全部（共 N 项）」胶囊按钮；展开后容器设最大高度 `240px` 支持滚轮滚动 |
| 点击「未连接日历 · 前往设置」 | 直接打开 `SettingsWindow` 并自动定位至「日历同步」标签页 |
| 点击手动刷新按钮 `↻` | 强制忽略 `CTag`/`ETag` 缓存执行一次全源同步，按钮图标旋转反馈（防重入并发锁） |

### 2.3 视觉规范与氛围光规则
- **锐利字体规范**：严格遵循 `PROJECT_GUIDE.md`——所有 `≤12px` 正文、日期数字与日程时间统一使用 `TabularBodyTextStyle`（禁止 `DropShadowEffect`、`TextFormattingMode="Display"`、`NumeralAlignment="Tabular"`），确保 100%–200% DPI 清晰不发糊。
- **拖拽防冲突**：卡片内部所有可点击元素（月历日期格、切月按钮、今天、视图切换、刷新、日程行、外链、跳转设置按钮）均使用 WPF `<Button>` 或附加 `local:WidgetWindowBase.IsInteractiveControl="True"`，编辑模式拖拽空白区不误触，锁定模式（默认 `ClickThroughWhenLocked = false`）全部正常点击。
- **临近日程玻璃氛围光**：
  - 当 `Calendar.EnableImminentGlow == true` 且今日存在「正在进行（`StartLocal ≤ now < EndLocal`）」或「即将开始（`0 < StartLocal - now ≤ 60 min`）」的非全天日程时，取最紧迫那条日程的日历原生色（若非亮色则按温和亮度下限提亮），调用 `SetLensAmbientGlow(rgb, centerX: 0.25, centerY: 0.35, radiusScale: 1.05, strengthScale: 0.52)` 并在 `SoftBlur`/`HeavyAcrylic` 模式提供同步低透明度径向兜底光层；
  - 无临近日程或开关关闭时调用 `SetLensAmbientGlow(null)` 回归纯净深烟熏玻璃。

---

## 3. 架构分层与核心模块

### 3.1 `DesktopWidgets.Core`（纯 `net10.0`，零 WPF/Win32 依赖）

#### 1) 配置模型（`Config/AppConfig.cs`）
- `AppConfig` 新增：
  - `public WidgetPlacement CalendarWidget { get; set; } = new() { Enabled = true, ClickThroughWhenLocked = false };`
  - `public CalendarConfig Calendar { get; set; } = new();`
- `CalendarConfig` 结构：
  - `CalendarViewMode DefaultViewMode = CalendarViewMode.MinimalMonth`（`MinimalMonth` / `CompactAgenda` / `ExpandedMonthAgenda`）
  - `int RefreshMinutes = 15`（Normalize 裁剪至 `5..120`）
  - `int UpcomingDays = 7`（Normalize 裁剪至 `1..30`）
  - `bool WeekStartsOnMonday = true`
  - `bool ShowLunarDate = true`
  - `bool EnableImminentGlow = true`
  - `IcloudCalDavConfig Icloud`：
    - `bool Enabled = false`
    - `string AppleId = ""`
    - `string ProtectedAppPasswordBase64 = ""`（仅存 DPAPI 密文）
    - `string CachedPrincipalUrl = ""`
    - `string CachedCalendarHomeUrl = ""`
    - `List<string> DisabledCalendarIds = []`（存放取消勾选的日历 Id/Href）
  - `List<IcsSubscriptionConfig> Subscriptions = []`：
    - `string Id`、`string Name`、`string Url`、`string ColorHex = "#38BDF8"`、`bool Enabled = true`
- **无感迁移**：在 `AppConfig.Normalize()` 中完成非空补齐、颜色格式校验（不合法回退 `#38BDF8`）、重复 Subscription Id 去重与范围裁剪，**不递增 `GeneralConfig.CurrentConfigVersion`**，避免重置老用户主题与布局。

#### 2) 领域模型（`Models/CalendarModels.cs`）
- 枚举：`CalendarViewMode`、`CalendarProviderKind`（`IcloudCalDav`、`IcsSubscription`）、`CalendarSyncState`（`Unconfigured`、`Syncing`、`Synced`、`OfflineCached`、`AuthFailed`、`Error`）。
- 不可变记录：
  - `CalendarSourceInfo(string Id, string Name, string ColorHex, CalendarProviderKind ProviderKind, string? CTag, string? HttpETag, string? LastModified, bool IsEnabled)`
  - `CalendarEventItem(string Uid, string CalendarId, string CalendarName, string CalendarColorHex, string Title, DateTimeOffset StartLocal, DateTimeOffset EndLocal, bool IsAllDay, string? Location, string? Description, string? ActionUrl, string? SourceHref, string? ETag)`
  - `CalendarSnapshot(CalendarSyncState SyncState, string? StatusMessage, DateTimeOffset? LastSyncedUtc, DateOnly WindowStart, DateOnly WindowEnd, IReadOnlyList<CalendarSourceInfo> Sources, IReadOnlyList<CalendarEventItem> Events, string? DiscoveredPrincipalUrl = null, string? DiscoveredCalendarHomeUrl = null)`（`Discovered*Url` 供 `WidgetManager` 无副作用回写 `AppConfig` 缓存，保持同步服务无状态）
  - `CalendarDiscoveryResult(bool Success, string? ErrorMessage, bool IsAuthError, string? PrincipalUrl, string? CalendarHomeUrl, IReadOnlyList<CalendarSourceInfo> Calendars)`
  - 投影结果模型：`CalendarMonthCell`、`CalendarMonthGrid`、`CalendarAgendaProjection`（包含今日/选中日排序事件、下一场预告、临近日程及环境光 `RgbColor`）。

#### 3) 抽象接口（`Providers/IProviders.cs`）
- `ICredentialProtector`：
  - `string Protect(string plaintext);`
  - `string? Unprotect(string protectedBase64);`
- `ICalendarSyncService`：
  - `Task<CalendarDiscoveryResult> TestAndDiscoverIcloudAsync(string appleId, string appPassword, CancellationToken ct = default);`
  - `Task<CalendarSnapshot> SyncAsync(CalendarConfig config, DateOnly windowStart, DateOnly windowEnd, CalendarSnapshot? previousSnapshot, bool forceRefresh = false, CancellationToken ct = default);`

#### 4) 核心纯服务（`Services/`）
1. **`IcsParser.cs`**（RFC 5545 轻量解析器）
   - 执行 RFC 5545 折行展开（`\r\n ` / `\r\n\t` / `\n ` / `\n\t`）与属性解析（`NAME;PARAM=VAL:VALUE`，兼容带双引号参数值）；
   - 执行 RFC 文本反转义（`\,`、`\;`、`\\`、`\n`/`\N`）；
   - 解析 `VTIMEZONE`（记录各 `TZID` 的标准/夏令时偏移作为兜底）及全部 `VEVENT`（`UID`、`SUMMARY`、`DTSTART`、`DTEND`、`DURATION`、`RRULE`、`EXDATE`、`RECURRENCE-ID`、`STATUS`、`LOCATION`、`DESCRIPTION`、`URL`）；
   - **日期与时区解析**：
     - `VALUE=DATE` 或 8 位 `yyyyMMdd` → `IsAllDay = true`；缺失 `DTEND` 时默认占 1 天（`DTSTART + 1d`）；
     - 尾随 `Z` → UTC 转为指定目标时区（默认 `TimeZoneInfo.Local`）；
     - `TZID=...` → 优先调用 .NET 10 原生 `TimeZoneInfo.TryFindSystemTimeZoneById`（同时支持 IANA 如 `Asia/Shanghai` 与 Windows ID 如 `China Standard Time`），未命中则回退解析的 `VTIMEZONE` 固定偏移，再回退本地时区；
     - 无 `Z` 且无 `TZID` → 浮动本地时间。
   - **安全外链提取**：优先检查 `URL` 属性，其次从 `LOCATION` / `DESCRIPTION` 提取首个 `http://` 或 `https://` URL，经 `Uri.TryCreate` 严格校验 `Uri.UriSchemeHttp` / `Uri.UriSchemeHttps` 白名单，拒绝其他任意 Scheme。

2. **`RecurrenceExpander.cs`**（独立重复日程展开器）
   - 输入同一日历的原始 `ParsedVEvent` 列表（按 `UID` 分组）与目标时间窗口 `[windowStart, windowEnd]` + 目标 `TimeZoneInfo`；
   - 同 `UID` 下将带 `RECURRENCE-ID` 的子事件索引为覆写表；若某次实例被覆写且 `STATUS=CANCELLED`，则剔除该实例；否则用覆写事件的标题、时间、地点、备注替换原实例；
   - 完整展开 `RRULE`：支持 `FREQ=DAILY | WEEKLY | MONTHLY | YEARLY`、`INTERVAL`、`COUNT`、`UNTIL`、`BYDAY`（含正负序数如 `2MO`、`-1FR`）、`BYMONTHDAY`（含负日如 `-1` 月末）、`BYMONTH`、`WKST`；
   - 剔除匹配 `EXDATE` 集合的实例（支持全天日期比对与精确时间戳比对）；
   - 设置硬性安全上限（单条规则最多迭代 `5000` 次、单条规则窗口内最多生成 `500` 实例），彻底防止畸形 `.ics` 导致 CPU 死循环或内存膨胀。

3. **`CalDavXmlParser.cs`**（纯 `System.Xml.Linq` WebDAV/CalDAV 解析器）
   - 解析 `PROPFIND` 响应提取 `DAV:current-user-principal` 与 `caldav:calendar-home-set` 相对/绝对 Href；
   - 解析日历集合列表：仅保留 `DAV:resourcetype` 包含 `caldav:calendar` **且** `supported-calendar-component-set` 未排斥 `VEVENT`（显式包含 `VEVENT` 或为空）的日历，自动跳过旧版 `VTODO` 提醒事项集合与 Inbox/Outbox；
   - 归一化 `http://apple.com/ns/ical/` 下的 `calendar-color`（将 `#RRGGBBAA` 8 位色值截取为 `#RRGGBB`，缺失或异常时按日历 Id 稳定分配柔和调色板色）；
   - 解析 `cs:getctag` 与 `REPORT` 多状态响应中的每个 `<href>`、`<getetag>`、`<calendar-data>`。

4. **`CalDavSyncService.cs`**（iCloud CalDAV + ICS 同步协调器）
   - 构造函数接收 `ICredentialProtector` 与可选 `HttpMessageHandler`（生产环境创建独立 `SocketsHttpHandler` / `HttpClientHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All }`，单测直接注入 Mock Handler）；
   - **安全重定向策略**：封装 `SendWithTrustedRedirectAsync`，手动处理 `301/302/307/308`（最多 5 跳），**仅在目标 URL 为 `https` 且与原始 Host 相同或属于 `.icloud.com` 后缀时携带 `Authorization: Basic`**；若跳转到其他非信任域，自动剥离 `Authorization` 头；
   - **iCloud 同步流程**：
     1. 从 `ICredentialProtector.Unprotect` 解密 App 专用密码；若无缓存的 `CachedCalendarHomeUrl`（或遇到 `404/410`）则自动执行 3 步发现并回写缓存 URL；
     2. 向 `calendar-home-set` 发 `Depth: 1` `PROPFIND` 获取全部日历及其 `CTag`、`Name`、`ColorHex`；
     3. 跳过 `DisabledCalendarIds` 中被用户取消勾选的日历；
     4. 对已启用日历：若 `!forceRefresh` 且上次快照存在同日历、窗口完全覆盖 `[windowStart, windowEnd]` 且 `CTag` 一致，直接复用该日历上次缓存的事件，**零下载开销**；否则发 `REPORT calendar-query`（限定 `time-range` 为 `[windowStart, windowEnd]` UTC 范围）拉取 `calendar-data` 与 `getetag`，交给 `IcsParser` + `RecurrenceExpander` 展开；
     5. 遇 `401 Unauthorized` 立即标记 `CalendarSyncState.AuthFailed` 并返回（不清空历史缓存事件，供 UI 温和提示）。
   - **ICS 订阅流程**：
     - 并发拉取所有已启用的 `Subscriptions`（`webcal://` / `webcals://` 自动转为 `https://`）；
     - 若 `!forceRefresh` 且上次快照保留了 `HttpETag` / `LastModified` 且窗口被覆盖，附带 `If-None-Match` / `If-Modified-Since` 头；命中 `304 Not Modified` 直接复用上次解析结果；
     - 单个订阅或单个 iCloud 子日历失败时仅该源降级沿用旧缓存并在结果中附带非致命状态说明，不影响其他正常源。

5. **`CalendarCacheStore.cs`**
   - 缓存文件路径与 `ConfigStore` 保持便携模式一致：若 `.exe` 同目录存在 `config.json`，写 `.\cache\calendar-cache.json`，否则写 `%AppData%\DesktopWidgets\cache\calendar-cache.json`；
   - 写入采用 `.tmp` 原子替换；读取遇到文件不存在或 JSON 损坏时静默记录 `WARN` 并返回 `null`。

6. **`CalendarViewProjector.cs` 与 `LunarDateFormatter.cs`**
   - `CalendarViewProjector`：
     - `BuildMonthGrid(int year, int month, DateOnly today, DateOnly selectedDate, bool weekStartsOnMonday, IReadOnlyList<CalendarEventItem> events)` → 生成 42 格（6×7）数据，含跨天事件逐日映射与每格最多 3 色的去重微横线颜色数组；
     - `BuildAgenda(DateOnly targetDate, DateTimeOffset nowLocal, int upcomingDays, IReadOnlyList<CalendarEventItem> events)` → 产出选中日排序事件（全天置顶，其余按 `StartLocal`、`EndLocal`、`Title` 升序）、下一场未来预告，以及临近日程（正在进行或距开始 `≤ 60 分钟`）及玻璃微光 `RgbColor`。
   - `LunarDateFormatter`：封装 `.NET 10` 内置 `ChineseLunisolarCalendar`，安全处理支持年份边界（1901–2100）与闰月（如「闰六月初一」「十一月十九」「腊月初八」），零外部依赖。

---

### 3.2 `DesktopWidgets.Win32`（零 NuGet 依赖）

- **`System/DpapiCredentialProtector.cs`**：
  - 实现 `ICredentialProtector`；
  - 通过 `[DllImport("crypt32.dll", SetLastError = true)]` 调用 `CryptProtectData` / `CryptUnprotectData`，使用 `CRYPTPROTECT_UI_FORBIDDEN (0x1)` + 当前登录用户作用域（不设 `LOCAL_MACHINE`）+ 固定应用熵字节数组（`"DesktopWidgets.Calendar.DPAPI.v1"`）；
  - 每次调用后在 `finally` 中安全释放非托管堆内存（`Marshal.FreeHGlobal` 与 `LocalFree`），明文字节数组用 `CryptographicOperations.ZeroMemory` 归零；解码失败或损坏密文时记录 `WARN` 并返回 `null`，绝不抛未捕获异常。

---

### 3.3 `DesktopWidgets.App`（WPF 视图、协调器、托盘与设置页）

1. **`Views/CalendarWidget.xaml(.cs)`**
   - 继承 `WidgetWindowBase("calendar")`；`protected override bool HasClickAction => false;`（改由内部按钮与 `IsInteractiveControl="True"` 精确承接点击，避免整卡误触）；
   - 遵循 `CardRootBorderStyle`、`LiquidLensSheenBrush`、`TopCausticBrush`、`InnerGlassPillStyle`、`TabularBodyTextStyle`；
   - 暴露事件：`RefreshRequested`、`OpenSettingsRequested`、`ViewModeChanged(CalendarViewMode)`、`DateRangeNeeded(DateOnly start, DateOnly end)`；
   - 暴露方法：`ApplyLanguage(AppLanguage)`、`ApplyCalendarConfig(CalendarConfig)`、`UpdateSnapshot(CalendarSnapshot)`、`RefreshClock(DateTimeOffset nowLocal)`。

2. **`Services/WidgetManager.cs`**
   - 注入 `DpapiCredentialProtector`、`CalDavSyncService`、`CalendarCacheStore`；
   - 按 `PROJECT_GUIDE.md` 标准完成 6 处生命周期集成（字段、`ReconcileAllWidgets`、`GetAllOpenWidgets`、`GetPlacementForWidget("calendar")`、`ResetRightStackLayout`、`EstimateDefaultHeight("calendar" => 196)`）及 `ToggleBuiltInWidget("calendar")`、`ApplyLanguageToAllOpenWidgets`；
   - **启动秒出 & 定时调度**：
     - 启动时先在本地读取 `CalendarCacheStore.Load()` 并立刻渲染，再异步触发一次后台网络同步；
     - `_calendarSyncTimer`（间隔 `Calendar.RefreshMinutes` 分钟，受 `_scheduler.IsPaused` 控制，且 `AuthFailed` 状态自动暂停后台重试直到配置更新或用户点手动刷新）；
     - `_calendarClockTimer`（间隔 60 秒，纯本地计算，更新临近倒计时、跨零点自动切换「今日」与环境光，零网络开销）；
     - 暴露 `TestIcloudCalendarAsync(string appleId, string appPassword, CancellationToken ct)` 与 `OpenSettings(SettingsTab initialTab)` 供设置页与卡片调用；
     - 暴露 `ProtectCalendarPassword(string plaintext)` 供设置页保存时把用户新输入的 App 专用密码即时 DPAPI 加密写入草稿配置（若用户未修改密码框，则保留原 `ProtectedAppPasswordBase64`）。

3. **`Services/TrayController.cs`、`Views/SettingsWindow.xaml(.cs)`、`Localization/AppStrings.cs`**
   - `TrayController`：「显示小组件」子菜单增加「日历 / Calendar」勾选开关；
   - `SettingsWindow`：
     - 左侧导航新增 **「日历同步 / Calendar Sync」**（Fluent 图标 `&#xE787;`），包含：
       1. **iCloud CalDAV 卡片**：启用开关、Apple ID、`PasswordBox`（已保存时显示占位提示「已加密保存，留空则保持不变」）、App 专用密码简要指引 + 打开 `https://account.apple.com` 外链按钮、「测试连接并发现日历」按钮、带原生色圆点的已发现日历勾选列表；
       2. **ICS 订阅源卡片**：多条 `.ics / webcal://` 列表、新增/编辑/删除、名称、URL、预设色板选色与启用开关；
       3. **显示与刷新卡片**：默认视图模式下拉（极简月历 / 紧凑日程 / 完整展开）、刷新间隔（分钟）、预告天数、周一起始开关、显示离线农历开关、临近日程玻璃柔光开关；
     - 「卡片与布局」页新增「日历」开关与「锁定时完全穿透」开关；
   - `AppStrings.cs`：补齐全部中英文双语文案。

---

## 4. 错误处理、安全与边界条件

- **零明文凭据**：App 专用密码在内存中仅于解密发起单次 HTTP Basic 请求时短暂驻留，磁盘 `config.json` 仅存 Windows DPAPI 密文；日志中严禁打印 `Authorization` 头、密码或带 Token 查询参数的私有 ICS 完整 URL（日志仅记录 Host 与脱敏路径）。
- **零崩溃降级**：网络超时（单次请求 15 秒超时）、DNS 失败、苹果节点 5xx、单个畸形 `.ics` 均本地捕获并局部降级为缓存，不清空界面、不弹错误框。
- **跨月动态补拉**：初始窗口 `[今天 - 45天, 今天 + 95天]`；当用户在迷你月历翻到窗口之外的月份时，自动以新月份为中心扩拉 `[目标月1日 - 15天, 目标月末 + 15天]` 并与缓存合并，加载态仅在顶部轻旋转刷新图标。
- **跨零点与系统休眠唤醒**：60 秒本地时钟刷新检测到本地日期变化时自动把“今日”圆环移到新一天，若原先停留在“旧今天”则平滑跟随至“新今天”。
- **外链点击安全**：点击日程详情里的链接仅允许 `http://` 和 `https://`，使用 `ProcessStartInfo { UseShellExecute = true }` 前二次校验 Scheme，杜绝恶意日历邀请触发本地文件或脚本执行。

---

## 5. 测试与验收计划

### 5.1 离线 xUnit 单元测试（`tests/DesktopWidgets.Tests/`）
1. **`IcsParserTests.cs`**：
   - RFC 5545 折行展开、中文 UTF-8 与 `\, \; \\ \n` 反转义；
   - 全天事件（单日/多日独占 `DTEND`、缺失 `DTEND` 回退 1 天）；
   - UTC `Z`、IANA `TZID`（如 `Asia/Shanghai`、`America/New_York`）、Windows `TZID`、`VTIMEZONE` 回退与浮动时间；
   - `DURATION`（如 `PT1H30M`、`P2D`）计算与 `http/https` 安全链接提取（验证拒绝 `file://`、`javascript:`）；
   - 畸形/截断 `.ics` 容错不抛异常。
2. **`RecurrenceExpanderTests.cs`**：
   - `DAILY`、`WEEKLY`（多 `BYDAY` + `WKST`）、`MONTHLY`（`BYMONTHDAY=-1` 与 `BYDAY=2MO/-1FR`）、`YEARLY` 展开准确性；
   - `COUNT` 与 `UNTIL` 截止边界；
   - `EXDATE` 单次剔除与 `RECURRENCE-ID` 单次改期及 `STATUS:CANCELLED` 覆盖；
   - 跨天多日事件展开与恶意畸形规则安全迭代上限验证。
3. **`CalDavXmlParserTests.cs` & `CalDavSyncServiceTests.cs`**：
   - 解析真实苹果 iCloud XML 响应：`principal`、`calendar-home-set`、`#RRGGBBAA` → `#RRGGBB` 归一化、`VEVENT`/`VTODO` 过滤、`CTag` 与 `calendar-data`；
   - Mock `HttpMessageHandler` 验证：`caldav.icloud.com → p123-caldav.icloud.com` 重定向保留 Basic Auth、非信任域重定向剥离 Basic Auth、`CTag` 一致跳过 `REPORT`、ICS `webcal://` 转换与 `304 Not Modified`、单源异常局部降级、以及 `401` 熔断状态。
4. **`CalendarViewProjectorAndLunarTests.cs`**：
   - 42 格月历生成（周一/周日起始）、跨天事件覆盖每一天、每格微横线最多 3 色去重；
   - 选中日日程排序（全天置顶 → 时间升序）、下一场预告、临近日程 `≤ 60 分钟` 及进行中环境光触发边界；
   - 离线农历常见日期与闰月格式化、`CalendarConfig` 归一化兼容旧配置、`CalendarCacheStore` 原子写入与损坏 JSON 降级。

### 5.2 构建与真机自检
- `dotnet build DesktopWidgets.sln -c Release -m:1`：**0 警告 0 错误**；
- `dotnet test tests\DesktopWidgets.Tests\DesktopWidgets.Tests.csproj -c Release --no-build`：**100% 通过**；
- 按 `PROJECT_GUIDE.md` 上线自检项核对：统一宽度（`240–360px` 缩放时 7 列月历网格自适应无裁切）、三态切换与单条日程展开自动弹开/回拢下方卡片、中英文热切换、`Win + D` 保活、实机接入 iCloud App 专用密码与公共节假日 `.ics` 验收，以及 `%AppData%\DesktopWidgets\logs\app.log` 无新增错误日志且无任何密码明文泄露。
