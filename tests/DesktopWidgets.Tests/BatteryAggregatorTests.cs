using DesktopWidgets.Core.Config;
using DesktopWidgets.Core.Models;
using DesktopWidgets.Core.Providers;
using DesktopWidgets.Core.Services;
using Xunit;

namespace DesktopWidgets.Tests;

public sealed class BatteryAggregatorTests
{
    private sealed class StubBatteryProvider(string name, int priority, Func<IReadOnlyList<WirelessDeviceBattery>> fn) : IBatteryProvider
    {
        public string ProviderName => name;
        public int Priority => priority;
        public Task<IReadOnlyList<WirelessDeviceBattery>> QueryAsync(CancellationToken ct = default)
            => Task.FromResult(fn());
    }

    [Fact]
    public async Task QueryAllAsync_DeduplicatesByPriorityEnrichesChargingAndAppliesConfig()
    {
        var now = DateTimeOffset.UtcNow;
        var pHidpp = new StubBatteryProvider("LogitechHidpp", 100, () =>
        [
            new WirelessDeviceBattery("logi-1", "GPW Superlight", WirelessDeviceCategory.Mouse, 82, null, "LogitechHidpp", now, "MAC:AABBCC")
        ]);
        var pBt = new StubBatteryProvider("BluetoothPnp", 60, () =>
        [
            new WirelessDeviceBattery("bt-1", "GPW Superlight", WirelessDeviceCategory.Mouse, 80, true, "BluetoothPnp", now, "MAC:AABBCC"),
            new WirelessDeviceBattery("bt-2", "Sony WH-1000XM5", WirelessDeviceCategory.Headphones, 18, false, "BluetoothPnp", now),
            new WirelessDeviceBattery("bt-hidden", "Old Keyboard", WirelessDeviceCategory.Keyboard, 50, false, "BluetoothPnp", now)
        ]);
        var pBroken = new StubBatteryProvider("Broken", 40, () => throw new InvalidOperationException("simulated failure"));

        var aggregator = new BatteryAggregator([pBt, pBroken, pHidpp]);
        var cfg = new BatteryConfig
        {
            HiddenDeviceIds = ["bt-hidden"],
            DeviceAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["logi-1"] = "狗屁王鼠标"
            }
        };

        var result = await aggregator.QueryAllAsync(cfg);

        Assert.Equal(2, result.Count);
        var headphones = Assert.Single(result, d => d.DeviceId == "bt-2");
        Assert.Equal(18, headphones.Percentage);

        var mouse = Assert.Single(result, d => d.DeviceId == "logi-1");
        Assert.Equal("狗屁王鼠标", mouse.Name);
        Assert.Equal(82, mouse.Percentage);
        Assert.Equal("LogitechHidpp", mouse.SourceProvider);
        Assert.True(mouse.IsCharging);
    }

    [Theory]
    [InlineData("AirPods Pro", WirelessDeviceCategory.Headphones)]
    [InlineData("Logitech MX Master 3S Mouse", WirelessDeviceCategory.Mouse)]
    [InlineData("Keychron K3 Keyboard", WirelessDeviceCategory.Keyboard)]
    [InlineData("Xbox Wireless Controller", WirelessDeviceCategory.Gamepad)]
    [InlineData("Mystery Gadget", WirelessDeviceCategory.Other)]
    public void GuessCategoryFromName_MapsExpectedCategories(string name, WirelessDeviceCategory expected)
    {
        Assert.Equal(expected, BatteryAggregator.GuessCategoryFromName(name));
    }
}
