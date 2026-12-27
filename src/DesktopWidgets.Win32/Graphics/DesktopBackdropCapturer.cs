using System.Runtime.InteropServices;
using System.Text;
using DesktopWidgets.Core.Logging;

namespace DesktopWidgets.Win32.Graphics;

public sealed class DesktopBackdropFrame
{
    public byte[] BgraPixels { get; }
    public int Width { get; }
    public int Height { get; }
    public int Stride { get; }
    public int OriginX { get; }
    public int OriginY { get; }
    public bool IsLiveWallpaper { get; }

    public DesktopBackdropFrame(byte[] bgraPixels, int width, int height, int stride, int originX, int originY, bool isLiveWallpaper)
    {
        BgraPixels = bgraPixels;
        Width = width;
        Height = height;
        Stride = stride;
        OriginX = originX;
        OriginY = originY;
        IsLiveWallpaper = isLiveWallpaper;
    }
}

/// <summary>
/// Captures the live desktop wallpaper layer directly beneath desktop icons (Wallpaper Engine / Progman / WorkerW)
/// via PrintWindow(PW_RENDERFULLCONTENT), so DesktopWidgets' own windows are NEVER included (zero recursive feedback).
/// </summary>
public sealed class DesktopBackdropCapturer : IDisposable
{
    private const uint PW_RENDERFULLCONTENT = 0x00000002;
    private const uint BI_RGB = 0;
    private const uint DIB_RGB_COLORS = 0;
    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;
    private const uint SPI_GETDESKWALLPAPER = 0x0073;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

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

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowW(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SystemParametersInfoW(uint uiAction, uint uiParam, StringBuilder pvParam, uint fWinIni);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr ho);

    private IntPtr _memDc;
    private IntPtr _dibBitmap;
    private IntPtr _oldObj;
    private IntPtr _dibBits;
    private int _dibW;
    private int _dibH;
    private byte[]? _reusableBuffer;
    private IntPtr _cachedTargetHwnd;
    private DateTimeOffset _lastTargetLookupUtc;
    private bool _loggedTarget;

    public static string? GetStaticWallpaperFilePath()
    {
        try
        {
            var sb = new StringBuilder(520);
            if (SystemParametersInfoW(SPI_GETDESKWALLPAPER, (uint)sb.Capacity, sb, 0))
            {
                var path = sb.ToString().TrimEnd('\0').Trim();
                if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                {
                    return path;
                }
            }

            var transcoded = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Microsoft", "Windows", "Themes", "TranscodedWallpaper");
            return File.Exists(transcoded) ? transcoded : null;
        }
        catch
        {
            return null;
        }
    }

    public DesktopBackdropFrame? CaptureLiveWallpaper()
    {
        var now = DateTimeOffset.UtcNow;
        if (_cachedTargetHwnd == IntPtr.Zero || (now - _lastTargetLookupUtc).TotalSeconds > 10)
        {
            _cachedTargetHwnd = FindWallpaperWindow();
            _lastTargetLookupUtc = now;
        }

        if (_cachedTargetHwnd == IntPtr.Zero)
        {
            return null;
        }

        if (!GetWindowRect(_cachedTargetHwnd, out var rect))
        {
            _cachedTargetHwnd = IntPtr.Zero;
            return null;
        }

        var w = rect.Right - rect.Left;
        var h = rect.Bottom - rect.Top;
        if (w < 320 || h < 200 || w > 12000 || h > 8000)
        {
            return null;
        }

        EnsureDib(w, h);
        if (_memDc == IntPtr.Zero || _dibBits == IntPtr.Zero)
        {
            return null;
        }

        // PW_RENDERFULLCONTENT (2) captures DirectX/Web/DComp Wallpaper Engine frames cleanly.
        var ok = PrintWindow(_cachedTargetHwnd, _memDc, PW_RENDERFULLCONTENT);
        if (!ok)
        {
            ok = PrintWindow(_cachedTargetHwnd, _memDc, 0);
        }

        if (!ok)
        {
            return null;
        }

        var byteCount = w * h * 4;
        if (_reusableBuffer is null || _reusableBuffer.Length != byteCount)
        {
            _reusableBuffer = new byte[byteCount];
        }

        Marshal.Copy(_dibBits, _reusableBuffer, 0, byteCount);

        // Quick 24-point probe to confirm captured frame is not solid black.
        if (IsMostlyBlack(_reusableBuffer, w, h))
        {
            return null;
        }

        if (!_loggedTarget)
        {
            _loggedTarget = true;
            var cls = GetClassName(_cachedTargetHwnd);
            AppLogger.Info($"DesktopBackdropCapturer locked onto live wallpaper HWND=0x{_cachedTargetHwnd.ToInt64():X} ({cls}, {w}x{h} at {rect.Left},{rect.Top}).");
        }

        return new DesktopBackdropFrame(_reusableBuffer, w, h, w * 4, rect.Left, rect.Top, isLiveWallpaper: true);
    }

    public static (int X, int Y, int Width, int Height) GetVirtualScreenBounds() =>
    (
        GetSystemMetrics(SM_XVIRTUALSCREEN),
        GetSystemMetrics(SM_YVIRTUALSCREEN),
        Math.Max(1, GetSystemMetrics(SM_CXVIRTUALSCREEN)),
        Math.Max(1, GetSystemMetrics(SM_CYVIRTUALSCREEN))
    );

    private static IntPtr FindWallpaperWindow()
    {
        IntPtr bestWallpaperEngine = IntPtr.Zero;
        IntPtr bestWorkerW = IntPtr.Zero;
        var progman = FindWindowW("Progman", null);

        // 1) Inspect Progman children (Win11 24H2/25H2 Raised Desktop puts Wallpaper Engine & WorkerW inside Progman).
        if (progman != IntPtr.Zero)
        {
            EnumChildWindows(progman, (child, _) =>
            {
                if (!IsWindowVisible(child)) return true;
                var cls = GetClassName(child);
                if (IsWallpaperEngineClass(cls) && HasDesktopSize(child))
                {
                    bestWallpaperEngine = child;
                    return false;
                }
                if (string.Equals(cls, "WorkerW", StringComparison.OrdinalIgnoreCase) && HasDesktopSize(child))
                {
                    bestWorkerW = child;
                    // Check grandchildren inside child WorkerW (Wallpaper Engine window).
                    EnumChildWindows(child, (grand, _) =>
                    {
                        if (IsWindowVisible(grand) && HasDesktopSize(grand))
                        {
                            var gCls = GetClassName(grand);
                            if (IsWallpaperEngineClass(gCls))
                            {
                                bestWallpaperEngine = grand;
                                return false;
                            }
                        }
                        return true;
                    }, IntPtr.Zero);
                }
                return true;
            }, IntPtr.Zero);
        }

        if (bestWallpaperEngine != IntPtr.Zero) return bestWallpaperEngine;

        // 2) Inspect top-level WorkerW windows (classic Win10 / Win11 pre-24H2 Wallpaper Engine host).
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            var cls = GetClassName(hwnd);
            if (!string.Equals(cls, "WorkerW", StringComparison.OrdinalIgnoreCase)) return true;

            var hasShellView = false;
            EnumChildWindows(hwnd, (child, _) =>
            {
                var c = GetClassName(child);
                if (string.Equals(c, "SHELLDLL_DefView", StringComparison.OrdinalIgnoreCase))
                {
                    hasShellView = true;
                }
                else if (IsWindowVisible(child) && HasDesktopSize(child) && IsWallpaperEngineClass(c))
                {
                    bestWallpaperEngine = child;
                }
                return true;
            }, IntPtr.Zero);

            if (!hasShellView && HasDesktopSize(hwnd) && bestWorkerW == IntPtr.Zero)
            {
                bestWorkerW = hwnd;
            }
            return bestWallpaperEngine == IntPtr.Zero;
        }, IntPtr.Zero);

        if (bestWallpaperEngine != IntPtr.Zero) return bestWallpaperEngine;
        if (bestWorkerW != IntPtr.Zero) return bestWorkerW;
        return progman;
    }

    private static bool IsWallpaperEngineClass(string cls)
        => cls.Contains("Direct3D", StringComparison.OrdinalIgnoreCase) ||
           cls.Contains("Chrome_WidgetWin", StringComparison.OrdinalIgnoreCase) ||
           cls.Contains("SDL_app", StringComparison.OrdinalIgnoreCase) ||
           cls.Contains("UnityWndClass", StringComparison.OrdinalIgnoreCase) ||
           cls.Contains("WPENGINE", StringComparison.OrdinalIgnoreCase) ||
           cls.Contains("Wallpaper", StringComparison.OrdinalIgnoreCase);

    private static bool HasDesktopSize(IntPtr hwnd)
    {
        if (!GetWindowRect(hwnd, out var r)) return false;
        return (r.Right - r.Left) >= 640 && (r.Bottom - r.Top) >= 400;
    }

    private static string GetClassName(IntPtr hwnd)
    {
        var sb = new StringBuilder(128);
        GetClassNameW(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private static bool IsMostlyBlack(byte[] bgra, int w, int h)
    {
        var stride = w * 4;
        var nonBlack = 0;
        var stepX = Math.Max(1, w / 6);
        var stepY = Math.Max(1, h / 4);
        for (var y = stepY / 2; y < h; y += stepY)
        {
            for (var x = stepX / 2; x < w; x += stepX)
            {
                var idx = y * stride + x * 4;
                if (idx + 2 < bgra.Length && (bgra[idx] > 4 || bgra[idx + 1] > 4 || bgra[idx + 2] > 4))
                {
                    nonBlack++;
                    if (nonBlack >= 2) return false;
                }
            }
        }
        return true;
    }

    private void EnsureDib(int width, int height)
    {
        if (_dibW == width && _dibH == height && _memDc != IntPtr.Zero && _dibBitmap != IntPtr.Zero)
        {
            return;
        }

        ReleaseDib();

        _memDc = CreateCompatibleDC(IntPtr.Zero);
        if (_memDc == IntPtr.Zero) return;

        var bmi = new BITMAPINFO
        {
            bmiHeader = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = width,
                biHeight = -height, // Top-down DIB
                biPlanes = 1,
                biBitCount = 32,
                biCompression = BI_RGB
            }
        };

        _dibBitmap = CreateDIBSection(_memDc, ref bmi, DIB_RGB_COLORS, out _dibBits, IntPtr.Zero, 0);
        if (_dibBitmap == IntPtr.Zero)
        {
            ReleaseDib();
            return;
        }

        _oldObj = SelectObject(_memDc, _dibBitmap);
        _dibW = width;
        _dibH = height;
    }

    private void ReleaseDib()
    {
        if (_memDc != IntPtr.Zero && _oldObj != IntPtr.Zero)
        {
            SelectObject(_memDc, _oldObj);
            _oldObj = IntPtr.Zero;
        }
        if (_dibBitmap != IntPtr.Zero)
        {
            DeleteObject(_dibBitmap);
            _dibBitmap = IntPtr.Zero;
        }
        if (_memDc != IntPtr.Zero)
        {
            DeleteDC(_memDc);
            _memDc = IntPtr.Zero;
        }
        _dibBits = IntPtr.Zero;
        _dibW = 0;
        _dibH = 0;
    }

    public void Dispose() => ReleaseDib();
}
