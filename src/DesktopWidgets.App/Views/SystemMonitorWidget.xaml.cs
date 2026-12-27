using System.Diagnostics;
using System.Windows;
using DesktopWidgets.Core.Config;
using DesktopWidgets.Core.Localization;
using DesktopWidgets.Core.Logging;
using DesktopWidgets.Core.Models;
using DesktopWidgets.Core.Services;

namespace DesktopWidgets.App.Views;

public partial class SystemMonitorWidget : WidgetWindowBase
{
    protected override bool HasClickAction => true;

    public SystemMonitorWidget() : base("system")
    {
        InitializeComponent();
        ApplyLanguage(AppLanguage.ZhCN);
    }

    public void ApplyLanguage(AppLanguage language)
    {
        var s = AppStrings.For(language);
        SysTitleText.Text = s.SysTitle;
        MemoryLabelText.Text = s.SysMemory;
        HoverHintText.Text = s.SysOpenTaskMgrHint;
        ToolTip = s.SysTooltip;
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
        CpuPercentText.Text = $"{Math.Round(snapshot.CpuPercent):0}%";
        CpuBar.Value = snapshot.CpuPercent;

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

        if (snapshot.GpuTemperatureCelsius.HasValue)
        {
            GpuTempText.Text = $"{Math.Round(snapshot.GpuTemperatureCelsius.Value):0}°";
            GpuTempPill.Visibility = Visibility.Visible;
        }
        else
        {
            GpuTempPill.Visibility = Visibility.Collapsed;
        }

        MemoryText.Text = $"{snapshot.MemoryUsedGb:0.0} / {snapshot.MemoryTotalGb:0.0} GB ({Math.Round(snapshot.MemoryPercent):0}%)";
        MemoryBar.Value = snapshot.MemoryPercent;

        DownloadText.Text = NetworkSpeedCalculator.FormatRate(snapshot.DownloadBytesPerSec);
        UploadText.Text = NetworkSpeedCalculator.FormatRate(snapshot.UploadBytesPerSec);
    }
}
