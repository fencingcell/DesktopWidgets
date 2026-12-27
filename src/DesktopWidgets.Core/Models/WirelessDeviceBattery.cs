namespace DesktopWidgets.Core.Models;

public enum WirelessDeviceCategory
{
    Headphones,
    Mouse,
    Keyboard,
    Gamepad,
    Other
}

public sealed record WirelessDeviceBattery(
    string DeviceId,
    string Name,
    WirelessDeviceCategory Category,
    int Percentage,
    bool? IsCharging,
    string SourceProvider,
    DateTimeOffset LastUpdatedUtc,
    string? HardwareKey = null);

public sealed record WirelessDiagnosticEntry(
    string DeviceId,
    string Name,
    string SourceProvider,
    string StatusSummary,
    string? VidPid = null,
    int? Percentage = null);
