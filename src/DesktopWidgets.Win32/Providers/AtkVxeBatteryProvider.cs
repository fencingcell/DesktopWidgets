using DesktopWidgets.Core.Logging;
using DesktopWidgets.Core.Models;
using DesktopWidgets.Core.Providers;
using DesktopWidgets.Core.Services;

namespace DesktopWidgets.Win32.Providers;

/// <summary>
/// Queries ATK / VXE / VGN 2.4G wireless mouse receivers (VID 0x373B) via the Compx 17-byte raw HID protocol
/// (UsagePage 0xFF02, Report ID 0x08, Cmd 0x04, Checksum 0x49 -> sum mod 256 == 0x55).
/// </summary>
public sealed class AtkVxeBatteryProvider : IBatteryProvider
{
    private const ushort AtkVendorId = 0x373B;

    public string ProviderName => "AtkVxe24G";
    public int Priority => 95;

    public Task<IReadOnlyList<WirelessDeviceBattery>> QueryAsync(CancellationToken ct = default)
    {
        var results = new List<WirelessDeviceBattery>();
        var now = DateTimeOffset.UtcNow;

        try
        {
            var candidates = HidDeviceEnumerator.Enumerate()
                .Where(d => d.VendorId == AtkVendorId &&
                            (d.UsagePage == 0xFF02 || d.UsagePage == 0xFF00 || d.UsagePage == 0xFF05) &&
                            d.OutputReportLength >= 17 &&
                            d.InputReportLength >= 17)
                .ToList();

            var seenProducts = new HashSet<ushort>();
            foreach (var dev in candidates)
            {
                ct.ThrowIfCancellationRequested();
                if (seenProducts.Contains(dev.ProductId)) continue;

                var reading = TryQueryCompx17(dev);
                if (reading is null) continue;

                seenProducts.Add(dev.ProductId);
                var name = !string.IsNullOrWhiteSpace(dev.ProductName)
                    ? dev.ProductName
                    : $"ATK/VXE 无线外设 ({dev.ProductId:X4})";

                results.Add(new WirelessDeviceBattery(
                    DeviceId: $"atk:{dev.VidPid}",
                    Name: name,
                    Category: BatteryAggregator.GuessCategoryFromName(name) == WirelessDeviceCategory.Other
                        ? WirelessDeviceCategory.Mouse
                        : BatteryAggregator.GuessCategoryFromName(name),
                    Percentage: reading.Value.Percentage,
                    IsCharging: reading.Value.IsCharging,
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
            AppLogger.Warn($"AtkVxeBatteryProvider error: {ex.Message}");
        }

        return Task.FromResult<IReadOnlyList<WirelessDeviceBattery>>(results);
    }

    public async Task<IReadOnlyList<WirelessDiagnosticEntry>> DiagnoseAsync(CancellationToken ct = default)
    {
        var entries = new List<WirelessDiagnosticEntry>();
        try
        {
            var live = (await QueryAsync(ct).ConfigureAwait(false))
                .ToDictionary(d => d.DeviceId, StringComparer.OrdinalIgnoreCase);

            var grouped = HidDeviceEnumerator.Enumerate()
                .Where(d => d.VendorId == AtkVendorId)
                .GroupBy(d => d.ProductId);

            foreach (var group in grouped)
            {
                var first = group.First();
                var id = $"atk:{first.VidPid}";
                var name = group.Select(g => g.ProductName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n))
                           ?? $"ATK / VXE 接收器 ({first.VidPid})";

                var pages = string.Join(",", group.Select(g => $"0x{g.UsagePage:X4}").Distinct().Take(3));
                if (live.TryGetValue(id, out var bat))
                {
                    entries.Add(new WirelessDiagnosticEntry(id, name, ProviderName, "2.4G 实时电量可读", first.VidPid, bat.Percentage));
                }
                else
                {
                    entries.Add(new WirelessDiagnosticEntry(id, name, ProviderName, $"ATK/VXE 已连 ({pages})", first.VidPid, null));
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"AtkVxe diagnose failed: {ex.Message}");
        }

        return entries;
    }

    private static ParsedBatteryReading? TryQueryCompx17(HidDeviceInfo dev)
    {
        if (dev.OutputReportLength < 17 || dev.InputReportLength < 17) return null;

        using var handle = HidDeviceEnumerator.OpenOverlappedReadWrite(dev.DevicePath, writeAccess: true);
        if (handle is null) return null;

        var query = HidBatteryParsers.BuildCompxAtkBatteryQuery();
        var outBuf = new byte[dev.OutputReportLength];
        Array.Copy(query, outBuf, Math.Min(query.Length, outBuf.Length));

        if (!HidDeviceEnumerator.WriteWithTimeout(handle, outBuf, timeoutMs: 80))
        {
            return null;
        }

        var inBuf = new byte[dev.InputReportLength];
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var read = HidDeviceEnumerator.ReadWithTimeout(handle, inBuf, timeoutMs: 90);
            if (read < 17) return null;

            var parsed = HidBatteryParsers.ParseCompxAtkBatteryReport(inBuf.AsSpan(0, read));
            if (parsed is not null)
            {
                return parsed;
            }
        }

        return null;
    }
}
