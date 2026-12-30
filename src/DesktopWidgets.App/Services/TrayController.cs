using System.Drawing;
using System.Windows.Forms;
using DesktopWidgets.Core.Config;
using DesktopWidgets.Core.Localization;
using WpfApp = System.Windows.Application;

namespace DesktopWidgets.App.Services;

public sealed class TrayController : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _lockItem;
    private readonly ToolStripMenuItem _openSearchItem;
    private readonly ToolStripMenuItem _searchToggleItem;
    private readonly ToolStripMenuItem _widgetsMenu;
    private readonly ToolStripMenuItem _sysItem;
    private readonly ToolStripMenuItem _mediaItem;
    private readonly ToolStripMenuItem _audioItem;
    private readonly ToolStripMenuItem _batteryItem;
    private readonly ToolStripMenuItem _weatherItem;
    private readonly ToolStripMenuItem _sunMoonItem;
    private readonly ToolStripMenuItem _calendarItem;
    private readonly ToolStripMenuItem _refreshItem;
    private readonly ToolStripMenuItem _resetLayoutItem;
    private readonly ToolStripMenuItem _settingsItem;
    private readonly ToolStripMenuItem _exitItem;
    private readonly Icon _trayIcon;
    private bool _suppressChecks;

    public event Action? ToggleLockRequested;
    public event Action? OpenSearchRequested;
    public event Action<bool>? SearchToggleRequested;
    public event Action<string, bool>? WidgetToggleRequested;
    public event Action? RefreshAllRequested;
    public event Action? ResetLayoutRequested;
    public event Action? OpenSettingsRequested;
    public event Action? ExitRequested;

    public TrayController()
    {
        _trayIcon = LoadAppIcon();

        _menu = new ContextMenuStrip();
        _lockItem = new ToolStripMenuItem("Lock Layout") { Font = new Font(_menu.Font, FontStyle.Bold) };
        _lockItem.Click += (_, _) => ToggleLockRequested?.Invoke();

        _openSearchItem = new ToolStripMenuItem("Quick Search");
        _openSearchItem.Click += (_, _) => OpenSearchRequested?.Invoke();

        _searchToggleItem = new ToolStripMenuItem("Pull-Down Search") { CheckOnClick = true };
        _searchToggleItem.CheckedChanged += (_, _) =>
        {
            if (!_suppressChecks)
            {
                SearchToggleRequested?.Invoke(_searchToggleItem.Checked);
            }
        };

        _widgetsMenu = new ToolStripMenuItem("Widgets");
        _sysItem = CreateToggleItem("System Monitor", "system");
        _mediaItem = CreateToggleItem("Media Controls", "media");
        _audioItem = CreateToggleItem("Audio Control Center", "audio");
        _batteryItem = CreateToggleItem("Wireless Battery", "battery");
        _weatherItem = CreateToggleItem("Weather", "weather");
        _sunMoonItem = CreateToggleItem("Sun & Moon Arc", "sunmoon");
        _calendarItem = CreateToggleItem("Calendar", "calendar");
        _widgetsMenu.DropDownItems.AddRange([_sysItem, _mediaItem, _audioItem, _batteryItem, _weatherItem, _sunMoonItem, _calendarItem]);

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
            _openSearchItem,
            _searchToggleItem,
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
            Icon = _trayIcon,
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
            _openSearchItem.Text = s.TrayOpenSearch;
            _searchToggleItem.Text = s.TraySearchEnabled;
            _searchToggleItem.Checked = config.Search.Enabled;
            var tooltip = locked ? s.TrayLockedTooltip : s.TrayEditTooltip;
            _notifyIcon.Text = tooltip.Length > 63 ? tooltip[..63] : tooltip;

            _widgetsMenu.Text = s.TrayWidgetsSubmenu;
            _sysItem.Text = s.TraySysMonitor;
            _mediaItem.Text = s.TrayMedia;
            _audioItem.Text = s.TrayAudio;
            _batteryItem.Text = s.TrayBattery;
            _weatherItem.Text = s.TrayWeather;
            _sunMoonItem.Text = s.TraySunMoon;
            _calendarItem.Text = s.TrayCalendar;
            _refreshItem.Text = s.TrayRefreshAll;
            _resetLayoutItem.Text = s.TrayResetLayout;
            _settingsItem.Text = s.TrayOpenSettings;
            _exitItem.Text = s.TrayExit;

            _sysItem.Checked = config.SystemMonitor.Enabled;
            _mediaItem.Checked = config.MediaWidget.Enabled;
            _audioItem.Checked = config.AudioWidget.Enabled;
            _batteryItem.Checked = config.BatteryWidget.Enabled;
            _weatherItem.Checked = config.WeatherWidget.Enabled;
            _sunMoonItem.Checked = config.SunMoonWidget.Enabled;
            _calendarItem.Checked = config.CalendarWidget.Enabled;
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

    private static Icon LoadAppIcon()
    {
        try
        {
            var streamInfo = WpfApp.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"));
            if (streamInfo?.Stream is not null)
            {
                using var stream = streamInfo.Stream;
                return new Icon(stream, SystemInformation.SmallIconSize);
            }
        }
        catch { }

        try
        {
            var exePath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exePath))
            {
                var extracted = Icon.ExtractAssociatedIcon(exePath);
                if (extracted is not null)
                {
                    return extracted;
                }
            }
        }
        catch { }

        return (Icon)SystemIcons.Application.Clone();
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _trayIcon.Dispose();
    }
}
