using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using DesktopWidgets.Core.Config;

namespace DesktopWidgets.App.Services;

public sealed class TrayController : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _lockItem;
    private readonly ToolStripMenuItem _sysItem;
    private readonly ToolStripMenuItem _mediaItem;
    private readonly ToolStripMenuItem _batteryItem;
    private readonly ToolStripMenuItem _weatherItem;
    private readonly Icon _generatedIcon;
    private bool _suppressChecks;

    public event Action? ToggleLockRequested;
    public event Action<string, bool>? WidgetToggleRequested;
    public event Action? RefreshAllRequested;
    public event Action? ResetLayoutRequested;
    public event Action? OpenSettingsRequested;
    public event Action? ExitRequested;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public TrayController()
    {
        _generatedIcon = CreateTrayIcon();

        _menu = new ContextMenuStrip();
        _lockItem = new ToolStripMenuItem("锁定卡片布局") { Font = new Font(_menu.Font, FontStyle.Bold) };
        _lockItem.Click += (_, _) => ToggleLockRequested?.Invoke();

        var widgetsMenu = new ToolStripMenuItem("显示小组件");
        _sysItem = CreateToggleItem("系统硬件监控", "system");
        _mediaItem = CreateToggleItem("音乐媒体控制", "media");
        _batteryItem = CreateToggleItem("无线设备电量", "battery");
        _weatherItem = CreateToggleItem("天气预报", "weather");
        widgetsMenu.DropDownItems.AddRange([_sysItem, _mediaItem, _batteryItem, _weatherItem]);

        var refreshItem = new ToolStripMenuItem("立即刷新全部数据");
        refreshItem.Click += (_, _) => RefreshAllRequested?.Invoke();

        var resetLayoutItem = new ToolStripMenuItem("重置为右侧齐平纵列");
        resetLayoutItem.Click += (_, _) => ResetLayoutRequested?.Invoke();

        var settingsItem = new ToolStripMenuItem("打开设置...");
        settingsItem.Click += (_, _) => OpenSettingsRequested?.Invoke();

        var exitItem = new ToolStripMenuItem("退出 DesktopWidgets");
        exitItem.Click += (_, _) => ExitRequested?.Invoke();

        _menu.Items.AddRange(
        [
            _lockItem,
            new ToolStripSeparator(),
            widgetsMenu,
            refreshItem,
            resetLayoutItem,
            settingsItem,
            new ToolStripSeparator(),
            exitItem
        ]);

        _notifyIcon = new NotifyIcon
        {
            Icon = _generatedIcon,
            Text = "DesktopWidgets",
            ContextMenuStrip = _menu,
            Visible = true
        };

        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                ToggleLockRequested?.Invoke();
            }
        };
        _notifyIcon.DoubleClick += (_, _) => OpenSettingsRequested?.Invoke();
    }

    public void SyncState(AppConfig config)
    {
        _suppressChecks = true;
        try
        {
            var locked = config.General.LayoutLocked;
            _lockItem.Text = locked ? "🔓 解锁卡片（进入拖拽编辑）" : "🔒 锁定卡片（开启防误触）";
            _notifyIcon.Text = locked
                ? "DesktopWidgets - 已锁定（左键解锁）"
                : "DesktopWidgets - 编辑模式（左键锁定）";

            _sysItem.Checked = config.SystemMonitor.Enabled;
            _mediaItem.Checked = config.MediaWidget.Enabled;
            _batteryItem.Checked = config.BatteryWidget.Enabled;
            _weatherItem.Checked = config.WeatherWidget.Enabled;
        }
        finally
        {
            _suppressChecks = false;
        }
    }

    public void ShowBalloon(string title, string message)
    {
        try
        {
            _notifyIcon.ShowBalloonTip(2500, title, message, ToolTipIcon.Info);
        }
        catch { }
    }

    private ToolStripMenuItem CreateToggleItem(string text, string widgetId)
    {
        var item = new ToolStripMenuItem(text) { CheckOnClick = true };
        item.CheckedChanged += (_, _) =>
        {
            if (!_suppressChecks)
            {
                WidgetToggleRequested?.Invoke(widgetId, item.Checked);
            }
        };
        return item;
    }

    private static Icon CreateTrayIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        using var bgBrush = new SolidBrush(Color.FromArgb(235, 22, 28, 38));
        using var accentBrush = new SolidBrush(Color.FromArgb(255, 92, 200, 255));
        using var subtleBrush = new SolidBrush(Color.FromArgb(220, 225, 236, 248));

        FillRoundedRect(g, bgBrush, new RectangleF(1, 1, 30, 30), 7);
        FillRoundedRect(g, accentBrush, new RectangleF(6, 6, 9, 9), 2.5f);
        FillRoundedRect(g, subtleBrush, new RectangleF(17, 6, 9, 9), 2.5f);
        FillRoundedRect(g, subtleBrush, new RectangleF(6, 17, 20, 9), 2.5f);

        var hIcon = bmp.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    private static void FillRoundedRect(Graphics g, Brush brush, RectangleF rect, float radius)
    {
        using var path = new GraphicsPath();
        var d = radius * 2;
        path.AddArc(rect.Left, rect.Top, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Top, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.Left, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        g.FillPath(brush, path);
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _generatedIcon.Dispose();
    }
}
