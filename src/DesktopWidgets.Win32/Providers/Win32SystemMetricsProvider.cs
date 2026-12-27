using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using DesktopWidgets.Core.Logging;
using DesktopWidgets.Core.Models;
using DesktopWidgets.Core.Providers;
using DesktopWidgets.Core.Services;
using DesktopWidgets.Win32.Interop;

namespace DesktopWidgets.Win32.Providers;

/// <summary>
/// High-precision, zero-jank system metrics provider:
/// - CPU/RAM/Network sample synchronously in &lt; 0.5 ms using GetSystemTimes, GlobalMemoryStatusEx,
///   and cached physical NetworkInterface handles (re-enumerated only every 30s or on network change).
/// - GPU NVML / PDH sampling runs on an independent background loop so laptop Optimus GPU D3 wake
///   latency NEVER stalls or drops the steady 1-second CPU/RAM/Network heartbeat.
/// </summary>
public sealed class Win32SystemMetricsProvider : ISystemMetricsProvider
{
    private readonly CpuUsageCalculator _cpuCalc = new();
    private readonly NetworkSpeedCalculator _netCalc = new();
    private readonly NvmlInterop _nvml = new();
    private readonly PdhGpuMonitor? _pdhGpu;
    private readonly CancellationTokenSource _gpuCts = new();
    private readonly object _nicGate = new();

    private NetworkInterface[] _cachedNics = [];
    private DateTimeOffset _lastNicRefreshUtc = DateTimeOffset.MinValue;
    private GpuReading? _latestGpu;
    private volatile bool _isPaused;
    private bool _disposed;

    public Win32SystemMetricsProvider()
    {
        if (!_nvml.IsAvailable)
        {
            _pdhGpu = new PdhGpuMonitor();
        }

        NetworkChange.NetworkAddressChanged += OnNetworkTopologyChanged;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkTopologyChanged;

        // Prime CPU & network baselines so first UI tick already has accurate rates.
        RefreshNetworkInterfaces();
        SampleCpu();
        SampleNetwork(DateTimeOffset.UtcNow);

        // Start decoupled GPU polling loop so slow NVML calls never jitter the 1s heartbeat.
        _ = Task.Run(() => RunGpuPollingLoopAsync(_gpuCts.Token));
    }

    public void SetPaused(bool paused) => _isPaused = paused;

    public SystemMetricsSnapshot Sample()
    {
        var now = DateTimeOffset.UtcNow;
        var cpu = SampleCpu();
        var (memUsedGb, memTotalGb, memPct) = SampleMemory();
        var (dlBps, ulBps) = SampleNetwork(now);
        var gpu = _latestGpu;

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

    private async Task RunGpuPollingLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(1250));
        try
        {
            // Initial GPU sample immediately at startup.
            PollGpuOnce();
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (_isPaused) continue;
                PollGpuOnce();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLogger.Warn($"GPU background loop ended: {ex.Message}");
        }
    }

    private void PollGpuOnce()
    {
        try
        {
            var reading = _nvml.IsAvailable ? _nvml.Sample() : _pdhGpu?.Sample();
            if (reading is not null)
            {
                _latestGpu = reading;
            }
        }
        catch
        {
            // Preserve last valid GPU reading if driver transiently fails.
        }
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
        if ((now - _lastNicRefreshUtc).TotalSeconds >= 30)
        {
            RefreshNetworkInterfaces();
        }

        NetworkInterface[] nics;
        lock (_nicGate)
        {
            nics = _cachedNics;
        }

        long totalRx = 0;
        long totalTx = 0;

        try
        {
            foreach (var nic in nics)
            {
                var stats = nic.GetIPv4Statistics();
                totalRx += stats.BytesReceived;
                totalTx += stats.BytesSent;
            }
        }
        catch
        {
            // Adapter went away; refresh list next tick.
            _lastNicRefreshUtc = DateTimeOffset.MinValue;
            return (0, 0);
        }

        return _netCalc.Update(totalRx, totalTx, now);
    }

    private void OnNetworkTopologyChanged(object? sender, EventArgs e)
    {
        _lastNicRefreshUtc = DateTimeOffset.MinValue;
    }

    private void RefreshNetworkInterfaces()
    {
        try
        {
            var active = NetworkInterface.GetAllNetworkInterfaces()
                .Where(nic =>
                    nic.OperationalStatus == OperationalStatus.Up &&
                    nic.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) &&
                    !IsVirtualAdapter(nic.Description))
                .ToArray();

            lock (_nicGate)
            {
                _cachedNics = active;
                _lastNicRefreshUtc = DateTimeOffset.UtcNow;
            }
        }
        catch
        {
            // Keep previous cache on transient error.
        }
    }

    private static bool IsVirtualAdapter(string desc)
        => desc.Contains("Virtual", StringComparison.OrdinalIgnoreCase) ||
           desc.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase) ||
           desc.Contains("VMware", StringComparison.OrdinalIgnoreCase) ||
           desc.Contains("Loopback", StringComparison.OrdinalIgnoreCase) ||
           desc.Contains("WSL", StringComparison.OrdinalIgnoreCase);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        NetworkChange.NetworkAddressChanged -= OnNetworkTopologyChanged;
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkTopologyChanged;
        _gpuCts.Cancel();
        _gpuCts.Dispose();
        _nvml.Dispose();
        _pdhGpu?.Dispose();
    }
}
