using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using DesktopWidgets.Core.Config;
using DesktopWidgets.Core.Localization;
using DesktopWidgets.Core.Logging;
using DesktopWidgets.Core.Models;

namespace DesktopWidgets.App.Views;

public partial class BatteryWidget : WidgetWindowBase
{
    public sealed class BatteryRowViewModel
    {
        public string IconGlyph { get; init; } = "\uE702";
        public string Name { get; init; } = string.Empty;
        public int Percentage { get; init; }
        public string PercentText => $"{Percentage}%";
        public Visibility ChargingVisibility { get; init; } = Visibility.Collapsed;
        public System.Windows.Media.Brush LevelBrush { get; init; } = System.Windows.Media.Brushes.DeepSkyBlue;
    }

    private bool _hideWhenEmpty;
    private AppLanguage _language = AppLanguage.ZhCN;
    private int _lastCount;
    protected override bool HasClickAction => true;

    public BatteryWidget() : base("battery")
    {
        InitializeComponent();
        ApplyLanguage(AppLanguage.ZhCN);
    }

    public void ApplyLanguage(AppLanguage language)
    {
        _language = language;
        var s = AppStrings.For(language);
        BatteryTitleText.Text = s.BatteryTitle;
        EmptyText.Text = s.BatteryEmptyText;
        ToolTip = s.BatteryTooltip;
        CountText.Text = string.Format(s.BatteryCountFormat, _lastCount);
    }

    protected override void OnCardClicked()
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:bluetooth") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Open Bluetooth settings failed: {ex.Message}");
        }
    }

    public void UpdateDevices(IReadOnlyList<WirelessDeviceBattery> devices, int lowThreshold, bool hideWhenEmpty)
    {
        _hideWhenEmpty = hideWhenEmpty;
        _lastCount = devices.Count;
        CountText.Text = string.Format(AppStrings.For(_language).BatteryCountFormat, devices.Count);

        if (devices.Count == 0)
        {
            if (_hideWhenEmpty)
            {
                SetAutoHidden(true);
            }

            DevicesList.ItemsSource = null;
            EmptyText.Visibility = Visibility.Visible;

            if (!_hideWhenEmpty)
            {
                SetAutoHidden(false);
            }
            return;
        }

        EmptyText.Visibility = Visibility.Collapsed;

        var accent = TryFindResource("ProgressFillBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.DeepSkyBlue;
        var warn = TryFindResource("WarningBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.Orange;
        var danger = TryFindResource("DangerBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.OrangeRed;
        var success = TryFindResource("SuccessBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.LightGreen;

        var rows = devices.Select(d => new BatteryRowViewModel
        {
            IconGlyph = MapCategoryGlyph(d.Category),
            Name = d.Name,
            Percentage = d.Percentage,
            ChargingVisibility = d.IsCharging == true ? Visibility.Visible : Visibility.Collapsed,
            LevelBrush = d.IsCharging == true
                ? success
                : d.Percentage <= 10
                    ? danger
                    : d.Percentage <= lowThreshold
                        ? warn
                        : accent
        }).ToList();

        DevicesList.ItemsSource = rows;
        SetAutoHidden(false);
    }

    private static string MapCategoryGlyph(WirelessDeviceCategory category) => category switch
    {
        WirelessDeviceCategory.Headphones => "\uE7F6",
        WirelessDeviceCategory.Mouse => "\uE962",
        WirelessDeviceCategory.Keyboard => "\uE765",
        WirelessDeviceCategory.Gamepad => "\uE7FC",
        _ => "\uE702"
    };
}
