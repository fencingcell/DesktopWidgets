using DesktopWidgets.Core.Services;
using Xunit;

namespace DesktopWidgets.Tests;

public sealed class SystemMetricsMathTests
{
    [Fact]
    public void CpuUsageCalculator_ComputesAccurateDeltaPercentage()
    {
        var calc = new CpuUsageCalculator();

        Assert.Equal(0.0, calc.Update(1000, 2000, 1000));
        // Total delta = kernel(1000) + user(1000) = 2000; idle delta = 500 -> busy = 1500 -> 75%
        Assert.Equal(75.0, calc.Update(1500, 3000, 2000));
        // Zero delta returns 0 safely
        Assert.Equal(0.0, calc.Update(1500, 3000, 2000));
    }

    [Fact]
    public void NetworkSpeedCalculator_ComputesRatesAndFormatsUnits()
    {
        var calc = new NetworkSpeedCalculator(smoothingAlpha: 1.0);
        var t0 = DateTimeOffset.UtcNow;

        var first = calc.Update(1000, 500, t0);
        Assert.Equal((0.0, 0.0), first);

        var second = calc.Update(1000 + 2 * 1024 * 1024, 500 + 512 * 1024, t0.AddSeconds(2));
        Assert.Equal(1024 * 1024, second.DownloadBytesPerSec, precision: 1);
        Assert.Equal(256 * 1024, second.UploadBytesPerSec, precision: 1);

        Assert.Equal("0 B/s", NetworkSpeedCalculator.FormatRate(0));
        Assert.Equal("512 B/s", NetworkSpeedCalculator.FormatRate(512));
        Assert.Equal("12.5 KB/s", NetworkSpeedCalculator.FormatRate(12.5 * 1024));
        Assert.Equal("3.5 MB/s", NetworkSpeedCalculator.FormatRate(3.5 * 1024 * 1024));
        Assert.Equal("1.25 GB/s", NetworkSpeedCalculator.FormatRate(1.25 * 1024 * 1024 * 1024));
    }

    [Fact]
    public void SystemPowerResolver_ConvertsThermalZonesAndFiltersBogusReadings()
    {
        var t1 = SystemPowerResolver.ConvertDeciKelvinToCelsius(3212); // 48.05C
        var t2 = SystemPowerResolver.ConvertKelvinToCelsius(330);      // 56.85C
        Assert.NotNull(t1);
        Assert.NotNull(t2);

        var selected = SystemPowerResolver.SelectCpuTemperatureCelsius([-5.0, 0.0, 27.8, t1!.Value, t2!.Value, 250.0]);
        Assert.Equal(56.9, selected);

        Assert.Null(SystemPowerResolver.SelectCpuTemperatureCelsius([0.0, 5.0, 140.0]));
    }

    [Fact]
    public void SystemPowerResolver_ResolvesAcChargingBatteryAndDesktopPowerAccurately()
    {
        // 1. Plugged in + fast charging: subtract battery charge intake from adapter System Power
        var acCharging = SystemPowerResolver.ResolvePower(new PowerSensorInputs(
            AcOnLine: true,
            IsCharging: true,
            IsDischarging: false,
            BatteryRateWatts: 46.5,
            EnergyMeterSystemWatts: 63.6,
            EnergyMeterPackageWatts: 12.2,
            EnergyMeterGpuWatts: 2.3,
            PowerMeterTotalWatts: null,
            NvmlGpuWatts: null));
        Assert.Equal(17.1, acCharging.SystemPowerWatts);
        Assert.False(acCharging.IsEstimated);
        Assert.False(acCharging.IsOnBattery);

        // 2. Running on battery: use exact battery discharge rate
        var onBattery = SystemPowerResolver.ResolvePower(new PowerSensorInputs(
            AcOnLine: false,
            IsCharging: false,
            IsDischarging: true,
            BatteryRateWatts: -18.4,
            EnergyMeterSystemWatts: null,
            EnergyMeterPackageWatts: 9.1,
            EnergyMeterGpuWatts: 1.8,
            PowerMeterTotalWatts: null,
            NvmlGpuWatts: null));
        Assert.Equal(18.4, onBattery.SystemPowerWatts);
        Assert.False(onBattery.IsEstimated);
        Assert.True(onBattery.IsOnBattery);

        // 3. Desktop without board-level System Power: sum CPU/APU package + NVML dGPU and mark estimated
        var desktop = SystemPowerResolver.ResolvePower(new PowerSensorInputs(
            AcOnLine: true,
            IsCharging: false,
            IsDischarging: false,
            BatteryRateWatts: null,
            EnergyMeterSystemWatts: null,
            EnergyMeterPackageWatts: 45.2,
            EnergyMeterGpuWatts: null,
            PowerMeterTotalWatts: null,
            NvmlGpuWatts: 110.5));
        Assert.Equal(155.7, desktop.SystemPowerWatts);
        Assert.True(desktop.IsEstimated);
        Assert.False(desktop.IsOnBattery);

        // 4. Clean GPU adapter strings cleanly
        Assert.Equal("AMD Radeon 860M", SystemPowerResolver.CleanGpuName("AMD Radeon(TM) 860M Graphics"));
        Assert.Equal("RTX 5060 Laptop GPU", SystemPowerResolver.CleanGpuName("NVIDIA GeForce RTX 5060 Laptop GPU"));
    }
}
