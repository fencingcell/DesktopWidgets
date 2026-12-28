using System.Runtime.InteropServices;
using DesktopWidgets.Core.Logging;
using DesktopWidgets.Core.Services;

namespace DesktopWidgets.Win32.Providers;

internal readonly record struct ThermalAndPowerReading(
    double? CpuTemperatureCelsius,
    PowerSensorInputs PowerInputs);

/// <summary>
/// Zero-admin Windows 10/11 hardware thermal and power telemetry using native PDH English counters
/// (\Thermal Zone Information, \Energy Meter, \Power Meter) plus PowrProf SystemBatteryState.
/// </summary>
internal sealed class PdhThermalPowerMonitor : IDisposable
{
    private const uint PDH_FMT_DOUBLE = 0x00000200;
    private const uint PDH_MORE_DATA = 0x800007D2;
    private const int SystemBatteryStateLevel = 5;

    [StructLayout(LayoutKind.Sequential)]
    private struct PDH_FMT_COUNTERVALUE
    {
        public uint CStatus;
        public double DoubleValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PDH_FMT_COUNTERVALUE_ITEM
    {
        public IntPtr szName;
        public PDH_FMT_COUNTERVALUE FmtValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_BATTERY_STATE
    {
        public byte AcOnLine;
        public byte BatteryPresent;
        public byte Charging;
        public byte Discharging;
        public byte Spare0;
        public byte Spare1;
        public byte Spare2;
        public byte Tag;
        public uint MaxCapacity;
        public uint RemainingCapacity;
        public int Rate; // milliwatts (positive = charging, negative = discharging)
        public uint EstimatedTime;
        public uint DefaultAlert1;
        public uint DefaultAlert2;
    }

    [DllImport("pdh.dll")]
    private static extern uint PdhOpenQuery(IntPtr szDataSource, IntPtr dwUserData, out IntPtr phQuery);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(IntPtr hQuery, string szFullCounterPath, IntPtr dwUserData, out IntPtr phCounter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr hQuery);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhGetFormattedCounterArrayW(
        IntPtr hCounter,
        uint dwFormat,
        ref uint lpdwBufferSize,
        ref uint lpdwItemCount,
        IntPtr itemBuffer);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr hQuery);

    [DllImport("powrprof.dll")]
    private static extern uint CallNtPowerInformation(
        int informationLevel,
        IntPtr inputBuffer,
        uint inputBufferLength,
        out SYSTEM_BATTERY_STATE outputBuffer,
        uint outputBufferLength);

    private IntPtr _query;
    private IntPtr _highPrecTempCounter;
    private IntPtr _stdTempCounter;
    private IntPtr _energyMeterPowerCounter;
    private IntPtr _powerMeterCounter;
    private bool _loggedInit;

    public PdhThermalPowerMonitor()
    {
        try
        {
            if (PdhOpenQuery(IntPtr.Zero, IntPtr.Zero, out _query) != 0)
            {
                return;
            }

            if (PdhAddEnglishCounterW(_query, @"\Thermal Zone Information(*)\High Precision Temperature", IntPtr.Zero, out _highPrecTempCounter) != 0)
            {
                _highPrecTempCounter = IntPtr.Zero;
            }

            if (PdhAddEnglishCounterW(_query, @"\Thermal Zone Information(*)\Temperature", IntPtr.Zero, out _stdTempCounter) != 0)
            {
                _stdTempCounter = IntPtr.Zero;
            }

            if (PdhAddEnglishCounterW(_query, @"\Energy Meter(*)\Power", IntPtr.Zero, out _energyMeterPowerCounter) != 0)
            {
                _energyMeterPowerCounter = IntPtr.Zero;
            }

            if (PdhAddEnglishCounterW(_query, @"\Power Meter(*)\Power", IntPtr.Zero, out _powerMeterCounter) != 0)
            {
                _powerMeterCounter = IntPtr.Zero;
            }

            if (_highPrecTempCounter != IntPtr.Zero ||
                _stdTempCounter != IntPtr.Zero ||
                _energyMeterPowerCounter != IntPtr.Zero ||
                _powerMeterCounter != IntPtr.Zero)
            {
                PdhCollectQueryData(_query);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"PdhThermalPowerMonitor init skipped: {ex.Message}");
            Dispose();
        }
    }

    public ThermalAndPowerReading Sample(double? nvmlGpuWatts)
    {
        double? cpuTemp = null;
        double? emSystemW = null;
        double? emPackageW = null;
        double? emGpuW = null;
        double? powerMeterW = null;

        if (_query != IntPtr.Zero)
        {
            try
            {
                if (PdhCollectQueryData(_query) == 0)
                {
                    cpuTemp = SampleCpuTemperature();
                    SampleEnergyMeter(out emSystemW, out emPackageW, out emGpuW);
                    powerMeterW = SamplePowerMeter();
                }
            }
            catch
            {
                // Ignore transient PDH errors.
            }
        }

        var (acOnLine, charging, discharging, batRateW) = SampleBatteryState();

        var inputs = new PowerSensorInputs(
            AcOnLine: acOnLine,
            IsCharging: charging,
            IsDischarging: discharging,
            BatteryRateWatts: batRateW,
            EnergyMeterSystemWatts: emSystemW,
            EnergyMeterPackageWatts: emPackageW,
            EnergyMeterGpuWatts: emGpuW,
            PowerMeterTotalWatts: powerMeterW,
            NvmlGpuWatts: nvmlGpuWatts);

        if (!_loggedInit && (cpuTemp.HasValue || emSystemW.HasValue || emPackageW.HasValue || batRateW.HasValue))
        {
            _loggedInit = true;
            AppLogger.Info(
                $"Thermal/Power sensors active: cpuTemp={cpuTemp?.ToString("0.0") ?? "n/a"}C, " +
                $"emSys={emSystemW?.ToString("0.0") ?? "n/a"}W, emPkg={emPackageW?.ToString("0.0") ?? "n/a"}W, " +
                $"batRate={batRateW?.ToString("0.0") ?? "n/a"}W (AC={acOnLine}, chg={charging}, dis={discharging}).");
        }

        return new ThermalAndPowerReading(cpuTemp, inputs);
    }

    private double? SampleCpuTemperature()
    {
        var candidates = new List<double>();

        if (_highPrecTempCounter != IntPtr.Zero)
        {
            foreach (var (_, value) in ReadCounterArray(_highPrecTempCounter))
            {
                var c = SystemPowerResolver.ConvertDeciKelvinToCelsius(value);
                if (c.HasValue) candidates.Add(c.Value);
            }
        }

        if (candidates.Count == 0 && _stdTempCounter != IntPtr.Zero)
        {
            foreach (var (_, value) in ReadCounterArray(_stdTempCounter))
            {
                var c = SystemPowerResolver.ConvertKelvinToCelsius(value);
                if (c.HasValue) candidates.Add(c.Value);
            }
        }

        return SystemPowerResolver.SelectCpuTemperatureCelsius(candidates);
    }

    private void SampleEnergyMeter(out double? systemWatts, out double? packageWatts, out double? gpuWatts)
    {
        systemWatts = null;
        packageWatts = null;
        gpuWatts = null;
        if (_energyMeterPowerCounter == IntPtr.Zero) return;

        double? apuW = null;
        double? socketW = null;
        double? raplPkgW = null;
        double? cpuOnlyW = null;

        foreach (var (name, rawMw) in ReadCounterArray(_energyMeterPowerCounter))
        {
            if (rawMw <= 10.0) continue;
            var watts = rawMw / 1000.0;

            if (string.Equals(name, "System Power", StringComparison.OrdinalIgnoreCase))
            {
                systemWatts = watts;
            }
            else if (string.Equals(name, "Apu Power", StringComparison.OrdinalIgnoreCase))
            {
                apuW = watts;
            }
            else if (string.Equals(name, "Socket Power", StringComparison.OrdinalIgnoreCase))
            {
                socketW = watts;
            }
            else if (name.Contains("RAPL", StringComparison.OrdinalIgnoreCase) &&
                     name.Contains("PKG", StringComparison.OrdinalIgnoreCase))
            {
                raplPkgW = (raplPkgW ?? 0.0) + watts;
            }
            else if (string.Equals(name, "CPU Power", StringComparison.OrdinalIgnoreCase))
            {
                cpuOnlyW = watts;
            }
            else if (string.Equals(name, "GPU Power", StringComparison.OrdinalIgnoreCase))
            {
                gpuWatts = watts;
            }
        }

        packageWatts = apuW ?? socketW ?? raplPkgW ?? cpuOnlyW;
    }

    private double? SamplePowerMeter()
    {
        if (_powerMeterCounter == IntPtr.Zero) return null;

        double? total = null;
        double sumInstances = 0;

        foreach (var (name, rawMw) in ReadCounterArray(_powerMeterCounter))
        {
            if (rawMw <= 10.0) continue;
            var watts = rawMw / 1000.0;
            if (string.Equals(name, "_Total", StringComparison.OrdinalIgnoreCase))
            {
                total = watts;
            }
            else
            {
                sumInstances += watts;
            }
        }

        if (total is > 0.5) return total;
        return sumInstances > 0.5 ? sumInstances : null;
    }

    private static (bool AcOnLine, bool Charging, bool Discharging, double? RateWatts) SampleBatteryState()
    {
        try
        {
            var size = (uint)Marshal.SizeOf<SYSTEM_BATTERY_STATE>();
            if (CallNtPowerInformation(SystemBatteryStateLevel, IntPtr.Zero, 0, out var state, size) == 0)
            {
                var hasBattery = state.BatteryPresent != 0;
                double? rateW = hasBattery && state.Rate != 0 && state.Rate != int.MinValue
                    ? state.Rate / 1000.0
                    : null;
                return (state.AcOnLine != 0, state.Charging != 0, state.Discharging != 0, rateW);
            }
        }
        catch { }

        return (true, false, false, null);
    }

    private static List<(string Name, double Value)> ReadCounterArray(IntPtr counter)
    {
        var results = new List<(string, double)>();
        uint bufSize = 0;
        uint itemCount = 0;
        var status = PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE, ref bufSize, ref itemCount, IntPtr.Zero);
        if (status != PDH_MORE_DATA || bufSize == 0) return results;

        var buf = Marshal.AllocHGlobal((int)bufSize);
        try
        {
            if (PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE, ref bufSize, ref itemCount, buf) != 0)
            {
                return results;
            }

            var itemSize = Marshal.SizeOf<PDH_FMT_COUNTERVALUE_ITEM>();
            for (var i = 0; i < itemCount; i++)
            {
                var item = Marshal.PtrToStructure<PDH_FMT_COUNTERVALUE_ITEM>(buf + (i * itemSize));
                if (item.FmtValue.CStatus == 0 && !double.IsNaN(item.FmtValue.DoubleValue) && !double.IsInfinity(item.FmtValue.DoubleValue))
                {
                    var name = Marshal.PtrToStringUni(item.szName) ?? string.Empty;
                    results.Add((name, item.FmtValue.DoubleValue));
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }

        return results;
    }

    public void Dispose()
    {
        if (_query != IntPtr.Zero)
        {
            try { PdhCloseQuery(_query); } catch { }
            _query = IntPtr.Zero;
            _highPrecTempCounter = IntPtr.Zero;
            _stdTempCounter = IntPtr.Zero;
            _energyMeterPowerCounter = IntPtr.Zero;
            _powerMeterCounter = IntPtr.Zero;
        }
    }
}
