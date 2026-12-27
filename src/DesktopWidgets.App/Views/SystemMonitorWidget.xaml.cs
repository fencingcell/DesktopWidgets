using System.Windows;
using DesktopWidgets.Core.Models;
using DesktopWidgets.Core.Services;

namespace DesktopWidgets.App.Views;

public partial class SystemMonitorWidget : WidgetWindowBase
{
    public SystemMonitorWidget() : base("system")
    {
        InitializeComponent();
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
            GpuTempText.Text = $"{Math.Round(snapshot.GpuTemperatureCelsius.Value):0}°C";
            GpuTempText.Visibility = Visibility.Visible;
        }
        else
        {
            GpuTempText.Visibility = Visibility.Collapsed;
        }

        MemoryText.Text = $"{snapshot.MemoryUsedGb:0.0} / {snapshot.MemoryTotalGb:0.0} GB ({Math.Round(snapshot.MemoryPercent):0}%)";
        MemoryBar.Value = snapshot.MemoryPercent;

        DownloadText.Text = NetworkSpeedCalculator.FormatRate(snapshot.DownloadBytesPerSec);
        UploadText.Text = NetworkSpeedCalculator.FormatRate(snapshot.UploadBytesPerSec);
    }
}
