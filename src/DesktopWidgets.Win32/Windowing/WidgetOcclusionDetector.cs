using System.Runtime.InteropServices;
using DesktopWidgets.Core.Layout;
using DesktopWidgets.Core.Services;
using DesktopWidgets.Win32.Interop;

namespace DesktopWidgets.Win32.Windowing;

/// <summary>Enumerate in Z order. Unknown, irregular and translucent windows never hide a card.</summary>
public static class WidgetOcclusionDetector
{
    private delegate bool WindowCallback(IntPtr hwnd, IntPtr data);
    [DllImport("user32.dll")]
    private static extern bool EnumWindows(WindowCallback callback, IntPtr data);
    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out NativeMethods.RECT rect, int size);
    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
    private static extern int GetCloaked(IntPtr hwnd, int attr, out int value, int size);
    [DllImport("user32.dll")]
    private static extern int GetWindowRgnBox(IntPtr hwnd, out NativeMethods.RECT bounds);

    public static HashSet<IntPtr> FindCovered(IEnumerable<IntPtr> windows)
    {
        var pending = windows.Where(h => h != IntPtr.Zero).ToHashSet();
        var covered = new HashSet<IntPtr>();
        if (pending.Count == 0) return covered;

        var above = new List<PixelRect>();
        EnumWindows((hwnd, _) =>
        {
            if (pending.Remove(hwnd))
            {
                if (NativeMethods.GetWindowRect(hwnd, out var r) &&
                    BackdropRegionPlanner.IsCovered(new(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top), above))
                    covered.Add(hwnd);
                return pending.Count != 0;
            }

            if (TryOpaqueInterior(hwnd, out var interior)) above.Add(interior);
            return true;
        }, IntPtr.Zero);
        return covered;
    }

    private static bool TryOpaqueInterior(IntPtr hwnd, out PixelRect interior)
    {
        interior = default;
        if (!NativeMethods.IsWindowVisible(hwnd) || NativeMethods.IsIconic(hwnd)) return false;
        NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == Environment.ProcessId || pid == 0) return false;
        const int uncertain = 0x80000 | 0x200000 | NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_TOOLWINDOW;
        if ((NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64() & uncertain) != 0)
            return false;
        // Ignore desktop containers, taskbars, overlays and wallpaper hosts.
        var cls = NativeMethods.GetWindowClassName(hwnd);
        if (cls is "" or "WorkerW" or "Progman" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or
            "SHELLDLL_DefView" or "Windows.UI.Core.CoreWindow" or "XamlExplorerHostIslandWindow" ||
            cls.Contains("wallpaper", StringComparison.OrdinalIgnoreCase) ||
            cls.Contains("WPENGINE", StringComparison.OrdinalIgnoreCase)) return false;
        if (GetCloaked(hwnd, 14, out var cloaked, sizeof(int)) != 0 || cloaked != 0 ||
            DwmGetWindowAttribute(hwnd, 9, out var rect, Marshal.SizeOf<NativeMethods.RECT>()) != 0 ||
            GetWindowRgnBox(hwnd, out _) != 0) return false;

        // Inset past Win11 rounded corners. Extended frame bounds omit shadows.
        const int inset = 12;
        int w = rect.Right - rect.Left - 2 * inset, h = rect.Bottom - rect.Top - 2 * inset;
        if (w <= 0 || h <= 0) return false;
        interior = new PixelRect(rect.Left + inset, rect.Top + inset, w, h);
        return true;
    }
}
