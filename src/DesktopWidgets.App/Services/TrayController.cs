using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using DesktopWidgets.Core.Config;
using DesktopWidgets.Core.Localization;

namespace DesktopWidgets.App.Services;

public sealed class TrayController : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _lockItem;
    private readonly ToolStripMenuItem _widgetsMenu;
    private readonly ToolStripMenuItem _sysItem;
    private readonly ToolStripMenuItem _mediaItem;
    private readonly ToolStripMenuItem _batteryItem;
    private readonly ToolStripMenuItem _weatherItem;
    private readonly ToolStripMenuItem _refreshItem;
    private readonly ToolStripMenuItem _resetLayoutItem;
    private readonly ToolStripMenuItem _settingsItem;
    private readonly ToolStripMenuItem _exitItem;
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
        _lockItem = new ToolStripMenuItem("Lock Layout") { Font = new Font(_menu.Font, FontStyle.Bold) };
        _lockItem.Click += (_, _) => ToggleLockRequested?.Invoke();

        _widgetsMenu = new ToolStripMenuItem("Widgets");
        _sysItem = CreateToggleItem("System Monitor", "system");
        _mediaItem = CreateToggleItem("Media Controls", "media");
        _batteryItem = CreateToggleItem("Wireless Battery", "battery");
        _weatherItem = CreateToggleItem("Weather", "weather");
        _widgetsMenu.DropDownItems.AddRange([_sysItem, _mediaItem, _batteryItem, _weatherItem]);

        _refreshItem = new ToolStripMenuItem("Refresh All");
        _refreshItem.Click += (_, _) => RefreshAllRequested?.Invoke();

        _resetLayoutItem = new ToolStripMenuItem("Reset Layout");
        _resetLayoutItem.Click += (_, _) => ResetLayoutRequested?.Invoke();

        _settingsItem = new ToolStripMenuItem("Settings...");
        _settingsItem.Click += (_, _) => OpenSettingsRequested?.Invoke();

        _exitItem = new ToolStripMenuItem("Exit");
        _exitItem.Click += (_, _) => ExitRequested?.Invoke();

        _menu.Items.AddRange(
        [
            _lockItem,
            new ToolStripSeparator(),
            _widgetsMenu,
            _refreshItem,
            _resetLayoutItem,
            _settingsItem,
            new ToolStripSeparator(),
            _exitItem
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
            var s = AppStrings.For(config.General.Language);
            var locked = config.General.LayoutLocked;

            _lockItem.Text = locked ? s.TrayUnlockMenu : s.TrayLockMenu;
            var tooltip = locked ? s.TrayLockedTooltip : s.TrayEditTooltip;
            _notifyIcon.Text = tooltip.Length > 63 ? tooltip[..63] : tooltip;

            _widgetsMenu.Text = s.TrayWidgetsSubmenu;
            _sysItem.Text = s.TraySysMonitor;
            _mediaItem.Text = s.TrayMedia;
            _batteryItem.Text = s.TrayBattery;
            _weatherItem.Text = s.TrayWeather;
            _refreshItem.Text = s.TrayRefreshAll;
            _resetLayoutItem.Text = s.TrayResetLayout;
            _settingsItem.Text = s.TrayOpenSettings;
            _exitItem.Text = s.TrayExit;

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
