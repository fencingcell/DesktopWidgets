using System.Runtime.InteropServices;
using DesktopWidgets.Core.Logging;

namespace DesktopWidgets.Win32.Providers;

/// <summary>
/// Vendor-agnostic GPU utilization and dedicated VRAM monitor using Windows PDH English counters
/// (works on Chinese/localized Windows without admin rights).
/// </summary>
internal sealed class PdhGpuMonitor : IDisposable
{
    private const uint PDH_FMT_DOUBLE = 0x00000200;
    private const uint PDH_MORE_DATA = 0x800007D2;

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

    private IntPtr _query;
    private IntPtr _engineCounter;
    private IntPtr _memCounter;
    private bool _hasCollectedOnce;

    public bool IsAvailable => _query != IntPtr.Zero && _engineCounter != IntPtr.Zero;

    public PdhGpuMonitor()
    {
        try
        {
            if (PdhOpenQuery(IntPtr.Zero, IntPtr.Zero, out _query) != 0)
            {
                return;
            }

            if (PdhAddEnglishCounterW(_query, @"\GPU Engine(*engtype_3D)\Utilization Percentage", IntPtr.Zero, out _engineCounter) != 0)
            {
                _engineCounter = IntPtr.Zero;
            }

            if (PdhAddEnglishCounterW(_query, @"\GPU Adapter Memory(*)\Dedicated Usage", IntPtr.Zero, out _memCounter) != 0)
            {
                _memCounter = IntPtr.Zero;
            }

            if (_engineCounter != IntPtr.Zero || _memCounter != IntPtr.Zero)
            {
                PdhCollectQueryData(_query);
                _hasCollectedOnce = true;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"PdhGpuMonitor init skipped: {ex.Message}");
            Dispose();
        }
    }

    public GpuReading? Sample()
    {
        if (!IsAvailable) return null;

        try
        {
            if (PdhCollectQueryData(_query) != 0)
            {
                return null;
            }

            if (!_hasCollectedOnce)
            {
                _hasCollectedOnce = true;
                return null;
            }

            var util = SumCounterArray(_engineCounter);
            double? utilPct = util.HasValue ? Math.Clamp(Math.Round(util.Value, 1), 0.0, 100.0) : null;

            double? memUsedGb = null;
            var memBytes = MaxCounterArray(_memCounter);
            if (memBytes.HasValue && memBytes.Value > 0)
            {
                memUsedGb = Math.Round(memBytes.Value / (1024.0 * 1024.0 * 1024.0), 2);
            }

            return new GpuReading(utilPct, null, memUsedGb, null, "GPU");
        }
        catch
        {
            return null;
        }
    }

    private static double? SumCounterArray(IntPtr counter)
    {
        if (counter == IntPtr.Zero) return null;

        uint bufSize = 0;
        uint itemCount = 0;
        var status = PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE, ref bufSize, ref itemCount, IntPtr.Zero);
        if (status != PDH_MORE_DATA || bufSize == 0) return null;

        var buf = Marshal.AllocHGlobal((int)bufSize);
        try
        {
            if (PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE, ref bufSize, ref itemCount, buf) != 0)
            {
                return null;
            }

            double sum = 0;
            var itemSize = Marshal.SizeOf<PDH_FMT_COUNTERVALUE_ITEM>();
            for (var i = 0; i < itemCount; i++)
            {
                var item = Marshal.PtrToStructure<PDH_FMT_COUNTERVALUE_ITEM>(buf + (i * itemSize));
                if (item.FmtValue.CStatus == 0 && !double.IsNaN(item.FmtValue.DoubleValue))
                {
                    sum += item.FmtValue.DoubleValue;
                }
            }
            return sum;
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private static double? MaxCounterArray(IntPtr counter)
    {
        if (counter == IntPtr.Zero) return null;

        uint bufSize = 0;
        uint itemCount = 0;
        var status = PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE, ref bufSize, ref itemCount, IntPtr.Zero);
        if (status != PDH_MORE_DATA || bufSize == 0) return null;

        var buf = Marshal.AllocHGlobal((int)bufSize);
        try
        {
            if (PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE, ref bufSize, ref itemCount, buf) != 0)
            {
                return null;
            }

            double max = 0;
            var itemSize = Marshal.SizeOf<PDH_FMT_COUNTERVALUE_ITEM>();
            for (var i = 0; i < itemCount; i++)
            {
                var item = Marshal.PtrToStructure<PDH_FMT_COUNTERVALUE_ITEM>(buf + (i * itemSize));
                if (item.FmtValue.CStatus == 0 && item.FmtValue.DoubleValue > max)
                {
                    max = item.FmtValue.DoubleValue;
                }
            }
            return max;
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    public void Dispose()
    {
        if (_query != IntPtr.Zero)
        {
            try { PdhCloseQuery(_query); } catch { }
            _query = IntPtr.Zero;
            _engineCounter = IntPtr.Zero;
            _memCounter = IntPtr.Zero;
        }
    }
}
