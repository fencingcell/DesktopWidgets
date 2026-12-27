using DesktopWidgets.Core.Logging;
using DesktopWidgets.Core.Models;
using DesktopWidgets.Core.Providers;
using DesktopWidgets.Core.Services;
using DesktopWidgets.Win32.Interop;
using Windows.Gaming.Input;
using Windows.System.Power;

namespace DesktopWidgets.Win32.Providers;

/// <summary>
/// Queries wireless gamepad battery via Windows.Gaming.Input, XInput (Xbox wireless controllers),
/// and HID input reports for Sony DualSense / DualShock 4.
/// </summary>
public sealed class GamepadBatteryProvider : IBatteryProvider
{
    private const ushort SonyVendorId = 0x054C;
    private static readonly HashSet<ushort> DualSensePids = [0x0CE6, 0x0DF2];
    private static readonly HashSet<ushort> DualShock4Pids = [0x05C4, 0x09CC];

    public string ProviderName => "Gamepad";
    public int Priority => 80;

    public Task<IReadOnlyList<WirelessDeviceBattery>> QueryAsync(CancellationToken ct = default)
    {
        var results = new List<WirelessDeviceBattery>();
        var now = DateTimeOffset.UtcNow;

        QueryWgiAndXInput(results, now);
        QuerySonyHidControllers(results, now, ct);

        return Task.FromResult<IReadOnlyList<WirelessDeviceBattery>>(results);
    }

    private void QueryWgiAndXInput(List<WirelessDeviceBattery> results, DateTimeOffset now)
    {
        var foundFromWgi = 0;
        try
        {
            var gamepads = Gamepad.Gamepads;
            for (var i = 0; i < gamepads.Count; i++)
            {
                var pad = gamepads[i];
                var report = pad.TryGetBatteryReport();
                if (report is null || report.Status == BatteryStatus.NotPresent) continue;

                int? pct = null;
                if (report.FullChargeCapacityInMilliwattHours is int full && full > 0 &&
                    report.RemainingCapacityInMilliwattHours is int rem && rem >= 0)
                {
                    pct = Math.Clamp((int)Math.Round((double)rem / full * 100.0), 0, 100);
                }

                if (pct is null) continue;
                var isCharging = report.Status == BatteryStatus.Charging;
                foundFromWgi++;

                results.Add(new WirelessDeviceBattery(
                    DeviceId: $"gamepad:wgi:{i}",
                    Name: gamepads.Count == 1 ? "Xbox Wireless Controller" : $"Wireless Controller #{i + 1}",
                    Category: WirelessDeviceCategory.Gamepad,
                    Percentage: pct.Value,
                    IsCharging: isCharging,
                    SourceProvider: ProviderName,
                    LastUpdatedUtc: now));
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"WGI Gamepad query skipped: {ex.Message}");
        }

        if (foundFromWgi > 0) return;

        // XInput fallback (handles Xbox Wireless Adapter & controllers whose WGI report lacks mWh capacity).
        for (uint slot = 0; slot < 4; slot++)
        {
            try
            {
                if (NativeMethods.XInputGetBatteryInformation(slot, 0 /* BATTERY_DEVTYPE_GAMEPAD */, out var info) != 0)
                {
                    continue;
                }

                // BatteryType: 0=Disconnected, 1=Wired, 2=Alkaline, 3=NiMH, 0xFF=Unknown
                if (info.BatteryType is 0 or 1 or 0xFF)
                {
                    continue;
                }

                var pct = info.BatteryLevel switch
                {
                    0 => 10,  // EMPTY
                    1 => 25,  // LOW
                    2 => 65,  // MEDIUM
                    3 => 100, // FULL
                    _ => -1
                };
                if (pct < 0) continue;

                results.Add(new WirelessDeviceBattery(
                    DeviceId: $"gamepad:xinput:{slot}",
                    Name: slot == 0 ? "Xbox Wireless Controller" : $"Xbox Controller #{slot + 1}",
                    Category: WirelessDeviceCategory.Gamepad,
                    Percentage: pct,
                    IsCharging: false,
                    SourceProvider: ProviderName,
                    LastUpdatedUtc: now));
            }
            catch
            {
                break;
            }
        }
    }

    private void QuerySonyHidControllers(List<WirelessDeviceBattery> results, DateTimeOffset now, CancellationToken ct)
    {
        try
        {
            foreach (var dev in HidDeviceEnumerator.Enumerate())
            {
                ct.ThrowIfCancellationRequested();
                if (dev.VendorId != SonyVendorId) continue;

                var isDualSense = DualSensePids.Contains(dev.ProductId);
                var isDs4 = DualShock4Pids.Contains(dev.ProductId);
                if (!isDualSense && !isDs4) continue;
                if (dev.InputReportLength < 33) continue;

                using var handle = HidDeviceEnumerator.OpenOverlappedReadWrite(dev.DevicePath, writeAccess: false);
                if (handle is null) continue;

                var report = new byte[dev.InputReportLength];
                var read = HidDeviceEnumerator.ReadWithTimeout(handle, report, timeoutMs: 120);
                if (read <= 0) continue;

                var isBluetooth = isDualSense ? report[0] == 0x31 : report[0] == 0x11;
                var parsed = isDualSense
                    ? HidBatteryParsers.ParseDualSenseBatteryReport(report.AsSpan(0, read), isBluetooth)
                    : HidBatteryParsers.ParseDualShock4BatteryReport(report.AsSpan(0, read), isBluetooth);

                if (parsed is null) continue;

                var label = !string.IsNullOrWhiteSpace(dev.ProductName)
                    ? dev.ProductName
                    : (isDualSense ? "DualSense Wireless Controller" : "DualShock 4 Controller");

                results.Add(new WirelessDeviceBattery(
                    DeviceId: $"gamepad:sony:{dev.VidPid}",
                    Name: label,
                    Category: WirelessDeviceCategory.Gamepad,
                    Percentage: parsed.Value.Percentage,
                    IsCharging: parsed.Value.IsCharging,
                    SourceProvider: ProviderName,
                    LastUpdatedUtc: now,
                    HardwareKey: $"SONY:{dev.ProductId:X4}"));
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Sony HID controller battery probe failed: {ex.Message}");
        }
    }
}
