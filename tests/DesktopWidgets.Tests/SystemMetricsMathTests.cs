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
}
