using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using DesktopWidgets.Core.Logging;
using DesktopWidgets.Core.Models;
using DesktopWidgets.Core.Providers;
using DesktopWidgets.Core.Services;

namespace DesktopWidgets.Win32.Providers;

/// <summary>
/// Pure Win32 CfgMgr32 Bluetooth battery provider.
/// Two-pass scan across BTHENUM / BTHLE / BTHLEDEVICE:
///   Pass 1 identifies currently connected Bluetooth containers via DEVPKEY_Device_IsConnected.
///   Pass 2 reads DEVPKEY_Bluetooth_Battery across sibling profile nodes (e.g. System-class Hands-Free AG)
///   and joins them by DEVPKEY_Device_ContainerId so headphones/mice/keyboards report live battery accurately.
/// </summary>
public sealed partial class BluetoothPnpBatteryProvider : IBatteryProvider
{
    public string ProviderName => "BluetoothPnp";
    public int Priority => 60;

    private const uint CR_SUCCESS = 0;
    private const uint CM_GETIDLIST_FILTER_ENUMERATOR = 0x00000001;
    private const uint CM_GETIDLIST_FILTER_PRESENT = 0x00000100;
    private const uint CM_LOCATE_DEVNODE_NORMAL = 0x00000000;
    private const uint DEVPROP_TYPE_BYTE = 0x00000003;
    private const uint DEVPROP_TYPE_GUID = 0x0000000D;
    private const uint DEVPROP_TYPE_BOOLEAN = 0x00000011;
    private const uint DEVPROP_TYPE_STRING = 0x00000012;

    [StructLayout(LayoutKind.Sequential)]
    private struct DEVPROPKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    private static readonly DEVPROPKEY DEVPKEY_Bluetooth_Battery = new()
    {
        fmtid = new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"),
        pid = 2
    };

    private static readonly DEVPROPKEY DEVPKEY_Device_IsConnected = new()
    {
        fmtid = new Guid("83DA6326-97A6-4088-9453-A1923F573B29"),
        pid = 15
    };

    private static readonly DEVPROPKEY DEVPKEY_Device_ContainerId = new()
    {
        fmtid = new Guid("8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C"),
        pid = 2
    };

    private static readonly DEVPROPKEY DEVPKEY_Device_FriendlyName = new()
    {
        fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"),
        pid = 14
    };

    private static readonly DEVPROPKEY DEVPKEY_Device_DeviceDesc = new()
    {
        fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"),
        pid = 2
    };

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_ID_List_SizeW(out uint pulLen, string? pszFilter, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_ID_ListW(string? pszFilter, char[] buffer, uint bufferLen, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Locate_DevNodeW(out uint pdnDevInst, string pDeviceID, uint ulFlags);

    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_DevNode_PropertyW(
        uint dnDevInst,
        ref DEVPROPKEY propertyKey,
        out uint propertyType,
        byte[]? propertyBuffer,
        ref uint propertyBufferSize,
        uint ulFlags);

    private sealed class ContainerScanState
    {
        public Guid ContainerId { get; init; }
        public string Name { get; set; } = string.Empty;
        public string MacAddress { get; set; } = string.Empty;
        public bool IsConnected { get; set; }
        public int? BatteryPercent { get; set; }
    }

    public Task<IReadOnlyList<WirelessDeviceBattery>> QueryAsync(CancellationToken ct = default)
    {
        var containers = ScanBluetoothContainers(ct);
        var now = DateTimeOffset.UtcNow;
        var results = new List<WirelessDeviceBattery>();

        foreach (var state in containers.Values)
        {
            if (!state.IsConnected || !state.BatteryPercent.HasValue)
            {
                continue;
            }

            var name = !string.IsNullOrWhiteSpace(state.Name) ? state.Name : "Bluetooth Device";
            var hwKey = !string.IsNullOrWhiteSpace(state.MacAddress) ? state.MacAddress : state.ContainerId.ToString("N");

            results.Add(new WirelessDeviceBattery(
                DeviceId: $"bt:{state.ContainerId:N}",
                Name: name,
                Category: BatteryAggregator.GuessCategoryFromName(name),
                Percentage: state.BatteryPercent.Value,
                IsCharging: null,
                SourceProvider: ProviderName,
                LastUpdatedUtc: now,
                HardwareKey: hwKey));
        }

        return Task.FromResult<IReadOnlyList<WirelessDeviceBattery>>(results);
    }

    public Task<IReadOnlyList<WirelessDiagnosticEntry>> DiagnoseAsync(CancellationToken ct = default)
    {
        var containers = ScanBluetoothContainers(ct);
        var list = new List<WirelessDiagnosticEntry>();

        foreach (var state in containers.Values.OrderByDescending(c => c.IsConnected).ThenBy(c => c.Name))
        {
            var id = $"bt:{state.ContainerId:N}";
            var name = !string.IsNullOrWhiteSpace(state.Name) ? state.Name : "Bluetooth Device";
            var status = (state.IsConnected, state.BatteryPercent.HasValue) switch
            {
                (true, true) => "已连接 (PnP 电量可读)",
                (true, false) => "已连接 (设备未上报 PnP 电量)",
                (false, true) => "已配对未连接 (历史缓存电量)",
                _ => "已配对 (未连接)"
            };

            list.Add(new WirelessDiagnosticEntry(
                DeviceId: id,
                Name: name,
                SourceProvider: ProviderName,
                StatusSummary: status,
                VidPid: string.IsNullOrWhiteSpace(state.MacAddress) ? "-" : state.MacAddress,
                Percentage: state.IsConnected ? state.BatteryPercent : null));
        }

        return Task.FromResult<IReadOnlyList<WirelessDiagnosticEntry>>(list);
    }

    private static Dictionary<Guid, ContainerScanState> ScanBluetoothContainers(CancellationToken ct)
    {
        var containers = new Dictionary<Guid, ContainerScanState>();

        try
        {
            foreach (var enumerator in new[] { "BTHENUM", "BTHLE", "BTHLEDEVICE" })
            {
                ct.ThrowIfCancellationRequested();
                foreach (var devId in EnumeratePresentDeviceIds(enumerator))
                {
                    if (CM_Locate_DevNodeW(out var devInst, devId, CM_LOCATE_DEVNODE_NORMAL) != CR_SUCCESS)
                    {
                        continue;
                    }

                    var containerId = TryReadGuidProperty(devInst, DEVPKEY_Device_ContainerId);
                    if (containerId is null || containerId.Value == Guid.Empty)
                    {
                        continue;
                    }

                    if (!containers.TryGetValue(containerId.Value, out var state))
                    {
                        state = new ContainerScanState { ContainerId = containerId.Value };
                        containers[containerId.Value] = state;
                    }

                    var isPrimaryDeviceNode = devId.Contains(@"\DEV_", StringComparison.OrdinalIgnoreCase);

                    if (TryReadBoolProperty(devInst, DEVPKEY_Device_IsConnected) == true)
                    {
                        state.IsConnected = true;
                    }

                    var bat = TryReadByteProperty(devInst, DEVPKEY_Bluetooth_Battery);
                    if (bat is <= 100)
                    {
                        state.BatteryPercent = bat.Value;
                    }

                    var friendly = TryReadStringProperty(devInst, DEVPKEY_Device_FriendlyName);
                    if (!string.IsNullOrWhiteSpace(friendly))
                    {
                        // Prefer the primary DEV_ node's clean friendly name (e.g. "WH-1000XM5" over "WH-1000XM5 Avrcp 传输").
                        if (isPrimaryDeviceNode || string.IsNullOrWhiteSpace(state.Name))
                        {
                            state.Name = CleanBluetoothProfileSuffix(friendly);
                        }
                    }
                    else if (string.IsNullOrWhiteSpace(state.Name))
                    {
                        var desc = TryReadStringProperty(devInst, DEVPKEY_Device_DeviceDesc);
                        if (!string.IsNullOrWhiteSpace(desc) && !desc.Contains("枚举器") && !desc.Contains("HID"))
                        {
                            state.Name = desc;
                        }
                    }

                    if (string.IsNullOrWhiteSpace(state.MacAddress))
                    {
                        var match = MacHexRegex().Match(devId);
                        if (match.Success)
                        {
                            state.MacAddress = FormatMac(match.Groups[1].Value);
                        }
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
            AppLogger.Warn($"BluetoothPnpBatteryProvider CfgMgr32 scan failed: {ex.Message}");
        }

        // Remove internal/empty entries without any real name or battery.
        foreach (var key in containers.Keys.ToList())
        {
            var s = containers[key];
            if (string.IsNullOrWhiteSpace(s.Name) && !s.BatteryPercent.HasValue)
            {
                containers.Remove(key);
            }
        }

        return containers;
    }

    private static string CleanBluetoothProfileSuffix(string raw)
    {
        var cleaned = raw.Trim();
        string[] suffixes = [" Hands-Free AG", " Avrcp 传输", " Avrcp Transport", " Stereo"];
        foreach (var s in suffixes)
        {
            if (cleaned.EndsWith(s, StringComparison.OrdinalIgnoreCase))
            {
                cleaned = cleaned[..^s.Length].Trim();
            }
        }
        return cleaned;
    }

    private static string FormatMac(string hex12)
    {
        if (hex12.Length != 12) return hex12.ToUpperInvariant();
        var upper = hex12.ToUpperInvariant();
        return $"{upper[0..2]}:{upper[2..4]}:{upper[4..6]}:{upper[6..8]}:{upper[8..10]}:{upper[10..12]}";
    }

    private static IReadOnlyList<string> EnumeratePresentDeviceIds(string enumerator)
    {
        var flags = CM_GETIDLIST_FILTER_ENUMERATOR | CM_GETIDLIST_FILTER_PRESENT;
        if (CM_Get_Device_ID_List_SizeW(out var len, enumerator, flags) != CR_SUCCESS || len <= 1)
        {
            return [];
        }

        var buf = new char[len];
        if (CM_Get_Device_ID_ListW(enumerator, buf, len, flags) != CR_SUCCESS)
        {
            return [];
        }

        var result = new List<string>();
        var start = 0;
        for (var i = 0; i < buf.Length; i++)
        {
            if (buf[i] != '\0') continue;
            if (i > start)
            {
                result.Add(new string(buf, start, i - start));
            }
            start = i + 1;
            if (start < buf.Length && buf[start] == '\0') break;
        }
        return result;
    }

    private static byte? TryReadByteProperty(uint devInst, DEVPROPKEY key)
    {
        var k = key;
        uint size = 1;
        var buf = new byte[1];
        if (CM_Get_DevNode_PropertyW(devInst, ref k, out var type, buf, ref size, 0) == CR_SUCCESS &&
            type == DEVPROP_TYPE_BYTE && size == 1)
        {
            return buf[0];
        }
        return null;
    }

    private static bool? TryReadBoolProperty(uint devInst, DEVPROPKEY key)
    {
        var k = key;
        uint size = 1;
        var buf = new byte[1];
        if (CM_Get_DevNode_PropertyW(devInst, ref k, out var type, buf, ref size, 0) == CR_SUCCESS &&
            type == DEVPROP_TYPE_BOOLEAN && size >= 1)
        {
            return buf[0] != 0;
        }
        return null;
    }

    private static Guid? TryReadGuidProperty(uint devInst, DEVPROPKEY key)
    {
        var k = key;
        uint size = 16;
        var buf = new byte[16];
        if (CM_Get_DevNode_PropertyW(devInst, ref k, out var type, buf, ref size, 0) == CR_SUCCESS &&
            type == DEVPROP_TYPE_GUID && size == 16)
        {
            return new Guid(buf);
        }
        return null;
    }

    private static string? TryReadStringProperty(uint devInst, DEVPROPKEY key)
    {
        var k = key;
        uint size = 0;
        CM_Get_DevNode_PropertyW(devInst, ref k, out var type, null, ref size, 0);
        if (size <= 2 || type != DEVPROP_TYPE_STRING) return null;

        var buf = new byte[size];
        if (CM_Get_DevNode_PropertyW(devInst, ref k, out type, buf, ref size, 0) != CR_SUCCESS || type != DEVPROP_TYPE_STRING)
        {
            return null;
        }

        return Encoding.Unicode.GetString(buf).TrimEnd('\0').Trim();
    }

    [GeneratedRegex(@"DEV_([0-9A-Fa-f]{12})")]
    private static partial Regex MacHexRegex();
}
