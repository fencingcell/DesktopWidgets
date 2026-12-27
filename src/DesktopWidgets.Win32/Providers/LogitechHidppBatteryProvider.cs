using System.Text;
using DesktopWidgets.Core.Logging;
using DesktopWidgets.Core.Models;
using DesktopWidgets.Core.Providers;
using DesktopWidgets.Core.Services;
using Microsoft.Win32.SafeHandles;

namespace DesktopWidgets.Win32.Providers;

/// <summary>
/// Queries Logitech 2.4GHz Unifying, Logi Bolt, and Lightspeed receivers/devices directly
/// using read-only HID++ 2.0 protocol queries (Features 0x1004, 0x1000, 0x1001, 0x0005) — no G HUB required.
/// </summary>
public sealed class LogitechHidppBatteryProvider : IBatteryProvider
{
    private const ushort LogitechVendorId = 0x046D;
    private const ushort HidppUsagePage = 0xFF00;
    private const byte ShortReportId = 0x10;
    private const byte LongReportId = 0x11;
    private const byte SoftwareId = 0x0A;

    private const ushort FeatureDeviceName = 0x0005;
    private const ushort FeatureBatteryStatus = 0x1000;
    private const ushort FeatureBatteryVoltage = 0x1001;
    private const ushort FeatureUnifiedBattery = 0x1004;

    public string ProviderName => "LogitechHidpp";
    public int Priority => 100;

    public Task<IReadOnlyList<WirelessDeviceBattery>> QueryAsync(CancellationToken ct = default)
    {
        var results = new List<WirelessDeviceBattery>();
        var now = DateTimeOffset.UtcNow;

        try
        {
            var candidates = HidDeviceEnumerator.Enumerate()
                .Where(d => d.VendorId == LogitechVendorId &&
                            (d.UsagePage == HidppUsagePage || d.UsagePage == 0xFF43) &&
                            (d.OutputReportLength is 7 or 20) &&
                            (d.InputReportLength is 7 or 20))
                .ToList();

            var queriedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var dev in candidates)
            {
                ct.ThrowIfCancellationRequested();
                if (!queriedPaths.Add(dev.DevicePath)) continue;

                // Prefer 20-byte long report collection when both short and long exist.
                var useLong = dev.OutputReportLength >= 20 && dev.InputReportLength >= 20;
                using var handle = HidDeviceEnumerator.OpenOverlappedReadWrite(dev.DevicePath, writeAccess: true);
                if (handle is null) continue;

                // Probe receiver slots 1..6 plus direct device index 0xFF.
                byte[] slots = [0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0xFF];
                foreach (var slot in slots)
                {
                    ct.ThrowIfCancellationRequested();
                    var battery = ProbeHidppSlot(handle, useLong, slot, dev, now);
                    if (battery is not null)
                    {
                        results.Add(battery);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"LogitechHidppBatteryProvider error: {ex.Message}");
        }

        return Task.FromResult<IReadOnlyList<WirelessDeviceBattery>>(results);
    }

    private WirelessDeviceBattery? ProbeHidppSlot(
        SafeFileHandle handle,
        bool useLong,
        byte deviceIndex,
        HidDeviceInfo hidInfo,
        DateTimeOffset now)
    {
        // Try Unified Battery (0x1004) -> Battery Status (0x1000) -> Battery Voltage (0x1001).
        ParsedBatteryReading? reading = null;

        var unifiedIdx = FindFeatureIndex(handle, useLong, deviceIndex, FeatureUnifiedBattery);
        if (unifiedIdx > 0)
        {
            var resp = SendAndReceive(handle, useLong, deviceIndex, unifiedIdx, functionId: 1); // GetStatus
            if (resp is not null)
            {
                reading = HidBatteryParsers.ParseHidppUnifiedBattery(resp.AsSpan(4));
            }
        }

        if (reading is null)
        {
            var statusIdx = FindFeatureIndex(handle, useLong, deviceIndex, FeatureBatteryStatus);
            if (statusIdx > 0)
            {
                var resp = SendAndReceive(handle, useLong, deviceIndex, statusIdx, functionId: 0);
                if (resp is not null)
                {
                    reading = HidBatteryParsers.ParseHidppBatteryStatus(resp.AsSpan(4));
                }
            }
        }

        if (reading is null)
        {
            var voltIdx = FindFeatureIndex(handle, useLong, deviceIndex, FeatureBatteryVoltage);
            if (voltIdx > 0)
            {
                var resp = SendAndReceive(handle, useLong, deviceIndex, voltIdx, functionId: 0);
                if (resp is not null)
                {
                    reading = HidBatteryParsers.ParseHidppBatteryVoltage(resp.AsSpan(4));
                }
            }
        }

        if (reading is null)
        {
            return null;
        }

        var name = TryQueryDeviceName(handle, useLong, deviceIndex);
        if (string.IsNullOrWhiteSpace(name))
        {
            name = !string.IsNullOrWhiteSpace(hidInfo.ProductName)
                ? hidInfo.ProductName
                : $"Logitech Device ({hidInfo.ProductId:X4})";
        }

        return new WirelessDeviceBattery(
            DeviceId: $"logi:{hidInfo.ProductId:X4}:{deviceIndex:X2}",
            Name: name,
            Category: BatteryAggregator.GuessCategoryFromName(name),
            Percentage: reading.Value.Percentage,
            IsCharging: reading.Value.IsCharging,
            SourceProvider: ProviderName,
            LastUpdatedUtc: now,
            HardwareKey: $"LOGI:{name}");
    }

    private static byte FindFeatureIndex(SafeFileHandle handle, bool useLong, byte deviceIndex, ushort featureId)
    {
        var resp = SendAndReceive(
            handle,
            useLong,
            deviceIndex,
            featureIndex: 0x00,
            functionId: 0x00,
            p0: (byte)(featureId >> 8),
            p1: (byte)(featureId & 0xFF));

        if (resp is null || resp.Length < 5)
        {
            return 0;
        }

        return resp[4];
    }

    private static string? TryQueryDeviceName(SafeFileHandle handle, bool useLong, byte deviceIndex)
    {
        var nameFeature = FindFeatureIndex(handle, useLong, deviceIndex, FeatureDeviceName);
        if (nameFeature == 0) return null;

        var lenResp = SendAndReceive(handle, useLong, deviceIndex, nameFeature, functionId: 0);
        if (lenResp is null || lenResp.Length < 5) return null;
        var totalLen = Math.Min((int)lenResp[4], 48);
        if (totalLen <= 0) return null;

        var sb = new StringBuilder(totalLen);
        var chunkSize = useLong ? 16 : 3;
        var offset = 0;
        while (offset < totalLen)
        {
            var chunkResp = SendAndReceive(handle, useLong, deviceIndex, nameFeature, functionId: 1, p0: (byte)offset);
            if (chunkResp is null || chunkResp.Length < 5) break;

            var avail = Math.Min(chunkSize, Math.Min(chunkResp.Length - 4, totalLen - offset));
            if (avail <= 0) break;

            sb.Append(Encoding.UTF8.GetString(chunkResp, 4, avail));
            offset += avail;
        }

        return sb.ToString().TrimEnd('\0').Trim();
    }

    private static byte[]? SendAndReceive(
        SafeFileHandle handle,
        bool useLong,
        byte deviceIndex,
        byte featureIndex,
        byte functionId,
        byte p0 = 0,
        byte p1 = 0,
        byte p2 = 0)
    {
        var reportLen = useLong ? 20 : 7;
        var packet = new byte[reportLen];
        packet[0] = useLong ? LongReportId : ShortReportId;
        packet[1] = deviceIndex;
        packet[2] = featureIndex;
        packet[3] = (byte)((functionId << 4) | SoftwareId);
        packet[4] = p0;
        packet[5] = p1;
        packet[6] = p2;

        if (!HidDeviceEnumerator.WriteWithTimeout(handle, packet, timeoutMs: 80))
        {
            return null;
        }

        var response = new byte[reportLen];
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var read = HidDeviceEnumerator.ReadWithTimeout(handle, response, timeoutMs: 90);
            if (read < 7) return null;

            if (response[1] != deviceIndex) continue;

            // HID++ 2.0 error report (0xFF) or HID++ 1.0 error report (0x8F) means device offline / unsupported feature.
            if (response[2] is 0xFF or 0x8F)
            {
                return null;
            }

            if (response[2] == featureIndex && (response[3] & 0x0F) == SoftwareId)
            {
                return response;
            }
        }

        return null;
    }
}
