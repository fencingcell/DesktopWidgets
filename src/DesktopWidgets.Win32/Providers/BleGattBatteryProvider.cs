using DesktopWidgets.Core.Logging;
using DesktopWidgets.Core.Models;
using DesktopWidgets.Core.Providers;
using DesktopWidgets.Core.Services;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using Windows.Storage.Streams;

namespace DesktopWidgets.Win32.Providers;

/// <summary>
/// Reads standard BLE GATT Battery Service (UUID 0x180F, Characteristic 0x2A19) for connected BLE peripherals.
/// </summary>
public sealed class BleGattBatteryProvider : IBatteryProvider
{
    public string ProviderName => "BleGatt";
    public int Priority => 40;

    public async Task<IReadOnlyList<WirelessDeviceBattery>> QueryAsync(CancellationToken ct = default)
    {
        var results = new List<WirelessDeviceBattery>();

        try
        {
            var selector = BluetoothLEDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected);
            var devices = await DeviceInformation.FindAllAsync(selector).AsTask(ct).ConfigureAwait(false);
            var now = DateTimeOffset.UtcNow;

            foreach (var info in devices)
            {
                ct.ThrowIfCancellationRequested();
                using var perDeviceCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                perDeviceCts.CancelAfter(TimeSpan.FromSeconds(2));

                try
                {
                    using var ble = await BluetoothLEDevice.FromIdAsync(info.Id).AsTask(perDeviceCts.Token).ConfigureAwait(false);
                    if (ble is null || ble.ConnectionStatus != BluetoothConnectionStatus.Connected)
                    {
                        continue;
                    }

                    var serviceRes = await ble.GetGattServicesForUuidAsync(GattServiceUuids.Battery, BluetoothCacheMode.Cached)
                        .AsTask(perDeviceCts.Token).ConfigureAwait(false);
                    if (serviceRes.Status != GattCommunicationStatus.Success || serviceRes.Services.Count == 0)
                    {
                        continue;
                    }

                    using var service = serviceRes.Services[0];
                    var charRes = await service.GetCharacteristicsForUuidAsync(GattCharacteristicUuids.BatteryLevel, BluetoothCacheMode.Cached)
                        .AsTask(perDeviceCts.Token).ConfigureAwait(false);
                    if (charRes.Status != GattCommunicationStatus.Success || charRes.Characteristics.Count == 0)
                    {
                        continue;
                    }

                    var readRes = await charRes.Characteristics[0].ReadValueAsync(BluetoothCacheMode.Uncached)
                        .AsTask(perDeviceCts.Token).ConfigureAwait(false);
                    if (readRes.Status != GattCommunicationStatus.Success || readRes.Value is null || readRes.Value.Length == 0)
                    {
                        continue;
                    }

                    using var reader = DataReader.FromBuffer(readRes.Value);
                    var pct = reader.ReadByte();
                    if (pct > 100) continue;

                    var name = !string.IsNullOrWhiteSpace(ble.Name) ? ble.Name : info.Name;
                    var mac = ble.BluetoothAddress.ToString("X12");

                    results.Add(new WirelessDeviceBattery(
                        DeviceId: $"ble:{mac}",
                        Name: name,
                        Category: BatteryAggregator.GuessCategoryFromName(name),
                        Percentage: pct,
                        IsCharging: null,
                        SourceProvider: ProviderName,
                        LastUpdatedUtc: now,
                        HardwareKey: mac));
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    // Single BLE peripheral timed out; move on cleanly.
                }
                catch
                {
                    // Ignore inaccessible GATT endpoints.
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"BleGattBatteryProvider failed: {ex.Message}");
        }

        return results;
    }
}
