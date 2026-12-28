namespace DesktopWidgets.Core.Services;

public readonly record struct PowerSensorInputs(
    bool AcOnLine,
    bool IsCharging,
    bool IsDischarging,
    double? BatteryRateWatts,
    double? EnergyMeterSystemWatts,
    double? EnergyMeterPackageWatts,
    double? EnergyMeterGpuWatts,
    double? PowerMeterTotalWatts,
    double? NvmlGpuWatts);

public readonly record struct ResolvedPowerReading(
    double? SystemPowerWatts,
    double? PackagePowerWatts,
    double? GpuPowerWatts,
    bool IsEstimated,
    bool IsOnBattery);

/// <summary>
/// Pure hardware telemetry normalization for CPU thermal zones, GPU display names,
/// and whole-system power consumption across laptops (AC charging / AC full / battery) and desktops.
/// </summary>
public static class SystemPowerResolver
{
    public static double? SelectCpuTemperatureCelsius(IEnumerable<double> candidateCelsius)
    {
        double? best = null;
        foreach (var raw in candidateCelsius)
        {
            if (double.IsNaN(raw) || double.IsInfinity(raw)) continue;
            if (raw is < 15.0 or > 115.0) continue;

            if (!best.HasValue || raw > best.Value)
            {
                best = raw;
            }
        }

        return best.HasValue ? Math.Round(best.Value, 1) : null;
    }

    public static double? ConvertDeciKelvinToCelsius(double deciKelvin)
    {
        if (double.IsNaN(deciKelvin) || double.IsInfinity(deciKelvin) || deciKelvin <= 2000.0)
        {
            return null;
        }
        return (deciKelvin / 10.0) - 273.15;
    }

    public static double? ConvertKelvinToCelsius(double kelvin)
    {
        if (double.IsNaN(kelvin) || double.IsInfinity(kelvin) || kelvin <= 200.0)
        {
            return null;
        }
        return kelvin - 273.15;
    }

    public static ResolvedPowerReading ResolvePower(PowerSensorInputs input)
    {
        var packageW = SanitizePositiveWatts(input.EnergyMeterPackageWatts);
        var gpuW = SanitizePositiveWatts(input.NvmlGpuWatts) ?? SanitizePositiveWatts(input.EnergyMeterGpuWatts);
        var componentFloor = (packageW ?? 0.0) + (SanitizePositiveWatts(input.NvmlGpuWatts) ?? 0.0);

        var onBattery = !input.AcOnLine && input.IsDischarging;

        // 1. On battery: Windows SystemBatteryState discharge rate is exact whole-laptop power draw.
        if (onBattery && input.BatteryRateWatts.HasValue)
        {
            var dischargeW = Math.Abs(input.BatteryRateWatts.Value);
            if (dischargeW is >= 1.0 and <= 400.0)
            {
                var finalBatW = Math.Max(dischargeW, componentFloor);
                return new ResolvedPowerReading(
                    SystemPowerWatts: Math.Round(finalBatW, 1),
                    PackagePowerWatts: RoundNullable(packageW),
                    GpuPowerWatts: RoundNullable(gpuW),
                    IsEstimated: false,
                    IsOnBattery: true);
            }
        }

        // 2. Direct platform power sensor from Windows 11 Energy Meter ("System Power") or ACPI Power Meter.
        var directPlatformW = SanitizePositiveWatts(input.EnergyMeterSystemWatts)
                              ?? SanitizePositiveWatts(input.PowerMeterTotalWatts);
        if (directPlatformW.HasValue && directPlatformW.Value >= 1.0)
        {
            var netSystemW = directPlatformW.Value;

            // Many USB-C PD laptops report total adapter input power in Energy Meter(System Power),
            // which includes battery fast-charging power while Charging == true. Subtract charge rate
            // so the user sees actual system consumption rather than charger + battery intake.
            if (input.AcOnLine && input.IsCharging && input.BatteryRateWatts is > 0.5)
            {
                var chargeW = input.BatteryRateWatts.Value;
                if (netSystemW > chargeW + 2.0)
                {
                    netSystemW -= chargeW;
                }
            }

            if (componentFloor > 0.5 && netSystemW < componentFloor)
            {
                netSystemW = componentFloor;
            }

            return new ResolvedPowerReading(
                SystemPowerWatts: Math.Round(netSystemW, 1),
                PackagePowerWatts: RoundNullable(packageW),
                GpuPowerWatts: RoundNullable(gpuW),
                IsEstimated: false,
                IsOnBattery: onBattery);
        }

        // 3. Fallback (typically desktop PCs without a board-level Energy Meter):
        // Sum CPU/APU package power + discrete GPU power and mark as Package/Estimated so labeling stays honest.
        var fallbackSum = (packageW ?? 0.0) + (SanitizePositiveWatts(input.NvmlGpuWatts) ?? 0.0);
        if (fallbackSum < 0.5 && gpuW.HasValue)
        {
            fallbackSum = gpuW.Value;
        }

        if (fallbackSum >= 0.5)
        {
            return new ResolvedPowerReading(
                SystemPowerWatts: Math.Round(fallbackSum, 1),
                PackagePowerWatts: RoundNullable(packageW),
                GpuPowerWatts: RoundNullable(gpuW),
                IsEstimated: true,
                IsOnBattery: onBattery);
        }

        return new ResolvedPowerReading(null, RoundNullable(packageW), RoundNullable(gpuW), false, onBattery);
    }

    public static string CleanGpuName(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName)) return "GPU";
        var cleaned = rawName.Trim()
            .Replace("NVIDIA GeForce ", "", StringComparison.OrdinalIgnoreCase)
            .Replace("(TM)", "", StringComparison.OrdinalIgnoreCase)
            .Replace("(R)", "", StringComparison.OrdinalIgnoreCase)
            .Replace(" Graphics", "", StringComparison.OrdinalIgnoreCase);

        while (cleaned.Contains("  ", StringComparison.Ordinal))
        {
            cleaned = cleaned.Replace("  ", " ", StringComparison.Ordinal);
        }

        return string.IsNullOrWhiteSpace(cleaned) ? "GPU" : cleaned.Trim();
    }

    private static double? SanitizePositiveWatts(double? w)
    {
        if (!w.HasValue || double.IsNaN(w.Value) || double.IsInfinity(w.Value)) return null;
        return w.Value is > 0.05 and <= 1500.0 ? w.Value : null;
    }

    private static double? RoundNullable(double? value)
        => value.HasValue ? Math.Round(value.Value, 1) : null;
}
