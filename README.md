# DesktopWidgets

轻量级 Windows 11 原生透明桌面小组件（.NET 10 + WPF），专为配合 **Wallpaper Engine** 叠加在任意动态壁纸之上而设计。

## 特性亮点
- **独立解耦、不挑壁纸**：作为独立置底透明窗口叠加在 Wallpaper Engine 上方、普通应用下方；支持 Windows 11 24H2 / 25H2 `Win + D` 保活，且**完全兼容隐藏 Windows 桌面图标**。
- **统一宽度、齐平纵列**：所有卡片共享全局 `CardWidth`（默认 `280px`，设置内 `240–360px` 可调），默认沿主屏右侧按 `12px` 均匀间距纵向排成一列，拖拽编辑时自动边缘磁吸对齐。
- **零提权 & 游戏防掉帧**：全程免管理员权限（无 UAC 弹窗），全屏游戏 / 全屏视频时自动休眠暂停轮询与重绘。
- **四大核心小组件**：
  1. **系统硬件监控**：CPU / GPU 占用率、GPU 温度（NVIDIA NVML 免提权直读，AMD/Intel 自动回退 PDH GPU Engine）、内存、实时网速。
  2. **音乐播放信息 / 媒体控制**：Windows 原生 SMTC 联动（兼容网易云、QQ 音乐、Spotify、浏览器等），支持专辑封面、进度条与切歌控制，可选无播放时自动隐藏。
  3. **无线设备剩余电量**：多协议可扩展管线（Windows 蓝牙 PnP + BLE GATT `0x180F` + Xbox/DualSense 手柄 + 罗技 2.4G HID++ 2.0 + 通用 HID），内置无线设备诊断面板，支持改短别名与隐藏单设备。
  4. **天气与自定义 API 卡片**：默认接入免费免 Key 的 Open-Meteo 天气预报；支持新建多张自定义 JSON API 信息卡片（点路径/数组提取 + 断网缓存容错 + 设置内实时测试解析）。

## 构建与运行

```powershell
# 编译 Release 版本
dotnet build DesktopWidgets.sln -c Release

# 运行单元测试
dotnet test tests\DesktopWidgets.Tests\DesktopWidgets.Tests.csproj -c Release

# 直接启动程序（或直接双击根目录 start-widgets.bat）
.\src\DesktopWidgets.App\bin\Release\net10.0-windows10.0.22621.0\DesktopWidgets.exe
```

## 日常操作
- **首次启动默认处于「编辑模式」**（卡片带浅青色描边）：按住卡片空白处拖拽排版，靠近其他卡片会自动齐平吸附。
- **左键单击系统托盘图标**：一键切换「🔒 锁定布局（开启防误触与鼠标穿透）」/「🔓 解锁拖拽」。
- **双击或右键系统托盘图标**：打开设置窗口（外观主题、统一卡片宽度、透明度/毛玻璃、城市搜索、自定义 API、无线设备诊断、开机自启等）。
- **配置文件路径**：`%AppData%\DesktopWidgets\config.json`（若在 `.exe` 同目录放置 `config.json` 则自动启用便携模式）；日志位于 `%AppData%\DesktopWidgets\logs\app.log`。

## 开发标准与二次扩展
如需了解完整项目标准、Win11 液态玻璃 GPU 着色器与硬件采集原理，以及后续如何扩展新小组件或新无线设备电量协议，请阅读 [PROJECT_GUIDE.md](./PROJECT_GUIDE.md)。
