# 媒体歌词匹配规范与排查维护手册（Apple Music & LRCLIB）

- **最后更新**：2026-12-29
- **适用范围**：`DesktopWidgets` 媒体控制卡片（`MediaWidget`）歌词自动匹配、本地缓存与多源降级链路

> 本文档沉淀 Windows 版 Apple Music 经由 SMTC 推送的曲目字段特征、LRCLIB 匹配与评分规则，以及真实排查中暴露的共性问题与处理边界，供后续维护和扩展歌词来源时直接查阅。

---

## 1. 模块分工与数据流

| 模块 / 文件 | 职责 | 关键边界 |
| :--- | :--- | :--- |
| `src/DesktopWidgets.Win32/Providers/SmtcMediaProvider.cs` | 订阅 WinRT `GlobalSystemMediaTransportControlsSession`，采集 `Title`、`Artist`、`AlbumTitle`、`SourceAppUserModelId`、`Position`、`Duration`、`LastUpdatedTime` | 播放时间基准采用 `timeline.LastUpdatedTime`，避免元数据延迟读取导致高亮漂移 |
| `src/DesktopWidgets.App/Views/MediaWidget.Lyrics.cs` | 视图切换、请求去重与取消、24 秒外层超时护栏、125 ms 逐行高亮时钟、手动滚动与「回到当前句」 | 仅在歌词视图开启、正在播放、窗口可见、未自动隐藏且未被遮挡时启用时钟 |
| `src/DesktopWidgets.Core/Services/LyricsLookup.cs` | 统一编排：Apple Music 字段拆分 → 本地 `.lrc` → `lyrics/lrclib` 缓存 → LRCLIB → 可选 Musixmatch；负责缓存哈希命名与原子写盘 | 零 WPF / Win32 依赖；严禁在日志或异常消息中暴露 Musixmatch API Key |
| `src/DesktopWidgets.Core/Services/LrclibLyricsClient.cs` | 调用 LRCLIB 公开读取接口（`/api/get`、`/api/v2/search`、`/api/get/{id}`），执行评分、平局拒选、429 退避与 20 秒总时限控制 | 不依赖任何 API Key；通过构造注入的委托完成简繁转换 |
| `src/DesktopWidgets.Win32/System/ChineseTextMapper.cs` | 封装 `kernel32.dll` `LCMapStringEx` 提供简繁双向映射（`zh-CN` `0x02000000` / `zh-TW` `0x04000000`） | 由 `WidgetManager` 在 `App` 层以委托注入 `LyricsLookup`，保持 `Core` 纯净 |
| `src/DesktopWidgets.Core/Models/LyricsDocument.cs` | 解析 `.lrc` 时间戳、多时间标签复用、`[offset]` 偏移、同时间戳双语行合并及二分定位当前句 | 纯文本（无时间戳）返回 `IsTimed = false`，不启用自动滚动高亮 |

---

## 2. Windows 版 Apple Music 曲目字段实测特性（SMTC）

Windows 平台的媒体接口（SMTC）不提供标准歌词字段，所有自动匹配都依赖播放器写入的曲目元数据。实测 Windows 版 Apple Music（`SourceAppUserModelId` 前缀为 `AppleInc.AppleMusicWin_`）存在以下四类典型特性：

### 2.1 `Artist` 合并了歌手与专辑，且 `AlbumTitle` 常为空

- **实测原始字段**：
  - `Artist = "Adele — 25"`，`AlbumTitle = ""`
  - `Artist = "Em Beihold — Numb Little Bug (Piano Version) - Single"`，`AlbumTitle = ""`
  - `Artist = "孙燕姿 — 克卜勒"`，`AlbumTitle = ""`
- **分隔符特征**：使用带左右各一个普通空格的中文/英文全角破折号 em-dash：`" — "`（Unicode `U+2014`）。
- **处理规则**（`LyricsLookup.SplitAppleMusicCredits`）：
  1. **严格限定来源**：仅当 `track.SourceAppId` 以 `AppleInc.AppleMusicWin_` 开头（忽略大小写）时才执行拆分，避免误伤其他播放器中带破折号的真实艺人名。
  2. **两种分支**：
     - 若 `Album` 为空：按 `Artist` 中**首个** `" — "` 拆分为 `Artist` 与 `Album`；
     - 若 `Album` 非空：仅当 `Artist` 以 `" — " + Album` 结尾（忽略大小写）时剥离尾部专辑后缀。
  3. **空值保护**：拆分后两侧 `Trim()` 均非空才替换，否则保留原始字段。
- **历史本地文件兼容**：本地手动 `.lrc` 优先查找拆分后的 `歌手 - 歌名.lrc`；若未命中且拆分改变了 `Artist`，再回退检查未拆分旧命名 `原始Artist - 歌名.lrc`，避免老用户已有文件失效。

### 2.2 歌名包含版本后缀，不可粗暴裁剪

- 例如 `Title = "Numb Little Bug (Piano Version)"`，对应单曲专辑 `Album = "Numb Little Bug (Piano Version) - Single"`。
- **维护红线**：不要为了提升召回率而直接删去歌名括号内的版本标记（如 `Piano Version`、`Live`、`Acoustic`、`Remix`）。不同编曲的停顿、前奏和时长差异很大，误把原版时间轴套到钢琴版或现场版会导致全程歌词错位。

### 2.3 简繁体与中文/罗马字署名不一致

- 中文区 Apple Music 常下发**简体歌名 + 中文歌手名**（如 `Title = "天使的指纹"`、`Artist = "孙燕姿"`、`Album = "克卜勒"`、`DurationSeconds = 245`）。
- LRCLIB 社区曲库中收录的对应同步歌词条目，往往保存为**繁体歌名 + 英文/罗马字歌手名**（如 `trackName = "天使的指紋"`、`artistName = "Yanzi Sun"` 或 `"Stefanie Sun"`、`albumName = "克卜勒"`、`duration = 245.0`）。
- 单纯依赖精确查询或 `track_name + artist_name` 搜索会直接漏掉这类条目，必须借助简繁等价与受控跨文字兜底策略（见第 4 节）。

### 2.4 时间轴更新不应取消在途歌词请求

- `MediaWidget.RefreshLyrics` 构造的 `LyricsTrack` 仅包含 `(Title, Artist, Album, DurationSeconds, SourceAppId)`，不包含实时播放位置 `Position`。
- 只有当 `LyricsTrack` 发生值变化（切歌、关闭/开启歌词视图、强制刷新）时，才取消旧的 `CancellationTokenSource` 并发起新请求；播放秒数递增不会打断正在等待的 LRCLIB 网络查询。

---

## 3. 查找顺序与本地缓存策略

查询按以下严格顺序执行，命中即止：

1. **用户手动 `.lrc`（最高优先级，始终覆盖在线结果）**
   - 目录：`%AppData%\DesktopWidgets\lyrics\`（便携模式位于 `config.json` 同目录 `lyrics\`）。
   - 命名：`{Artist} - {Title}.lrc`（Windows 非法文件名字符统一替换为 `_`）；若发生 Apple Music 拆分且首选未命中，回退检查 `{OriginalArtist} - {Title}.lrc`。
   - 文件大小上限：`256 KB`。
2. **LRCLIB 本地缓存**
   - 目录：`lyrics\lrclib\`。
   - 优先读取 `.lrc`（带时间轴），其次读取 `.txt`（纯文本）。
   - **缓存键设计**（`LyricsLookup.GetCachePath`）：
     - 将标准化后的 `{ Title, Artist, Album, DurationSeconds }` 序列化为 JSON，计算 SHA-256 并取前 24 位十六进制；
     - 文件名为 `{SafeName} [{hash24}].lrc`（或 `.txt`），其中 `SafeName` 最长截断至 60 字符并避开 UTF-16 高代理项拆断；
     - **设计意图**：确保同名歌曲的录音室版、现场版、钢琴版独立缓存，互不覆盖。
3. **LRCLIB 在线匹配并原子落盘**
   - 命中后按同步/纯文本分别写入 `.lrc` 或 `.txt`；
   - **原子写盘**（`SaveLyricsFileAsync`）：先写同目录随机 `.tmp` 临时文件，校验未取消后执行 `File.Move(temp, path, overwrite: true)`，`finally` 清理临时文件。切歌取消绝不留下半写入文件；磁盘只读或目录冲突时静默忽略写盘失败，仍正常展示本次查得的歌词。
4. **Musixmatch 备用来源（可选）**
   - 仅当用户在设置中配置了 API Key（本地 Windows DPAPI 加密保存），且前面均未命中时调用；
   - 若 Musixmatch 也返回 `NoMatch`，最终保留 LRCLIB 阶段的状态（如 `TimedOut` 或 `SourceUnavailable`），便于准确诊断。

---

## 4. LRCLIB 匹配规则、评分与容错细节

### 4.1 HTTP 规范与限流退避

- **基地址**：`https://lrclib.net/`（公开只读 API，无需密钥）。
- **请求头**：`User-Agent: DesktopWidgets/<version> (+https://github.com/fencingcell/DesktopWidgets)`。
- **客户端保护**：禁用自动重定向（`AllowAutoRedirect = false`），响应体缓存上限 `1 MB`。
- **429 限流退避**：收到 `HTTP 429 Too Many Requests` 时读取 `Retry-After`（缺失时默认退避 1 分钟），写入 `_retryAfterUtcTicks`；退避窗口内直接短路返回 `SourceUnavailable`，不再连续请求接口。

### 4.2 三层超时防线与 UI 状态区分

实测 LRCLIB 服务在网络通畅时，部分冷门或长查询仍可能需要 **5.9–6.1 秒**才返回完整响应。因此与 Musixmatch 的 `6s` 客户端隔离，建立三层超时边界：

| 层级 | 位置 | 时限 | 行为与结果 |
| :--- | :--- | :--- | :--- |
| 单次 HTTP 请求 | `LyricsLookup.SharedLrclibHttpClient` | **12 秒** | 允许慢响应完整读完正文，避免 6 秒截断 |
| 单曲全链路查找 | `LrclibLyricsClient.FindAsync` | **20 秒** | 覆盖精确查询 → 常规搜索 → 简繁兜底 → 拉取详情全流程；超限抛出取消并映射为 `LyricsState.TimedOut` |
| UI 侧总护栏 | `MediaWidget.LoadLyricsAsync` | **24 秒** | 兜底防止异常挂起；超时后取消在途令牌并在原歌词区显示「歌词查询超时 / Lyrics search timed out」 |

状态语义严格区分：
- `Loading`：正在匹配歌词；
- `Ready`：已取得带时间轴或纯文本歌词；
- `NoMatch`：接口正常响应但无明确匹配条目（含平局拒选）；
- `TimedOut`：请求超过时限，可切歌或稍后重试；
- `SourceUnavailable`：网络不可达、服务异常或命中 429 限流（此时在歌词区展示「歌词设置」入口）。

### 4.3 四阶段匹配流水线

```text
[1] 精确签名查询 /api/get?track_name&artist_name&album_name&duration
    │  条件：0 < DurationSeconds <= 3600 且 Album 非空
    ├─ 命中同专辑且 Score >= 9（时长差 <= 1s）────────────────────────▶ 直接返回
    ├─ 命中同专辑但 Score == 8（时长差 2s）───▶ 暂存 exactMatch 兜底 ──┐
    └─ 404 / 单次超时 / JSON 错误 / 非 429 HTTP 失败（ReadSignatureAsync 吞错）│
                                                                      ▼
[2] 常规目录搜索 /api/v2/search?track_name&artist_name（allowRomanizedArtist = false）
    │  过滤 hasSyncedLyrics || hasPlainLyrics，按 MatchScore 降序去重取前 2 名
    ├─ 有唯一最高分（且高于 exactMatch）───────────────────────────────▶ [4] 拉取详情
    └─ 无候选，且 exactMatch == null、DurationSeconds > 0、Album 非空
                                                                      ▼
[3] 简繁 / 跨中英罗马字兜底搜索 /api/v2/search?track_name（allowRomanizedArtist = true）
    │  歌名含汉字时先转繁体（原词已是繁体则转简体）搜一次；无结果且词形不同时再搜原词
    └─ 有唯一最高分 ──────────────────────────────────────────────────▶ [4] 拉取详情
                                                                      ▼
[4] 唯一性校验与详情复核 /api/get/{id}
    │  • 若前 2 名平局（best[0].Score == best[1].Score）：拒绝猜测，回退 exactMatch 或 NoMatch
    │  • 拉取完整记录，复核 id 一致且 MatchScore >= best[0].Score
    │  • 优先解析 syncedLyrics（IsTimed = true），次选 plainLyrics（IsTimed = false）
```

### 4.4 `MatchScore` 过滤与打分规则

1. **文本标准化（`SameText`）**：
   - 先做 `Trim().Normalize(NormalizationForm.FormKC).ToUpperInvariant()` 精确比较；
   - 若未命中且双方均包含汉字（`U+3400–U+9FFF`），通过注入的 `toSimplifiedChinese` 统一转为简体后再比较（解决「指纹」vs「指紋」、「专辑」vs「專輯」等差异）。
2. **硬性前置排除**：
   - `instrumental == true` 直接剔除（避免纯音乐/伴奏占位覆盖正常词条）；
   - 歌名不满足 `SameText(track.Title, entry.trackName)` 直接剔除。
3. **时长与专辑约束**：
   - 当 `track.DurationSeconds > 0`：候选必须有正数值 `duration`，且 `|duration - track.DurationSeconds| <= 2` 秒；
   - 当 `track.DurationSeconds <= 0` 且已知专辑：候选必须同专辑（`sameAlbum == true`）。
4. **歌手核验（`SameArtist` 与跨文字兜底）**：
   - **直接匹配**：`SameText(expected, actual)`；
   - **重复署名兼容**：LRCLIB 存在诸如 `"Adele/Adele"` 的重复写入。将 `actual` 按 `'/'` 与 `','` 拆分并去空白后，仅当分段数 `> 1` 且**每一段都等于 `expected`** 时放行；若出现不同合作者（如 `"Example Artist/Guest Artist"`），绝不误认为独唱版；
   - **中文 ↔ 罗马字/英文跨写法放行**（仅在阶段 3 `allowRomanizedArtist == true` 启用）：必须**同时满足全部四项强约束**，严防同名翻唱误匹配：
     1. 歌名一致（支持简繁等价）；
     2. 专辑一致（`sameAlbum == true`，支持简繁等价）；
     3. 曲目时长已知且时长差 **`<= 1` 秒**；
     4. 双方构成 `IsChineseLatinPair`（一方含汉字，另一方不含汉字且含 ASCII 英文字母）。
5. **评分公式**：

```text
Score = (sameAlbum ? 10 : 0)
      - RoundAwayFromZero(|duration - DurationSeconds|)
      - (sameArtist ? 0 : 20)
```

- 同歌手同专辑且时长完全吻合：`+10`；差 1 秒：`+9`；差 2 秒：`+8`。
- 同歌手异专辑（同歌名且时长差 `≤ 2s`）：`0` 到 `-2`。
- 跨文字兜底（同专辑且时长差 `≤ 1s`）：`-10` 或 `-11`，永远排在同歌手候选之后，仅在无同歌手匹配且唯一最高分时胜出。

---

## 5. 实机排查案例复盘

以下三起真实排查均来自 Windows 版 Apple Music 与 LRCLIB 线上实测，直接塑造了现行规则：

| 案例特征 | SMTC 原始输入 | 失败现象与根因 | 现行修复与保障 |
| :--- | :--- | :--- | :--- |
| **案例 A：歌手专辑合并 + 重复署名** | `Title = "Hello"`<br>`Artist = "Adele — 25"`<br>`Album = ""` | 1. 整段 `"Adele — 25"` 被当成歌手名查询；<br>2. LRCLIB 中时长最接近的条目歌手字段为 `"Adele/Adele"`，精确比较不通过 | 1. 按 `AppleInc.AppleMusicWin_` + `" — "` 拆分 `Artist` 与 `Album`；<br>2. `SameArtist` 识别纯重复署名并排除含其他合作者的条目；<br>3. `/api/get` 时长差为 2 秒时不早停，继续搜索更近版本 |
| **案例 B：LRCLIB 慢响应截断** | `Title = "Numb Little Bug (Piano Version)"`<br>`Artist = "Em Beihold — Numb Little Bug (Piano Version) - Single"`<br>`Duration = 165s` | 字段完全匹配，但 `/api/get` 与 `/api/v2/search` 实际耗时约 **5.9–6.1 秒**，旧版共享 `HttpClient` 的 6 秒超时截断响应正文，被归类为服务不可用或持续加载失败 | 1. 为 LRCLIB 独立分配 `12s` `HttpClient`、内部 `20s` 截止时间、UI `24s` 护栏；<br>2. `ReadSignatureAsync` 捕获精确查询单次超时并继续目录搜索；<br>3. 新增 `LyricsState.TimedOut` 明确提示「歌词查询超时」 |
| **案例 C：简繁与中文/罗马字差异** | `Title = "天使的指纹"`<br>`Artist = "孙燕姿 — 克卜勒"`<br>`Duration = 245s` | LRCLIB 收录为 `trackName = "天使的指紋"`、`artistName = "Yanzi Sun"`、`albumName = "克卜勒"`、`duration = 245.0`；旧版带 `artist_name` 搜索且逐字比对，返回空结果 | 1. Win32 `ChineseTextMapper` 提供 `LCMapStringEx` 简繁转换并注入 `Core`；<br>2. 阶段 3 仅按简繁转换后的歌名搜索，在「同歌名 + 同专辑 + 时长差 ≤ 1s + 中/拉丁配对 + 无平局」五重校验下精准命中 ID `40425614` |

---

## 6. 后续排障步骤与维护红线

### 6.1 遇到单曲匹配异常的 4 步排查法

1. **先核对 SMTC 实际字段**：确认 `SourceAppId`、`Title`、`Artist`、`AlbumTitle`、`DurationSeconds`，检查是否存在新的播放器拼接格式（例如其他分隔符、全角连字符或空时长）。
2. **检查本地文件与缓存目录**：查看 `%AppData%\DesktopWidgets\lyrics\` 是否有手工 `.lrc` 抢先命中，或 `lyrics\lrclib\` 是否已缓存了旧版本结果（排查在线规则前可先移走对应缓存文件）。
3. **直连验证 LRCLIB 返回与耗时**：用与代码一致的 `User-Agent` 分别请求：
   - `https://lrclib.net/api/get?track_name=...&artist_name=...&album_name=...&duration=...`
   - `https://lrclib.net/api/v2/search?track_name=...&artist_name=...`
   - `https://lrclib.net/api/v2/search?track_name=...`（繁/简转换词）
   记录 HTTP 状态码、单次耗时以及候选条目的 `trackName / artistName / albumName / duration / instrumental / hasSyncedLyrics`。
4. **对照 `MatchScore` 规则定位原因**：依次核查是否因 `instrumental == true`、时长差 `> 2s`（跨文字 `> 1s`）、专辑名不符、双候选平局、429 限流窗口或总时限超限被过滤。

### 6.2 维护红线与回归验证

- **红线 1（宁缺毋滥）**：保持平局拒选策略，避免用模糊包含（`Contains`）或放宽时长容差去“硬凑”错误歌词。
- **红线 2（分层边界）**：任何操作系统文本转换或平台 API 只能放在 `DesktopWidgets.Win32`，以委托/接口注入 `DesktopWidgets.Core`。
- **红线 3（安全脱敏）**：单元测试、日志与文档中一律使用占位曲目/占位密钥（如 `Sample Track`、`Example Artist`、`example-key`），遵循根目录 `AGENTS.md`。
- **回归命令**（改动匹配逻辑后必跑）：

```powershell
dotnet build DesktopWidgets.sln -c Release -m:1
dotnet test tests\DesktopWidgets.Tests\DesktopWidgets.Tests.csproj -c Release --no-build --filter FullyQualifiedName~LyricsLookupTests
```
