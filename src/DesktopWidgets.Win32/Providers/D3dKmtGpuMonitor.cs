using System.Runtime.InteropServices;
using DesktopWidgets.Core.Logging;
using DesktopWidgets.Core.Services;

namespace DesktopWidgets.Win32.Providers;

internal readonly record struct D3dKmtGpuInfo(string Name, double? TemperatureCelsius);

/// <summary>
/// Vendor-agnostic Windows WDDM GPU temperature and adapter name reader using gdi32 D3DKMTQueryAdapterInfo
/// (the same zero-admin kernel API used by Windows 11 Task Manager). Works on AMD Radeon iGPU/dGPU,
/// Intel Arc/UHD/Iris, and NVIDIA GPUs even when an Optimus dGPU is powered off in Eco mode.
/// </summary>
internal sealed class D3dKmtGpuMonitor
{
    private const uint KMTQAITYPE_ADAPTERREGISTRYINFO = 8;
    private const uint KMTQAITYPE_ADAPTERPERFDATA = 62;

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3DKMT_ADAPTERINFO
    {
        public uint hAdapter;
        public LUID AdapterLuid;
        public uint NumOfSources;
        public int bPresentMoveRegionsPreferred;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3DKMT_ENUMADAPTERS2
    {
        public uint NumAdapters;
        public IntPtr pAdapters;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3DKMT_CLOSEADAPTER
    {
        public uint hAdapter;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3DKMT_QUERYADAPTERINFO
    {
        public uint hAdapter;
        public uint Type;
        public IntPtr pPrivateDriverData;
        public uint PrivateDriverDataSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3DKMT_ADAPTER_PERFDATA
    {
        public uint PhysicalAdapterIndex;
        public ulong MemoryFrequency;
        public ulong MaxMemoryFrequency;
        public ulong MaxMemoryFrequencyOC;
        public ulong MemoryBandwidth;
        public ulong PCIEBandwidth;
        public uint FanRPM;
        public uint Power;
        public uint Temperature; // tenths of a degree Celsius
        public byte PowerStateOverride;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct D3DKMT_ADAPTERREGISTRYINFO
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string AdapterString;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string BiosString;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string DacType;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string ChipType;
    }

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTEnumAdapters2(ref D3DKMT_ENUMADAPTERS2 pData);

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTQueryAdapterInfo(ref D3DKMT_QUERYADAPTERINFO pData);

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTCloseAdapter(ref D3DKMT_CLOSEADAPTER pData);

    private bool _loggedOnce;

    public D3dKmtGpuInfo? Sample()
    {
        try
        {
            var enumInfo = new D3DKMT_ENUMADAPTERS2();
            if (D3DKMTEnumAdapters2(ref enumInfo) != 0 || enumInfo.NumAdapters == 0)
            {
                return null;
            }

            var capacity = Math.Min(enumInfo.NumAdapters, 64u);
            var infoSize = Marshal.SizeOf<D3DKMT_ADAPTERINFO>();
            var adaptersBuf = Marshal.AllocHGlobal(infoSize * (int)capacity);

            try
            {
                enumInfo.NumAdapters = capacity;
                enumInfo.pAdapters = adaptersBuf;
                if (D3DKMTEnumAdapters2(ref enumInfo) != 0 || enumInfo.NumAdapters == 0)
                {
                    return null;
                }

                D3dKmtGpuInfo? bestNamedWithTemp = null;
                D3dKmtGpuInfo? bestTempOnly = null;
                D3dKmtGpuInfo? bestNamedOnly = null;

                var count = (int)Math.Min(enumInfo.NumAdapters, capacity);
                for (var i = 0; i < count; i++)
                {
                    var info = Marshal.PtrToStructure<D3DKMT_ADAPTERINFO>(adaptersBuf + (i * infoSize));
                    try
                    {
                        var rawName = QueryAdapterName(info.hAdapter);
                        if (IsVirtualOrBasicAdapter(rawName))
                        {
                            continue;
                        }

                        var tempC = QueryAdapterTemperatureCelsius(info.hAdapter);
                        var hasName = !string.IsNullOrWhiteSpace(rawName);
                        var cleanName = hasName ? SystemPowerResolver.CleanGpuName(rawName) : "GPU";

                        if (hasName && tempC.HasValue)
                        {
                            bestNamedWithTemp ??= new D3dKmtGpuInfo(cleanName, tempC);
                        }
                        else if (tempC.HasValue)
                        {
                            bestTempOnly ??= new D3dKmtGpuInfo("GPU", tempC);
                        }
                        else if (hasName)
                        {
                            bestNamedOnly ??= new D3dKmtGpuInfo(cleanName, null);
                        }
                    }
                    finally
                    {
                        var close = new D3DKMT_CLOSEADAPTER { hAdapter = info.hAdapter };
                        D3DKMTCloseAdapter(ref close);
                    }
                }

                var selected = bestNamedWithTemp
                               ?? (bestNamedOnly is not null && bestTempOnly is not null
                                   ? new D3dKmtGpuInfo(bestNamedOnly.Value.Name, bestTempOnly.Value.TemperatureCelsius)
                                   : bestTempOnly ?? bestNamedOnly);

                if (selected.HasValue && !_loggedOnce)
                {
                    _loggedOnce = true;
                    AppLogger.Info($"D3DKMT GPU telemetry active for '{selected.Value.Name}' (temp={selected.Value.TemperatureCelsius?.ToString("0.0") ?? "n/a"}C).");
                }

                return selected;
            }
            finally
            {
                Marshal.FreeHGlobal(adaptersBuf);
            }
        }
        catch
        {
            return null;
        }
    }

    private static string? QueryAdapterName(uint hAdapter)
    {
        var regSize = Marshal.SizeOf<D3DKMT_ADAPTERREGISTRYINFO>();
        var buf = Marshal.AllocHGlobal(regSize);
        try
        {
            var query = new D3DKMT_QUERYADAPTERINFO
            {
                hAdapter = hAdapter,
                Type = KMTQAITYPE_ADAPTERREGISTRYINFO,
                pPrivateDriverData = buf,
                PrivateDriverDataSize = (uint)regSize
            };

            if (D3DKMTQueryAdapterInfo(ref query) != 0)
            {
                return null;
            }

            var reg = Marshal.PtrToStructure<D3DKMT_ADAPTERREGISTRYINFO>(buf);
            return string.IsNullOrWhiteSpace(reg.AdapterString) ? null : reg.AdapterString.Trim();
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private static double? QueryAdapterTemperatureCelsius(uint hAdapter)
    {
        var perfSize = Marshal.SizeOf<D3DKMT_ADAPTER_PERFDATA>();
        var buf = Marshal.AllocHGlobal(perfSize);
        try
        {
            Marshal.StructureToPtr(new D3DKMT_ADAPTER_PERFDATA { PhysicalAdapterIndex = 0 }, buf, false);
            var query = new D3DKMT_QUERYADAPTERINFO
            {
                hAdapter = hAdapter,
                Type = KMTQAITYPE_ADAPTERPERFDATA,
                pPrivateDriverData = buf,
                PrivateDriverDataSize = (uint)perfSize
            };

            if (D3DKMTQueryAdapterInfo(ref query) != 0)
            {
                return null;
            }

            var perf = Marshal.PtrToStructure<D3DKMT_ADAPTER_PERFDATA>(buf);
            // WDDM reports Temperature in tenths of a degree Celsius (e.g. 370 = 37.0°C).
            if (perf.Temperature is > 100 and < 1500)
            {
                return Math.Round(perf.Temperature / 10.0, 1);
            }

            return null;
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private static bool IsVirtualOrBasicAdapter(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        return name.Contains("Microsoft Basic", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("Virtual", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("GameViewer", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("Parsec", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("Indirect", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("Luminon", StringComparison.OrdinalIgnoreCase);
    }
}
