using System.Runtime.InteropServices;
using System.Text;
using DesktopWidgets.Core.Logging;
using DesktopWidgets.Core.Models;
using DesktopWidgets.Core.Providers;
using DesktopWidgets.Core.Services;
using Windows.Devices.Enumeration;

namespace DesktopWidgets.Win32.Providers;

/// <summary>
/// Reads Windows native Bluetooth battery percentage (DEVPKEY_Bluetooth_Battery) via CfgMgr32,
/// cross-referenced with WinRT DeviceInformation AEP connection state so disconnected devices are filtered out.
/// </summary>
public sealed class BluetoothPnpBatteryProvider : IBatteryProvider
{
    public string ProviderName => "BluetoothPnp";
    public int Priority => 60;

    private const uint CR_SUCCESS = 0;
    private const uint CM_GETIDLIST_FILTER_ENUMERATOR = 0x00000001;
    private const uint CM_GETIDLIST_FILTER_PRESENT = 0x00000100;
    private const uint CM_LOCATE_DEVNODE_NORMAL = 0x00000000;
    private const uint DEVPROP_TYPE_BYTE = 0x00000003;
    private const uint DEVPROP_TYPE_GUID = 0x0000000D;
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

    private sealed record ConnectedBtContainer(Guid ContainerId, string Name, string Address);

    public async Task<IReadOnlyList<WirelessDeviceBattery>> QueryAsync(CancellationToken ct = default)
    {
        var connected = await GetConnectedBluetoothContainersAsync(ct).ConfigureAwait(false);
        if (connected.Count == 0)
        {
            return [];
        }

        var now = DateTimeOffset.UtcNow;
        var results = new Dictionary<Guid, WirelessDeviceBattery>();

        foreach (var enumerator in new[] { "BTHENUM", "BTHLE", "BTHLEDEVICE" })
        {
            ct.ThrowIfCancellationRequested();
            foreach (var devId in EnumeratePresentDeviceIds(enumerator))
            {
                if (CM_Locate_DevNodeW(out var devInst, devId, CM_LOCATE_DEVNODE_NORMAL) != CR_SUCCESS)
                {
                    continue;
                }

                var battery = TryReadByteProperty(devInst, DEVPKEY_Bluetooth_Battery);
                if (battery is null || battery.Value > 100)
                {
                    continue;
                }

                var containerId = TryReadGuidProperty(devInst, DEVPKEY_Device_ContainerId);
                if (containerId is null || !connected.TryGetValue(containerId.Value, out var btInfo))
                {
                    continue;
                }

                var name = !string.IsNullOrWhiteSpace(btInfo.Name)
                    ? btInfo.Name
                    : (TryReadStringProperty(devInst, DEVPKEY_Device_FriendlyName)
                       ?? TryReadStringProperty(devInst, DEVPKEY_Device_DeviceDesc)
                       ?? "Bluetooth Device");

                var hwKey = !string.IsNullOrWhiteSpace(btInfo.Address)
                    ? btInfo.Address
                    : containerId.Value.ToString("N");

                results[containerId.Value] = new WirelessDeviceBattery(
                    DeviceId: $"bt:{containerId.Value:N}",
                    Name: name,
                    Category: BatteryAggregator.GuessCategoryFromName(name),
                    Percentage: battery.Value,
                    IsCharging: null,
                    SourceProvider: ProviderName,
                    LastUpdatedUtc: now,
                    HardwareKey: hwKey);
            }
        }

        return results.Values.ToList();
    }

    public async Task<IReadOnlyList<WirelessDiagnosticEntry>> DiagnoseAsync(CancellationToken ct = default)
    {
        var list = new List<WirelessDiagnosticEntry>();
        var connected = await GetConnectedBluetoothContainersAsync(ct).ConfigureAwait(false);
        var queried = (await QueryAsync(ct).ConfigureAwait(false)).ToDictionary(x => x.DeviceId, StringComparer.OrdinalIgnoreCase);

        foreach (var item in connected.Values)
        {
            var id = $"bt:{item.ContainerId:N}";
            if (queried.TryGetValue(id, out var bat))
            {
                list.Add(new WirelessDiagnosticEntry(id, item.Name, ProviderName, "已连接 (PnP 电量可读)", item.Address, bat.Percentage));
            }
            else
            {
                list.Add(new WirelessDiagnosticEntry(id, item.Name, ProviderName, "已连接 (未上报 PnP 电量)", item.Address, null));
            }
        }

        return list;
    }

    private static async Task<Dictionary<Guid, ConnectedBtContainer>> GetConnectedBluetoothContainersAsync(CancellationToken ct)
    {
        var map = new Dictionary<Guid, ConnectedBtContainer>();
        try
        {
            const string aqs =
                "(System.Devices.Aep.ProtocolId:=\"{e0cbf06c-cd8b-4647-bb8a-263b43f0f974}\" OR " +
                "System.Devices.Aep.ProtocolId:=\"{bb7bb05e-5972-42b5-94fc-76eaa7084d49}\") AND " +
                "System.Devices.Aep.IsConnected:=System.StructuredQueryType.Boolean#True";

            string[] props =
            [
                "System.Devices.ContainerId",
                "System.Devices.Aep.DeviceAddress",
                "System.Devices.Aep.IsConnected"
            ];

            var devices = await DeviceInformation.FindAllAsync(aqs, props, DeviceInformationKind.AssociationEndpoint)
                .AsTask(ct).ConfigureAwait(false);

            foreach (var dev in devices)
            {
                if (!dev.Properties.TryGetValue("System.Devices.ContainerId", out var cidObj) || cidObj is not Guid cid || cid == Guid.Empty)
                {
                    continue;
                }

                var addr = dev.Properties.TryGetValue("System.Devices.Aep.DeviceAddress", out var addrObj)
                    ? addrObj?.ToString() ?? string.Empty
                    : string.Empty;

                if (!map.ContainsKey(cid) || string.IsNullOrWhiteSpace(map[cid].Name))
                {
                    map[cid] = new ConnectedBtContainer(cid, dev.Name?.Trim() ?? string.Empty, addr);
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Bluetooth AEP enumeration failed: {ex.Message}");
        }

        return map;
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
}
