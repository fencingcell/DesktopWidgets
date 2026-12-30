using System.Runtime.InteropServices;
using DesktopWidgets.Core.Search;

namespace DesktopWidgets.Win32.Search;

public sealed record IconPixelData(int Width, int Height, int Stride, byte[] BgraPixels);

/// <summary>
/// Extracts 32x32 BGRA32 app icons on demand via IShellItemImageFactory
/// (works seamlessly for .lnk, .exe, and shell:AppsFolder UWP tiles) with deterministic GDI/COM cleanup.
/// </summary>
public static class ShellIconExtractor
{
    private const int SiigbfBiggerSizeOk = 0x00;
    private const int SiigbfIconOnly = 0x04;
    private const uint BiRgb = 0;
    private const uint DibRgbColors = 0;

    public static IconPixelData? TryExtractIcon(AppIndexEntry entry, int sizePx = 32)
    {
        var parsingName = !string.IsNullOrWhiteSpace(entry.IconSourcePath)
            ? entry.IconSourcePath
            : entry.LaunchKind == AppLaunchKind.UwpAppUserModelId
                ? $"shell:AppsFolder\\{entry.LaunchTarget}"
                : entry.LaunchTarget;

        if (string.IsNullOrWhiteSpace(parsingName)) return null;

        var clampedSize = Math.Clamp(sizePx, 16, 64);
        IShellItemImageFactory? factory = null;
        IntPtr hBitmap = IntPtr.Zero;
        try
        {
            var iid = typeof(IShellItemImageFactory).GUID;
            if (SHCreateItemFromParsingName(parsingName, IntPtr.Zero, ref iid, out var obj) != 0 ||
                obj is not IShellItemImageFactory imgFactory)
            {
                return null;
            }
            factory = imgFactory;

            var size = new SIZE { cx = clampedSize, cy = clampedSize };
            var hr = factory.GetImage(size, SiigbfBiggerSizeOk | SiigbfIconOnly, out hBitmap);
            if (hr != 0 || hBitmap == IntPtr.Zero)
            {
                // UWP tiles may only return thumbnail-style assets without SIIGBF_ICONONLY.
                hr = factory.GetImage(size, SiigbfBiggerSizeOk, out hBitmap);
                if (hr != 0 || hBitmap == IntPtr.Zero) return null;
            }

            return ExtractBgraFromHBitmap(hBitmap);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
            if (factory is not null) Marshal.ReleaseComObject(factory);
        }
    }

    private static IconPixelData? ExtractBgraFromHBitmap(IntPtr hBitmap)
    {
        if (GetObject(hBitmap, Marshal.SizeOf<BITMAP>(), out var bmp) == 0 ||
            bmp.bmWidth <= 0 || bmp.bmHeight <= 0)
        {
            return null;
        }

        var w = bmp.bmWidth;
        var h = bmp.bmHeight;
        var stride = w * 4;
        var pixels = new byte[stride * h];

        var bmi = new BITMAPINFO
        {
            bmiHeader = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = w,
                biHeight = -h, // top-down DIB
                biPlanes = 1,
                biBitCount = 32,
                biCompression = BiRgb
            }
        };

        var hdc = GetDC(IntPtr.Zero);
        if (hdc == IntPtr.Zero) return null;
        try
        {
            var copied = GetDIBits(hdc, hBitmap, 0, (uint)h, pixels, ref bmi, DibRgbColors);
            if (copied == 0) return null;
            return new IconPixelData(w, h, stride, pixels);
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, hdc);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE
    {
        public int cx;
        public int cy;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAP
    {
        public int bmType;
        public int bmWidth;
        public int bmHeight;
        public int bmWidthBytes;
        public ushort bmPlanes;
        public ushort bmBitsPixel;
        public IntPtr bmBits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }

    [ComImport]
    [Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(SIZE size, int flags, out IntPtr phbm);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(
        string pszPath,
        IntPtr pbc,
        ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out object ppv);

    [DllImport("gdi32.dll")]
    private static extern int GetObject(IntPtr hObject, int cbBuffer, out BITMAP lpvObject);

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(
        IntPtr hdc,
        IntPtr hbmp,
        uint uStartScan,
        uint cScanLines,
        [Out] byte[] lpvBits,
        ref BITMAPINFO lpbmi,
        uint uUsage);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
}
