using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DesktopWidgets.Core.Config;
using DesktopWidgets.Core.Localization;
using DesktopWidgets.Core.Logging;
using DesktopWidgets.Core.Models;
using DesktopWidgets.Core.Services;
using MediaColor = System.Windows.Media.Color;

namespace DesktopWidgets.App.Views;

public partial class SystemMonitorWidget : WidgetWindowBase
{
    private static readonly SolidColorBrush CoolBgBrush = CreateFrozenBrush(0x24, 0x7D, 0xD3, 0xFC);
    private static readonly SolidColorBrush CoolFgBrush = CreateFrozenBrush(0xFF, 0x9B, 0xE2, 0xFF);
    private static readonly SolidColorBrush WarmBgBrush = CreateFrozenBrush(0x2C, 0xFB, 0xBF, 0x24);
    private static readonly SolidColorBrush WarmFgBrush = CreateFrozenBrush(0xFF, 0xFC, 0xD3, 0x4D);
    private static readonly SolidColorBrush HotBgBrush = CreateFrozenBrush(0x34, 0xFB, 0x71, 0x85);
    private static readonly SolidColorBrush HotFgBrush = CreateFrozenBrush(0xFF, 0xFD, 0xA4, 0xAF);
    private static readonly SolidColorBrush LowPowerBoltBrush = CreateFrozenBrush(0xFF, 0x4A, 0xDE, 0x80);
    private static readonly SolidColorBrush MidPowerBoltBrush = CreateFrozenBrush(0xFF, 0xFB, 0xBF, 0x24);
    private static readonly SolidColorBrush HighPowerBoltBrush = CreateFrozenBrush(0xFF, 0xFB, 0x71, 0x85);

    private AppLanguage _language = AppLanguage.ZhCN;
    private SystemMetricsSnapshot? _lastSnapshot;

    protected override bool HasClickAction => true;

    public SystemMonitorWidget() : base("system")
    {
        InitializeComponent();
        ApplyLanguage(AppLanguage.ZhCN);
    }

    public void ApplyLanguage(AppLanguage language)
    {
        _language = language;
        var s = AppStrings.For(language);
        SysTitleText.Text = s.SysTitle;
        MemoryLabelText.Text = s.SysMemory;
        HoverHintText.Text = s.SysOpenTaskMgrHint;
        PowerBatteryBadgeText.Text = s.SysBatteryTag;
        RefreshLocalizedPowerAndTooltip();
    }

    protected override void OnHoverStateChanged(bool isHovered)
    {
        GpuNameText.Visibility = isHovered ? Visibility.Collapsed : Visibility.Visible;
        HoverHintText.Visibility = isHovered ? Visibility.Visible : Visibility.Collapsed;
    }

    protected override void OnCardClicked()
    {
        try
        {
            Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Launch Task Manager failed: {ex.Message}");
        }
    }

    public void UpdateSnapshot(SystemMetricsSnapshot snapshot)
    {
        _lastSnapshot = snapshot;

        CpuPercentText.Text = $"{Math.Round(snapshot.CpuPercent):0}%";
        CpuBar.Value = snapshot.CpuPercent;
        ApplyThermalBadge(CpuTempPill, CpuTempText, snapshot.CpuTemperatureCelsius);

        if (!string.IsNullOrWhiteSpace(snapshot.GpuName))
        {
            GpuNameText.Text = snapshot.GpuName;
        }

        if (snapshot.GpuPercent.HasValue)
        {
            GpuPercentText.Text = $"{Math.Round(snapshot.GpuPercent.Value):0}%";
            GpuBar.Value = snapshot.GpuPercent.Value;
        }
        else
        {
            GpuPercentText.Text = "--";
            GpuBar.Value = 0;
        }

        ApplyThermalBadge(GpuTempPill, GpuTempText, snapshot.GpuTemperatureCelsius);

        MemoryText.Text = $"{snapshot.MemoryUsedGb:0.0} / {snapshot.MemoryTotalGb:0.0} GB ({Math.Round(snapshot.MemoryPercent):0}%)";
        MemoryBar.Value = snapshot.MemoryPercent;

        if (snapshot.SystemPowerWatts.HasValue)
        {
            var watts = snapshot.SystemPowerWatts.Value;
            SystemPowerText.Text = watts >= 100.0 ? $"{Math.Round(watts):0} W" : $"{watts:0.0} W";
            PowerBoltIcon.Fill = watts >= 85.0
                ? HighPowerBoltBrush
                : watts >= 35.0
                    ? MidPowerBoltBrush
                    : LowPowerBoltBrush;
            PowerBatteryBadge.Visibility = snapshot.IsOnBattery ? Visibility.Visible : Visibility.Collapsed;
            SystemPowerPill.Visibility = Visibility.Visible;
        }
        else
        {
            SystemPowerPill.Visibility = Visibility.Collapsed;
        }

        RefreshLocalizedPowerAndTooltip();

        DownloadText.Text = NetworkSpeedCalculator.FormatRate(snapshot.DownloadBytesPerSec);
        UploadText.Text = NetworkSpeedCalculator.FormatRate(snapshot.UploadBytesPerSec);
    }

    private void RefreshLocalizedPowerAndTooltip()
    {
        var s = AppStrings.For(_language);
        PowerLabelText.Text = _lastSnapshot?.IsEstimatedSystemPower == true
            ? s.SysPackagePowerLabel
            : s.SysPowerLabel;

        if (_lastSnapshot is null)
        {
            ToolTip = s.SysTooltip;
            return;
        }

        var parts = new List<string>(4);
        if (_lastSnapshot.CpuTemperatureCelsius.HasValue)
        {
            parts.Add($"CPU {_lastSnapshot.CpuTemperatureCelsius.Value:0.0}°C");
        }
        if (_lastSnapshot.GpuTemperatureCelsius.HasValue)
        {
            parts.Add($"GPU {_lastSnapshot.GpuTemperatureCelsius.Value:0.0}°C");
        }
        if (_lastSnapshot.SystemPowerWatts.HasValue)
        {
            parts.Add($"{PowerLabelText.Text} {_lastSnapshot.SystemPowerWatts.Value:0.0} W");
        }
        if (_lastSnapshot.PackagePowerWatts.HasValue)
        {
            parts.Add($"PKG {_lastSnapshot.PackagePowerWatts.Value:0.0} W");
        }

        ToolTip = parts.Count > 0
            ? $"{s.SysTooltip}\n{string.Join("  ·  ", parts)}"
            : s.SysTooltip;
    }

    private static void ApplyThermalBadge(Border pill, TextBlock text, double? tempCelsius)
    {
        if (!tempCelsius.HasValue)
        {
            pill.Visibility = Visibility.Collapsed;
            return;
        }

        var t = tempCelsius.Value;
        text.Text = $"{Math.Round(t):0}°";
        if (t >= 80.0)
        {
            pill.Background = HotBgBrush;
            text.Foreground = HotFgBrush;
        }
        else if (t >= 60.0)
        {
            pill.Background = WarmBgBrush;
            text.Foreground = WarmFgBrush;
        }
        else
        {
            pill.Background = CoolBgBrush;
            text.Foreground = CoolFgBrush;
        }

        pill.Visibility = Visibility.Visible;
    }

    private static SolidColorBrush CreateFrozenBrush(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(MediaColor.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }
}
