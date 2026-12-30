using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using DesktopWidgets.Core.Config;
using DesktopWidgets.Core.Localization;
using DesktopWidgets.Core.Logging;
using DesktopWidgets.Core.Models;
using DesktopWidgets.Core.Services;

namespace DesktopWidgets.App.Views;

public partial class SystemMonitorWidget : WidgetWindowBase
{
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
        AnimateOpacity(GpuNameText, isHovered ? 0.0 : 1.0);
        AnimateOpacity(HoverHintText, isHovered ? 1.0 : 0.0);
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
            PowerBoltIcon.SetResourceReference(System.Windows.Shapes.Path.FillProperty, watts switch
            {
                >= 85.0 => "DangerBrush",
                >= 35.0 => "WarningBrush",
                _ => "SuccessBrush"
            });
            PowerBatteryBadge.Visibility = snapshot.IsOnBattery ? Visibility.Visible : Visibility.Collapsed;
            SystemPowerSection.Visibility = Visibility.Visible;
        }
        else
        {
            SystemPowerSection.Visibility = Visibility.Collapsed;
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

    private static void AnimateOpacity(UIElement target, double to)
    {
        var anim = new DoubleAnimation(target.Opacity, to, TimeSpan.FromMilliseconds(160))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        anim.Completed += (_, _) => target.Opacity = to;
        target.Opacity = to;
        target.BeginAnimation(OpacityProperty, anim);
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
        var (background, foreground) = t switch
        {
            >= 80.0 => ("DangerSoftBrush", "DangerBrush"),
            >= 60.0 => ("WarningSoftBrush", "WarningBrush"),
            _ => ("AccentSoftBrush", "PrimaryTextBrush")
        };
        pill.SetResourceReference(Border.BackgroundProperty, background);
        text.SetResourceReference(TextBlock.ForegroundProperty, foreground);
        pill.Visibility = Visibility.Visible;
    }
}
