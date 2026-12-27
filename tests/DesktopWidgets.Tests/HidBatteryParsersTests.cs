using DesktopWidgets.Core.Services;
using Xunit;

namespace DesktopWidgets.Tests;

public sealed class HidBatteryParsersTests
{
    [Fact]
    public void ParseHidppUnifiedBattery_ReadsSocAndChargingState()
    {
        var reading = HidBatteryParsers.ParseHidppUnifiedBattery([76, 0x04, 0x01]);
        Assert.NotNull(reading);
        Assert.Equal(76, reading.Value.Percentage);
        Assert.True(reading.Value.IsCharging);
    }

    [Fact]
    public void ParseHidppUnifiedBattery_FallsBackToLevelFlagsWhenSocZero()
    {
        var reading = HidBatteryParsers.ParseHidppUnifiedBattery([0, 0x02, 0x00]);
        Assert.NotNull(reading);
        Assert.Equal(20, reading.Value.Percentage);
        Assert.False(reading.Value.IsCharging);
    }

    [Fact]
    public void ParseHidppBatteryStatus_ReadsPercentageAndDischarging()
    {
        var reading = HidBatteryParsers.ParseHidppBatteryStatus([45, 20, 0x00]);
        Assert.NotNull(reading);
        Assert.Equal(45, reading.Value.Percentage);
        Assert.False(reading.Value.IsCharging);
    }

    [Fact]
    public void ParseHidppBatteryVoltage_ConvertsMillivoltsToPercent()
    {
        // 3840 mV = 0x0F00, flags = 0x80 (charging)
        var reading = HidBatteryParsers.ParseHidppBatteryVoltage([0x0F, 0x00, 0x80]);
        Assert.NotNull(reading);
        Assert.InRange(reading.Value.Percentage, 45, 60);
        Assert.True(reading.Value.IsCharging);
    }

    [Fact]
    public void ParseDualSenseBatteryReport_HandlesUsbAndBluetoothOffsets()
    {
        var usb = new byte[64];
        usb[0] = 0x01;
        usb[53] = 0x16; // charging (0x1), level 6 -> 65%
        var usbReading = HidBatteryParsers.ParseDualSenseBatteryReport(usb, isBluetooth: false);
        Assert.NotNull(usbReading);
        Assert.Equal(65, usbReading.Value.Percentage);
        Assert.True(usbReading.Value.IsCharging);

        var bt = new byte[78];
        bt[0] = 0x31;
        bt[54] = 0x08; // discharging (0x0), level 8 -> 85%
        var btReading = HidBatteryParsers.ParseDualSenseBatteryReport(bt, isBluetooth: true);
        Assert.NotNull(btReading);
        Assert.Equal(85, btReading.Value.Percentage);
        Assert.False(btReading.Value.IsCharging);
    }

    [Fact]
    public void ParseDualShock4BatteryReport_HandlesBluetoothOffset()
    {
        var bt = new byte[78];
        bt[0] = 0x11;
        bt[32] = 0x17; // cable bit 0x10 + level 7 -> 70%, charging
        var reading = HidBatteryParsers.ParseDualShock4BatteryReport(bt, isBluetooth: true);
        Assert.NotNull(reading);
        Assert.Equal(70, reading.Value.Percentage);
        Assert.True(reading.Value.IsCharging);
    }

    [Fact]
    public void ParseCompxAtkBatteryReport_ValidatesChecksumAndParsesPercentAndCharging()
    {
        var query = HidBatteryParsers.BuildCompxAtkBatteryQuery();
        Assert.Equal(17, query.Length);
        Assert.Equal(0x55, query.Sum(b => (int)b) & 0xFF);

        var reply = new byte[17];
        reply[0] = 0x08;
        reply[1] = 0x04;
        reply[6] = 68; // 68%
        reply[7] = 1;  // charging
        var partialSum = 0;
        for (var i = 0; i < 16; i++) partialSum += reply[i];
        reply[16] = (byte)((0x55 - partialSum) & 0xFF);

        var reading = HidBatteryParsers.ParseCompxAtkBatteryReport(reply);
        Assert.NotNull(reading);
        Assert.Equal(68, reading.Value.Percentage);
        Assert.True(reading.Value.IsCharging);

        // Corrupt checksum rejected
        reply[16] ^= 0x01;
        Assert.Null(HidBatteryParsers.ParseCompxAtkBatteryReport(reply));
    }
}
