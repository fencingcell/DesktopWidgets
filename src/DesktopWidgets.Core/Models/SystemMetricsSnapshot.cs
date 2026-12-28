namespace DesktopWidgets.Core.Models;

public sealed record SystemMetricsSnapshot(
    double CpuPercent,
    double? GpuPercent,
    double? GpuTemperatureCelsius,
    double? GpuMemoryUsedGb,
    double? GpuMemoryTotalGb,
    string GpuName,
    double MemoryUsedGb,
    double MemoryTotalGb,
    double MemoryPercent,
    double DownloadBytesPerSec,
    double UploadBytesPerSec,
    DateTimeOffset CapturedAtUtc,
    double? CpuTemperatureCelsius = null,
    double? SystemPowerWatts = null,
    double? PackagePowerWatts = null,
    double? GpuPowerWatts = null,
    bool IsEstimatedSystemPower = false,
    bool IsOnBattery = false);
