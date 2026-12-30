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
/// - GPU (NVML / PDH + D3DKMT WDDM) and Thermal/Power (PDH Thermal Zone, Energy Meter, PowrProf)
///   run on an independent background loop so driver latency NEVER stalls the 1s heartbeat.
/// </summary>
public sealed class Win32SystemMetricsProvider : ISystemMetricsProvider
{
    private readonly CpuUsageCalculator _cpuCalc = new();
    private readonly NetworkSpeedCalculator _netCalc = new();
    private readonly NvmlInterop _nvml = new();
    private readonly D3dKmtGpuMonitor _d3dKmt = new();
    private readonly PdhThermalPowerMonitor _thermalPower = new();
    private readonly CancellationTokenSource _telemetryCts = new();
    private readonly object _nicGate = new();

    private PdhGpuMonitor? _pdhGpu;
    private NetworkInterface[] _cachedNics = [];
    private DateTimeOffset _lastNicRefreshUtc = DateTimeOffset.MinValue;
    private GpuReading? _latestGpu;
    private double? _latestCpuTemp;
    private ResolvedPowerReading _latestPower;
    private double? _smoothedSystemWatts;
    private volatile bool _isPaused;
    private readonly object _sampleGate = new();
    private int _resetBaseline;
    private bool _disposed;

    public Win32SystemMetricsProvider(bool startPaused = false)
    {
        _isPaused = startPaused;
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

        // Start decoupled GPU / thermal / power polling loop so slow driver calls never jitter the 1s heartbeat.
        _ = Task.Run(() => RunTelemetryPollingLoopAsync(_telemetryCts.Token));
    }

    public void SetPaused(bool paused)
    {
        if (_isPaused && !paused) Interlocked.Exchange(ref _resetBaseline, 1);
        _isPaused = paused;
    }

    public SystemMetricsSnapshot Sample()
    {
        lock (_sampleGate)
        {
            if (Interlocked.Exchange(ref _resetBaseline, 0) != 0)
            {
                _cpuCalc.Reset();
                _netCalc.Reset();
            }
            return ReadMetrics();
        }
    }

    private SystemMetricsSnapshot ReadMetrics()
    {
        var now = DateTimeOffset.UtcNow;
        var cpu = SampleCpu();
        var (memUsedGb, memTotalGb, memPct) = SampleMemory();
        var (dlBps, ulBps) = SampleNetwork(now);
        var gpu = _latestGpu;
        var power = _latestPower;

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
            CapturedAtUtc: now,
            CpuTemperatureCelsius: _latestCpuTemp,
            SystemPowerWatts: power.SystemPowerWatts,
            PackagePowerWatts: power.PackagePowerWatts,
            GpuPowerWatts: power.GpuPowerWatts,
            IsEstimatedSystemPower: power.IsEstimated,
            IsOnBattery: power.IsOnBattery);
    }

    private async Task RunTelemetryPollingLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(1250));
        try
        {
            if (!_isPaused) PollTelemetryOnce();
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (_isPaused) continue;
                PollTelemetryOnce();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLogger.Warn($"Telemetry background loop ended: {ex.Message}");
        }
    }

    private void PollTelemetryOnce()
    {
        double? nvmlPowerWatts = null;

        try
        {
            GpuReading? reading = null;
            if (_nvml.IsAvailable)
            {
                reading = _nvml.Sample();
                nvmlPowerWatts = reading?.PowerWatts;
            }

            if (reading is null)
            {
                _pdhGpu ??= new PdhGpuMonitor();
                var pdh = _pdhGpu.Sample();
                var d3d = _d3dKmt.Sample();

                if (pdh is not null || d3d is not null)
                {
                    var name = !string.IsNullOrWhiteSpace(d3d?.Name)
                        ? d3d.Value.Name
                        : (pdh?.Name ?? "GPU");
                    reading = new GpuReading(
                        UtilizationPercent: pdh?.UtilizationPercent,
                        TemperatureCelsius: d3d?.TemperatureCelsius ?? pdh?.TemperatureCelsius,
                        MemoryUsedGb: pdh?.MemoryUsedGb,
                        MemoryTotalGb: pdh?.MemoryTotalGb,
                        Name: name);
                }
            }
            else if (!reading.Value.TemperatureCelsius.HasValue)
            {
                var d3d = _d3dKmt.Sample();
                if (d3d?.TemperatureCelsius is double fallbackTemp)
                {
                    reading = reading.Value with { TemperatureCelsius = fallbackTemp };
                }
            }

            if (reading is not null)
            {
                _latestGpu = reading;
            }
        }
        catch
        {
            // Preserve last valid GPU reading if driver transiently fails.
        }

        try
        {
            var tp = _thermalPower.Sample(nvmlPowerWatts);
            if (tp.CpuTemperatureCelsius.HasValue)
            {
                _latestCpuTemp = tp.CpuTemperatureCelsius;
            }

            var resolved = SystemPowerResolver.ResolvePower(tp.PowerInputs);
            if (resolved.SystemPowerWatts.HasValue)
            {
                // Light EMA smoothing removes 1-sample PD/battery cadence beats without sluggishness.
                var raw = resolved.SystemPowerWatts.Value;
                _smoothedSystemWatts = _smoothedSystemWatts.HasValue
                    ? (_smoothedSystemWatts.Value * 0.45) + (raw * 0.55)
                    : raw;
                resolved = resolved with { SystemPowerWatts = Math.Round(_smoothedSystemWatts.Value, 1) };
            }
            else
            {
                _smoothedSystemWatts = null;
            }

            _latestPower = resolved;
        }
        catch
        {
            // Preserve last valid thermal/power reading on transient error.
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
        _telemetryCts.Cancel();
        _telemetryCts.Dispose();
        _nvml.Dispose();
        _pdhGpu?.Dispose();
        _thermalPower.Dispose();
    }
}
