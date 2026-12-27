using DesktopWidgets.Core.Logging;
using DesktopWidgets.Core.Models;
using DesktopWidgets.Core.Providers;
using DesktopWidgets.Core.Services;

namespace DesktopWidgets.Win32.Providers;

/// <summary>
/// Reads standard USB/2.4G HID Battery Strength (UsagePage 0x0006/0x0020 or 0x0085/0x0066)
/// and supplies HID peripheral diagnostics (VID:PID) for the Settings diagnostics panel.
/// </summary>
public sealed class GenericHidBatteryProvider : IBatteryProvider
{
    private const ushort UsagePageGenericDevice = 0x0006;
    private const ushort UsageBatteryStrength = 0x0020;
    private const ushort UsagePageBatterySystem = 0x0085;
    private const ushort UsageRemainingCapacity = 0x0066;
    private const uint HIDP_STATUS_SUCCESS = 0x00110000;

    public string ProviderName => "GenericHid";
    public int Priority => 20;

    public Task<IReadOnlyList<WirelessDeviceBattery>> QueryAsync(CancellationToken ct = default)
    {
        var results = new List<WirelessDeviceBattery>();
        var now = DateTimeOffset.UtcNow;

        try
        {
            foreach (var dev in HidDeviceEnumerator.Enumerate())
            {
                ct.ThrowIfCancellationRequested();
                if (dev.FeatureReportLength <= 1) continue;

                var pct = TryReadStandardHidBatteryFeature(dev);
                if (pct is null) continue;

                var name = !string.IsNullOrWhiteSpace(dev.ProductName)
                    ? dev.ProductName
                    : $"Wireless HID ({dev.VidPid})";

                results.Add(new WirelessDeviceBattery(
                    DeviceId: $"hid:{dev.VidPid}:{dev.UsagePage:X4}",
                    Name: name,
                    Category: BatteryAggregator.GuessCategoryFromName(name),
                    Percentage: pct.Value,
                    IsCharging: null,
                    SourceProvider: ProviderName,
                    LastUpdatedUtc: now,
                    HardwareKey: $"HID:{dev.VidPid}"));
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"GenericHidBatteryProvider error: {ex.Message}");
        }

        return Task.FromResult<IReadOnlyList<WirelessDeviceBattery>>(results);
    }

    public Task<IReadOnlyList<WirelessDiagnosticEntry>> DiagnoseAsync(CancellationToken ct = default)
    {
        var entries = new List<WirelessDiagnosticEntry>();
        try
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var dev in HidDeviceEnumerator.Enumerate())
            {
                ct.ThrowIfCancellationRequested();
                // Skip non-USB internal motherboard/ACPI virtual HID endpoints (VID=0000 or 048D ITE / 04F3).
                if (dev.VendorId is 0x0000 or 0x048D) continue;

                var label = !string.IsNullOrWhiteSpace(dev.ProductName)
                    ? dev.ProductName
                    : (!string.IsNullOrWhiteSpace(dev.Manufacturer) ? $"{dev.Manufacturer} ({dev.VidPid})" : $"HID 外设 ({dev.VidPid})");

                var key = $"{dev.VidPid}|{label}";
                if (!seen.Add(key)) continue;

                var standardPct = TryReadStandardHidBatteryFeature(dev);
                var status = standardPct.HasValue
                    ? "标准 HID 电量可读"
                    : $"HID 外设 (UP:0x{dev.UsagePage:X4})";

                entries.Add(new WirelessDiagnosticEntry(
                    DeviceId: $"hid:{dev.VidPid}",
                    Name: label,
                    SourceProvider: ProviderName,
                    StatusSummary: status,
                    VidPid: dev.VidPid,
                    Percentage: standardPct));
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"GenericHid diagnose error: {ex.Message}");
        }

        return Task.FromResult<IReadOnlyList<WirelessDiagnosticEntry>>(entries);
    }

    private static int? TryReadStandardHidBatteryFeature(HidDeviceInfo dev)
    {
        using var handle = HidDeviceEnumerator.OpenMetadataOnly(dev.DevicePath);
        if (handle is null) return null;

        if (!HidDeviceEnumerator.HidD_GetPreparsedData(handle, out var preparsed))
        {
            return null;
        }

        try
        {
            if (HidDeviceEnumerator.HidP_GetCaps(preparsed, out var caps) != HIDP_STATUS_SUCCESS)
            {
                return null;
            }

            if (caps.NumberFeatureValueCaps == 0 || caps.FeatureReportByteLength <= 1)
            {
                return null;
            }

            var count = caps.NumberFeatureValueCaps;
            var valCaps = new HidDeviceEnumerator.HIDP_VALUE_CAPS[count];
            // HidP_Feature == 2
            if (HidDeviceEnumerator.HidP_GetValueCaps(2, valCaps, ref count, preparsed) != HIDP_STATUS_SUCCESS)
            {
                return null;
            }

            foreach (var cap in valCaps.Take(count))
            {
                var isBatteryCap =
                    (cap.UsagePage == UsagePageGenericDevice && cap.UsageMin == UsageBatteryStrength) ||
                    (cap.UsagePage == UsagePageBatterySystem && cap.UsageMin == UsageRemainingCapacity);

                if (!isBatteryCap) continue;

                var report = new byte[caps.FeatureReportByteLength];
                report[0] = cap.ReportID;
                if (!HidDeviceEnumerator.HidD_GetFeature(handle, report, (uint)report.Length))
                {
                    continue;
                }

                if (HidDeviceEnumerator.HidP_GetUsageValue(
                        2,
                        cap.UsagePage,
                        cap.LinkCollection,
                        cap.UsageMin,
                        out var rawVal,
                        preparsed,
                        report,
                        (uint)report.Length) != HIDP_STATUS_SUCCESS)
                {
                    continue;
                }

                var max = cap.LogicalMax > cap.LogicalMin ? cap.LogicalMax : 100;
                var min = cap.LogicalMin;
                var pct = (int)Math.Round((double)(rawVal - min) / Math.Max(1, max - min) * 100.0);
                return Math.Clamp(pct, 0, 100);
            }
        }
        finally
        {
            HidDeviceEnumerator.HidD_FreePreparsedData(preparsed);
        }

        return null;
    }
}
