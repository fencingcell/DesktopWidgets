# DesktopWidgets

轻量级 Windows 11 原生液态玻璃桌面小组件（.NET 10 + WPF），专为配合 **Wallpaper Engine** 叠加在任意动态壁纸之上而设计。

## 特性亮点
- **原生 GPU 液态玻璃材质**：基于 Windows 原生 `d3dcompiler_47.dll` 运行时编译的 HLSL `ps_3_0` 着色器，实时采样 Wallpaper Engine 动态背景实现 24px 同心超圆角折射、RGB 色散、边缘菲涅尔高光、动态追踪内部环境光与弹簧物理悬停交互。
- **独立解耦、不挑壁纸**：作为独立置底透明窗口叠加在 Wallpaper Engine 上方、普通应用下方；支持 Windows 11 24H2 / 25H2 `Win + D` 保活，且**完全兼容隐藏 Windows 桌面图标**。
- **统一宽度、自动避让与空缺补位**：所有卡片共享全局 `CardWidth`（默认 `280px`，设置内 `240–360px` 可调），拖拽编辑自动边缘磁吸；任意卡片高度变化或空闲自动隐藏时，同列下方卡片以弹簧动画自动弹开或上移补位，零重叠、零空洞。
- **中 / 英文实时切换与明暗玻璃设置**：设置窗口左下角一键切换 `中文 | EN`，所有卡片、托盘菜单、天气/天象描述实时生效。设置窗口默认跟随 Windows，可独立选择明亮或深色。
- **按需刷新**　保持原分辨率的玻璃折射，稳定布局下仅向 WPF 写入卡片及折射边缘所需的背景。所有卡片都确认被遮挡、锁屏或息屏时暂停采样，重新显示时立即请求新帧。全屏休眠遵循设置，运行无需管理员权限。
- **中键下拉快速搜索（Spotlight）**：在桌面空白处按住**鼠标中键往下拉**，跟手阻尼滑出液态玻璃搜索胶囊、松手聚焦输入（上拉可取消，点击桌面空白处或切换窗口即时退出）。支持懒加载本机应用启动（开始菜单 / 桌面 / Microsoft Store UWP + 模糊缩写匹配与常用加权）、纯离线数学计算器（回车复制）、网页搜索与引擎短前缀（`g `/`b `/`bd `/`gh `/`bl `）及网址直达；默认仅桌面生效避开浏览器与 3D 软件中键操作，设置页可开启「全局可用（全屏自动禁用）」与备用快捷键，未唤出时保持零空闲开销且绝不记录搜索词。
- **七大内置小组件 + 自定义 JSON API**：
  1. **系统硬件监控**：CPU / GPU 占用率与智能变色温度徽章（NVIDIA NVML 直读 + 核显/AMD/Intel 走任务管理器同款 `D3DKMT` WDDM 温度 + PDH 高精度热区）、整机实时功耗（`Energy Meter` 自动扣除快充功率 / 离电电池功率 / 台式机芯片功耗回退）、内存、实时网速；单击直达任务管理器。
  2. **音频控制中心**：纯原生 Windows Core Audio COM（零外部依赖）实时同步主音量、一键切换输出设备、麦克风静音状态与互斥展开式分应用独立音量混音，支持滚轮微调。
  3. **音乐播放 / 媒体控制**：Windows 原生 SMTC 联动（兼容网易云、QQ 音乐、Spotify、浏览器等），支持高清封面智能去白边裁剪、专辑环境光、进度条与切歌控制，支持无播放时自动隐藏并自动收拢下方卡片。
  4. **无线设备剩余电量**：多协议可扩展管线（罗技 2.4G HID++ 2.0 + ATK/VXE 2.4G + Xbox/DualSense 手柄 + 蓝牙 PnP + BLE GATT `0x180F` + 通用 HID），内置无线设备诊断面板，支持自定义短别名与隐藏单设备。
  5. **日月轨迹与月相**：纯离线 NOAA 太阳高度角与 Meeus 月相计算，实时呈现昼夜穹顶轨迹、黄金时刻、8 大矢量月相、跨午夜日出/日落倒计时与追随天体的玻璃内部环境光；单击展开详细天象。
  6. **天气预报与自定义 API**：自动按本机公网 IP 识别地区（Open-Meteo + `wttr.in` 容错），单击直达 MSN / 中国天气网 / Windy 权威站点；支持自由新建多张自定义 JSON API 信息卡片。
  7. **日历同步（Calendar Sync）**：支持 **iCloud CalDAV 直连**（自动适配国际 `.icloud.com` 与国区 `.icloud.com.cn`，App 专用密码经 Windows 原生 DPAPI 加密）与 **多源 ICS（`.ics` / `webcal://`）订阅**；提供「极简月历（彩色微横线） / 紧凑日程 / 完整展开」三态切换、单条日程原地展开地点/备注/安全外链、离线农历、本地磁盘缓存与临近日程玻璃微光。

## 构建与运行

```powershell
# 编译 Release 版本
dotnet build DesktopWidgets.sln -c Release -m:1

# 运行全部单元测试
dotnet test tests\DesktopWidgets.Tests\DesktopWidgets.Tests.csproj -c Release

# 直接启动程序（或直接双击根目录 start-widgets.bat）
.\src\DesktopWidgets.App\bin\Release\net10.0-windows10.0.22621.0\DesktopWidgets.exe
```

## 日常操作
- **首次启动默认处于「编辑模式」**（卡片带浅青色描边）：按住卡片空白处拖拽排版，靠近其他卡片会自动齐平吸附。
- **左键单击系统托盘图标**：一键切换「🔒 锁定布局」/「🔓 解锁拖拽」。
- **双击或右键系统托盘图标**：打开设置窗口（左下角一键切换 `中文 | EN`，可调玻璃质感、统一卡片宽度、主题色、城市定位、日历同步、自定义 API、无线设备诊断、卡片开关与开机自启等）。
- **配置文件路径**：`%AppData%\DesktopWidgets\config.json`（若在 `.exe` 同目录放置 `config.json` 则自动启用便携模式）；日志位于 `%AppData%\DesktopWidgets\logs\app.log`。
- **媒体歌词**：播放歌曲时点击媒体卡片右上角的歌词按钮。进入歌词视图后，切歌会自动匹配，带时间轴的歌词会逐行高亮。自己的 `.lrc` 优先读取，放在配置文件旁的 `lyrics` 目录，命名为 `歌手 - 歌名.lrc`，Windows 文件名不支持的字符用 `_` 替换。没有本地歌词时，按曲目信息查询无需密钥的 [LRCLIB](https://lrclib.net/docs)，结果以 `.lrc` 或 `.txt` 缓存在 `lyrics/lrclib`，方便离线重用。可在「设置 → 卡片与布局」中配置 [Musixmatch](https://www.postman.com/musixmatch-dev/musixmatch-apis/overview) 作为备用来源。

## 开发标准与二次扩展
- **统一 UI 与布局设计规范（基于 Apple HIG Layout）**：所有新小组件与界面改版须统一参照 [docs/design-system.md](./docs/design-system.md)（权威参考：[Apple HIG · Layout](https://developer.apple.com/design/human-interface-guidelines/layout)）。
- **媒体歌词匹配与排障维护手册**：Apple Music SMTC 曲目字段解析、LRCLIB 匹配评分与排查经验见 [docs/lyrics-matching-maintenance.md](./docs/lyrics-matching-maintenance.md)。
- **性能优化方案与实测记录**：有关 P0 的实现范围、性能数据和复测步骤，请参阅 [docs/superpowers/plans/2026-12-28-desktop-widgets-performance.md](./docs/superpowers/plans/2026-12-28-desktop-widgets-performance.md)。
- **工程标准与新组件开发指南**：如需了解完整项目标准、Win11 液态玻璃 GPU 着色器、免提权硬件/温控/功耗/CoreAudio 采集原理，以及后续如何扩展新小组件或新无线设备电量协议，请阅读 [PROJECT_GUIDE.md](./PROJECT_GUIDE.md)。
