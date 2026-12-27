namespace DesktopWidgets.Core.Services;

public readonly record struct ParsedBatteryReading(int Percentage, bool? IsCharging);

public static class HidBatteryParsers
{
    /// <summary>
    /// Logitech HID++ 2.0 Unified Battery (Feature 0x1004), GetStatus response payload:
    /// [0] = state_of_charge (0..100), [1] = battery_level flags, [2] = charging_status.
    /// </summary>
    public static ParsedBatteryReading? ParseHidppUnifiedBattery(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 3)
        {
            return null;
        }

        var soc = payload[0];
        var levelFlags = payload[1];
        var status = payload[2];

        int? pct = soc is >= 1 and <= 100
            ? soc
            : MapHidppLevelFlags(levelFlags);

        if (pct is null)
        {
            return null;
        }

        bool? isCharging = status switch
        {
            0 => false, // Discharging
            1 or 2 or 3 or 4 => true, // Recharging / Almost full / Full / Slow recharge
            _ => null
        };

        return new ParsedBatteryReading(Math.Clamp(pct.Value, 0, 100), isCharging);
    }

    /// <summary>
    /// Logitech HID++ 2.0 Battery Status (Feature 0x1000), GetBatteryLevelStatus response payload:
    /// [0] = dischargeLevel (0..100), [1] = nextLevel, [2] = status.
    /// </summary>
    public static ParsedBatteryReading? ParseHidppBatteryStatus(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 3)
        {
            return null;
        }

        var pct = payload[0];
        if (pct > 100)
        {
            return null;
        }

        bool? isCharging = payload[2] switch
        {
            0 => false,
            1 or 2 or 3 or 4 => true,
            _ => null
        };

        return new ParsedBatteryReading(pct, isCharging);
    }

    /// <summary>
    /// Logitech HID++ 2.0 Battery Voltage (Feature 0x1001), GetBatteryVoltage response payload:
    /// [0..1] = big-endian voltage in mV, [2] = flags (bit 7 = charging).
    /// </summary>
    public static ParsedBatteryReading? ParseHidppBatteryVoltage(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 3)
        {
            return null;
        }

        var mv = (payload[0] << 8) | payload[1];
        if (mv < 2000 || mv > 5000)
        {
            return null;
        }

        // Standard single-cell Li-ion discharge curve approximation (3500 mV -> 0%, 4180 mV -> 100%).
        var pct = mv switch
        {
            >= 4180 => 100,
            <= 3500 => 5,
            _ => (int)Math.Round((mv - 3500.0) / (4180.0 - 3500.0) * 95.0 + 5.0)
        };

        var isCharging = (payload[2] & 0x80) != 0;
        return new ParsedBatteryReading(Math.Clamp(pct, 0, 100), isCharging);
    }

    /// <summary>
    /// Sony DualSense (PS5) HID input report parser.
    /// USB report 0x01: battery byte at offset 53.
    /// Bluetooth report 0x31: battery byte at offset 54.
    /// </summary>
    public static ParsedBatteryReading? ParseDualSenseBatteryReport(ReadOnlySpan<byte> report, bool isBluetooth)
    {
        var expectedId = isBluetooth ? (byte)0x31 : (byte)0x01;
        var offset = isBluetooth ? 54 : 53;

        if (report.Length <= offset || report[0] != expectedId)
        {
            return null;
        }

        var batteryByte = report[offset];
        var levelNibble = batteryByte & 0x0F;
        var stateNibble = (batteryByte >> 4) & 0x0F;

        var pct = stateNibble == 0x2
            ? 100
            : Math.Clamp(levelNibble * 10 + 5, 0, 100);

        bool? isCharging = stateNibble switch
        {
            0x0 => false,
            0x1 or 0x2 => true,
            _ => null
        };

        return new ParsedBatteryReading(pct, isCharging);
    }

    /// <summary>
    /// Sony DualShock 4 (PS4) HID input report parser.
    /// USB report 0x01: battery byte at offset 30.
    /// Bluetooth report 0x11: battery byte at offset 32.
    /// </summary>
    public static ParsedBatteryReading? ParseDualShock4BatteryReport(ReadOnlySpan<byte> report, bool isBluetooth)
    {
        var expectedId = isBluetooth ? (byte)0x11 : (byte)0x01;
        var offset = isBluetooth ? 32 : 30;

        if (report.Length <= offset || report[0] != expectedId)
        {
            return null;
        }

        var status = report[offset];
        var cableConnected = (status & 0x10) != 0;
        var level = status & 0x0F;

        var pct = cableConnected
            ? Math.Clamp(level * 10, 0, 100)
            : Math.Clamp(level * 10 + 5, 0, 100);

        return new ParsedBatteryReading(pct, cableConnected);
    }

    /// <summary>
    /// Builds the 17-byte Compx/ATK/VXE 2.4G wireless mouse battery query report (Report ID 0x08, Cmd 0x04, Checksum 0x49).
    /// </summary>
    public static byte[] BuildCompxAtkBatteryQuery()
    {
        var packet = new byte[17];
        packet[0] = 0x08;
        packet[1] = 0x04;
        packet[16] = 0x49; // sum of all 17 bytes == 0x55 mod 256
        return packet;
    }

    /// <summary>
    /// Parses a 17-byte Compx/ATK/VXE wireless mouse battery reply (VID 0x373B, UsagePage 0xFF02):
    /// [0]=0x08, [1]=0x04, [6]=percentage (0..100), [7]=charging (0/1), [16]=checksum (sum mod 256 == 0x55).
    /// </summary>
    public static ParsedBatteryReading? ParseCompxAtkBatteryReport(ReadOnlySpan<byte> report)
    {
        if (report.Length < 17 || report[0] != 0x08 || report[1] != 0x04)
        {
            return null;
        }

        var sum = 0;
        for (var i = 0; i < 17; i++) sum += report[i];
        if ((sum & 0xFF) != 0x55)
        {
            return null;
        }

        var pct = report[6];
        if (pct == 0 || pct > 100)
        {
            return null;
        }

        var isCharging = report[7] == 1;
        return new ParsedBatteryReading(pct, isCharging);
    }

    private static int? MapHidppLevelFlags(byte flags)
    {
        if ((flags & 0x08) != 0) return 90; // Full
        if ((flags & 0x04) != 0) return 55; // Good
        if ((flags & 0x02) != 0) return 20; // Low
        if ((flags & 0x01) != 0) return 5;  // Critical
        return null;
    }
}
