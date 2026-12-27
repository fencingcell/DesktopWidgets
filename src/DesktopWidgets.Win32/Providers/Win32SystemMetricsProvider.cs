using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using DesktopWidgets.Core.Models;
using DesktopWidgets.Core.Providers;
using DesktopWidgets.Core.Services;
using DesktopWidgets.Win32.Interop;

namespace DesktopWidgets.Win32.Providers;

public sealed class Win32SystemMetricsProvider : ISystemMetricsProvider
{
    private readonly CpuUsageCalculator _cpuCalc = new();
    private readonly NetworkSpeedCalculator _netCalc = new();
    private readonly NvmlInterop _nvml = new();
    private readonly PdhGpuMonitor? _pdhGpu;

    public Win32SystemMetricsProvider()
    {
        // Only initialize PDH GPU fallback if NVML is unavailable to save memory and CPU.
        if (!_nvml.IsAvailable)
        {
            _pdhGpu = new PdhGpuMonitor();
        }

        // Prime CPU & network baselines so first UI tick already has meaningful values.
        SampleCpu();
        SampleNetwork(DateTimeOffset.UtcNow);
    }

    public SystemMetricsSnapshot Sample()
    {
        var now = DateTimeOffset.UtcNow;
        var cpu = SampleCpu();
        var (memUsedGb, memTotalGb, memPct) = SampleMemory();
        var (dlBps, ulBps) = SampleNetwork(now);

        var gpu = _nvml.IsAvailable ? _nvml.Sample() : _pdhGpu?.Sample();

        return new SystemMetricsSnapshot(
            CpuPercent: cpu,
            GpuPercent: gpu?.UtilizationPercent,
            GpuTemperatureCelsius: gpu?.TemperatureCelsius,
            GpuMemoryUsedGb: gpu?.MemoryUsedGb,
            GpuMemoryTotalGb: gpu?.MemoryTotalGb,
            GpuName: gpu?.Name ?? "GPU",
            MemoryUsedGb: memUsedGb,
            MemoryTotalGb: memTotalGb,
            MemoryPercent: memPct,
            DownloadBytesPerSec: dlBps,
            UploadBytesPerSec: ulBps,
            CapturedAtUtc: now);
    }

    private double SampleCpu()
    {
        if (!NativeMethods.GetSystemTimes(out var idle, out var kernel, out var user))
        {
            return 0.0;
        }

        return _cpuCalc.Update(idle.ToUInt64(), kernel.ToUInt64(), user.ToUInt64());
    }

    private static (double UsedGb, double TotalGb, double Percent) SampleMemory()
    {
        var mem = new NativeMethods.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<NativeMethods.MEMORYSTATUSEX>() };
        if (!NativeMethods.GlobalMemoryStatusEx(ref mem) || mem.ullTotalPhys == 0)
        {
            return (0, 0, 0);
        }

        const double gib = 1024.0 * 1024.0 * 1024.0;
        var totalGb = mem.ullTotalPhys / gib;
        var usedGb = (mem.ullTotalPhys - mem.ullAvailPhys) / gib;
        var pct = Math.Clamp((double)(mem.ullTotalPhys - mem.ullAvailPhys) / mem.ullTotalPhys * 100.0, 0.0, 100.0);

        return (Math.Round(usedGb, 1), Math.Round(totalGb, 1), Math.Round(pct, 1));
    }

    private (double DownloadBps, double UploadBps) SampleNetwork(DateTimeOffset now)
    {
        long totalRx = 0;
        long totalTx = 0;

        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

                var desc = nic.Description;
                if (desc.Contains("Virtual", StringComparison.OrdinalIgnoreCase) ||
                    desc.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase) ||
                    desc.Contains("VMware", StringComparison.OrdinalIgnoreCase) ||
                    desc.Contains("Loopback", StringComparison.OrdinalIgnoreCase) ||
                    desc.Contains("WSL", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var stats = nic.GetIPv4Statistics();
                totalRx += stats.BytesReceived;
                totalTx += stats.BytesSent;
            }
        }
        catch
        {
            return (0, 0);
        }

        return _netCalc.Update(totalRx, totalTx, now);
    }

    public void Dispose()
    {
        _nvml.Dispose();
        _pdhGpu?.Dispose();
    }
}
