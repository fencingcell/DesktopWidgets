using System.Runtime.InteropServices;
using System.Text;
using DesktopWidgets.Core.Logging;
using DesktopWidgets.Core.Services;

namespace DesktopWidgets.Win32.Providers;

public readonly record struct GpuReading(
    double? UtilizationPercent,
    double? TemperatureCelsius,
    double? MemoryUsedGb,
    double? MemoryTotalGb,
    string Name,
    double? PowerWatts = null);

internal sealed unsafe class NvmlInterop : IDisposable
{
    private const uint NvmlTemperatureGpu = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlUtilization
    {
        public uint Gpu;
        public uint Memory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlMemory
    {
        public ulong Total;
        public ulong Free;
        public ulong Used;
    }

    private delegate int NvmlInitDelegate();
    private delegate int NvmlShutdownDelegate();
    private delegate int NvmlDeviceGetCountDelegate(out uint deviceCount);
    private delegate int NvmlDeviceGetHandleByIndexDelegate(uint index, out IntPtr device);
    private delegate int NvmlDeviceGetNameDelegate(IntPtr device, byte* name, uint length);
    private delegate int NvmlDeviceGetUtilizationRatesDelegate(IntPtr device, out NvmlUtilization utilization);
    private delegate int NvmlDeviceGetMemoryInfoDelegate(IntPtr device, out NvmlMemory memory);
    private delegate int NvmlDeviceGetTemperatureDelegate(IntPtr device, uint sensorType, out uint temp);
    private delegate int NvmlDeviceGetPowerUsageDelegate(IntPtr device, out uint powerMilliwatts);

    private IntPtr _libHandle;
    private IntPtr _deviceHandle;
    private bool _initialized;
    private string _gpuName = "NVIDIA GPU";

    private NvmlShutdownDelegate? _shutdown;
    private NvmlDeviceGetUtilizationRatesDelegate? _getUtil;
    private NvmlDeviceGetMemoryInfoDelegate? _getMem;
    private NvmlDeviceGetTemperatureDelegate? _getTemp;
    private NvmlDeviceGetPowerUsageDelegate? _getPower;

    public bool IsAvailable => _initialized && _deviceHandle != IntPtr.Zero;

    public NvmlInterop()
    {
        TryInitialize();
    }

    private void TryInitialize()
    {
        string[] candidatePaths =
        [
            "nvml.dll",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvml.dll")
        ];

        foreach (var path in candidatePaths)
        {
            if (NativeLibrary.TryLoad(path, out _libHandle))
            {
                break;
            }
        }

        if (_libHandle == IntPtr.Zero)
        {
            return;
        }

        try
        {
            var init = GetExport<NvmlInitDelegate>("nvmlInit_v2") ?? GetExport<NvmlInitDelegate>("nvmlInit");
            _shutdown = GetExport<NvmlShutdownDelegate>("nvmlShutdown");
            var getCount = GetExport<NvmlDeviceGetCountDelegate>("nvmlDeviceGetCount_v2") ?? GetExport<NvmlDeviceGetCountDelegate>("nvmlDeviceGetCount");
            var getHandle = GetExport<NvmlDeviceGetHandleByIndexDelegate>("nvmlDeviceGetHandleByIndex_v2") ?? GetExport<NvmlDeviceGetHandleByIndexDelegate>("nvmlDeviceGetHandleByIndex");
            var getName = GetExport<NvmlDeviceGetNameDelegate>("nvmlDeviceGetName");
            _getUtil = GetExport<NvmlDeviceGetUtilizationRatesDelegate>("nvmlDeviceGetUtilizationRates");
            _getMem = GetExport<NvmlDeviceGetMemoryInfoDelegate>("nvmlDeviceGetMemoryInfo");
            _getTemp = GetExport<NvmlDeviceGetTemperatureDelegate>("nvmlDeviceGetTemperature");
            _getPower = GetExport<NvmlDeviceGetPowerUsageDelegate>("nvmlDeviceGetPowerUsage");

            if (init is null || getCount is null || getHandle is null || init() != 0)
            {
                CleanupLibrary();
                return;
            }

            _initialized = true;
            if (getCount(out var count) != 0 || count == 0)
            {
                Dispose();
                return;
            }

            if (getHandle(0, out _deviceHandle) != 0 || _deviceHandle == IntPtr.Zero)
            {
                Dispose();
                return;
            }

            if (getName is not null)
            {
                Span<byte> buf = stackalloc byte[96];
                fixed (byte* p = buf)
                {
                    if (getName(_deviceHandle, p, (uint)buf.Length) == 0)
                    {
                        var nul = buf.IndexOf((byte)0);
                        var len = nul >= 0 ? nul : buf.Length;
                        var parsed = Encoding.UTF8.GetString(buf[..len]).Trim();
                        if (!string.IsNullOrWhiteSpace(parsed))
                        {
                            _gpuName = SystemPowerResolver.CleanGpuName(parsed);
                        }
                    }
                }
            }

            AppLogger.Info($"NVML initialized for '{_gpuName}'.");
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"NVML initialization skipped: {ex.Message}");
            Dispose();
        }
    }

    public GpuReading? Sample()
    {
        if (!IsAvailable) return null;

        try
        {
            double? utilPct = null;
            if (_getUtil is not null && _getUtil(_deviceHandle, out var util) == 0)
            {
                utilPct = Math.Clamp(util.Gpu, 0, 100);
            }

            double? tempC = null;
            if (_getTemp is not null && _getTemp(_deviceHandle, NvmlTemperatureGpu, out var temp) == 0 && temp is > 0 and < 150)
            {
                tempC = temp;
            }

            double? memUsedGb = null;
            double? memTotalGb = null;
            if (_getMem is not null && _getMem(_deviceHandle, out var mem) == 0 && mem.Total > 0)
            {
                const double gib = 1024.0 * 1024.0 * 1024.0;
                memUsedGb = Math.Round(mem.Used / gib, 2);
                memTotalGb = Math.Round(mem.Total / gib, 2);
            }

            double? powerWatts = null;
            if (_getPower is not null && _getPower(_deviceHandle, out var powerMw) == 0 && powerMw is > 0 and < 1_500_000)
            {
                powerWatts = Math.Round(powerMw / 1000.0, 1);
            }

            return new GpuReading(utilPct, tempC, memUsedGb, memTotalGb, _gpuName, powerWatts);
        }
        catch
        {
            return null;
        }
    }

    private T? GetExport<T>(string symbol) where T : Delegate
    {
        return NativeLibrary.TryGetExport(_libHandle, symbol, out var addr)
            ? Marshal.GetDelegateForFunctionPointer<T>(addr)
            : null;
    }

    private void CleanupLibrary()
    {
        if (_libHandle != IntPtr.Zero)
        {
            NativeLibrary.Free(_libHandle);
            _libHandle = IntPtr.Zero;
        }
    }

    public void Dispose()
    {
        if (_initialized)
        {
            try { _shutdown?.Invoke(); } catch { }
            _initialized = false;
        }
        _deviceHandle = IntPtr.Zero;
        CleanupLibrary();
    }
}
