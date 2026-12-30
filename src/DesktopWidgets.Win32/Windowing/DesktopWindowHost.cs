using System.Runtime.InteropServices;
using DesktopWidgets.Core.Config;
using DesktopWidgets.Core.Logging;
using DesktopWidgets.Win32.Interop;

namespace DesktopWidgets.Win32.Windowing;

public static class DesktopWindowHost
{
    public static void ApplyDesktopStyle(IntPtr hwnd, bool clickThrough, bool useDarkMode, GlassBackdropMode backdropMode = GlassBackdropMode.CrystalLiquid)
    {
        if (hwnd == IntPtr.Zero) return;

        var exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        exStyle |= NativeMethods.WS_EX_TOOLWINDOW;
        exStyle &= ~NativeMethods.WS_EX_APPWINDOW;

        if (clickThrough)
        {
            exStyle |= NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_NOACTIVATE;
        }
        else
        {
            exStyle &= ~(NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_NOACTIVATE);
        }

        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(exStyle));

        ApplyCornerAndThemeAttributes(hwnd, useDarkMode, backdropMode);
        SendToBottom(hwnd);
    }

    public static void ApplyCornerAndThemeAttributes(IntPtr hwnd, bool useDarkMode, GlassBackdropMode backdropMode)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            // CrystalLiquid uses pure DWM transparent sheet + WPF 18px super-rounded anti-aliased geometry,
            // so we disable OS 8px clipping (DWMWCP_DONOTROUND). Blur/Acrylic modes use Win11 native rounded mask.
            var cornerPref = backdropMode == GlassBackdropMode.CrystalLiquid
                ? NativeMethods.DWMWCP_DONOTROUND
                : NativeMethods.DWMWCP_ROUND;
            NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));

            var borderNone = NativeMethods.DWMWA_COLOR_NONE;
            NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_BORDER_COLOR, ref borderNone, sizeof(uint));

            var dark = useDarkMode ? 1 : 0;
            NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"DwmSetWindowAttribute skipped: {ex.Message}");
        }
    }

    public static void SetClickThrough(IntPtr hwnd, bool clickThrough)
    {
        if (hwnd == IntPtr.Zero) return;

        var exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        exStyle |= NativeMethods.WS_EX_TOOLWINDOW;
        exStyle &= ~NativeMethods.WS_EX_APPWINDOW;

        if (clickThrough)
        {
            exStyle |= NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_NOACTIVATE;
        }
        else
        {
            exStyle &= ~(NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_NOACTIVATE);
        }

        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(exStyle));
        NativeMethods.SetWindowPos(
            hwnd,
            NativeMethods.HWND_BOTTOM,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED);
    }

    public static void ApplyBackdrop(
        IntPtr hwnd,
        GlassBackdropMode backdropMode,
        byte tintAlpha,
        byte tintR,
        byte tintG,
        byte tintB,
        bool isDragging = false)
    {
        if (hwnd == IntPtr.Zero) return;

        try
        {
            var accent = new NativeMethods.AccentPolicy();
            if (backdropMode == GlassBackdropMode.CrystalLiquid)
            {
                // Pure crystal-clear glass over transparent DWM sheet — zero milky Windows Acrylic haze.
                accent.AccentState = NativeMethods.AccentState.ACCENT_DISABLED;
                accent.AccentFlags = 0;
                accent.GradientColor = 0;
            }
            else if (backdropMode == GlassBackdropMode.SoftBlur || isDragging)
            {
                // Crisp noise-free Aero/Liquid optical blur (also prevents drag stutter).
                accent.AccentState = NativeMethods.AccentState.ACCENT_ENABLE_BLURBEHIND;
                accent.AccentFlags = 2;
                accent.GradientColor = 0;
            }
            else
            {
                var effectiveAlpha = Math.Max((byte)1, tintAlpha);
                accent.AccentState = NativeMethods.AccentState.ACCENT_ENABLE_ACRYLICBLURBEHIND;
                accent.AccentFlags = 2;
                accent.GradientColor =
                    ((uint)effectiveAlpha << 24) |
                    ((uint)tintB << 16) |
                    ((uint)tintG << 8) |
                    tintR;
            }

            var size = Marshal.SizeOf<NativeMethods.AccentPolicy>();
            var ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(accent, ptr, false);
                var data = new NativeMethods.WindowCompositionAttributeData
                {
                    Attribute = NativeMethods.WindowCompositionAttribute.WCA_ACCENT_POLICY,
                    Data = ptr,
                    SizeOfData = size
                };
                NativeMethods.SetWindowCompositionAttribute(hwnd, ref data);
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"ApplyBackdrop failed: {ex.Message}");
        }
    }

    public static void SendToBottom(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;

        NativeMethods.SetWindowPos(
            hwnd,
            NativeMethods.HWND_BOTTOM,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
    }

    /// <summary>
    /// Atomically updates a window's pixel position and size in a single Win32 SetWindowPos call
    /// so horizontal expansions/collapses never emit split move+resize frames.
    /// </summary>
    public static void SetWindowBounds(IntPtr hwnd, int x, int y, int width, int height)
    {
        if (hwnd == IntPtr.Zero || width <= 0 || height <= 0) return;

        NativeMethods.SetWindowPos(
            hwnd,
            NativeMethods.HWND_BOTTOM,
            x, y, width, height,
            NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOZORDER);
    }

    public static void RestoreAndPinBottom(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;

        if (NativeMethods.IsIconic(hwnd) || !NativeMethods.IsWindowVisible(hwnd))
        {
            NativeMethods.ShowWindow(hwnd, NativeMethods.SW_SHOWNOACTIVATE);
        }

        NativeMethods.SetWindowPos(
            hwnd,
            NativeMethods.HWND_BOTTOM,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
    }

    /// <summary>
    /// Handles WM_WINDOWPOSCHANGING to ensure widgets can never rise above normal app windows.
    /// </summary>
    public static void HandleWmWindowPosChanging(IntPtr lParam)
    {
        if (lParam == IntPtr.Zero) return;

        var pos = Marshal.PtrToStructure<NativeMethods.WINDOWPOS>(lParam);
        if ((pos.flags & NativeMethods.SWP_NOZORDER) == 0)
        {
            pos.hwndInsertAfter = NativeMethods.HWND_BOTTOM;
            Marshal.StructureToPtr(pos, lParam, false);
        }
    }

    public static void ApplyOverlayStyle(
        IntPtr hwnd,
        bool noActivate,
        bool useDarkMode,
        GlassBackdropMode backdropMode)
    {
        if (hwnd == IntPtr.Zero) return;

        var exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        exStyle |= NativeMethods.WS_EX_TOOLWINDOW;
        exStyle &= ~NativeMethods.WS_EX_APPWINDOW;
        exStyle &= ~NativeMethods.WS_EX_TRANSPARENT;

        if (noActivate)
        {
            exStyle |= NativeMethods.WS_EX_NOACTIVATE;
        }
        else
        {
            exStyle &= ~NativeMethods.WS_EX_NOACTIVATE;
        }

        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(exStyle));
        ApplyCornerAndThemeAttributes(hwnd, useDarkMode, backdropMode);

        NativeMethods.SetWindowPos(
            hwnd,
            NativeMethods.HWND_TOPMOST,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED);
    }

    public static void SetOverlayNoActivate(IntPtr hwnd, bool noActivate)
    {
        if (hwnd == IntPtr.Zero) return;

        var exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        exStyle |= NativeMethods.WS_EX_TOOLWINDOW;
        exStyle &= ~NativeMethods.WS_EX_APPWINDOW;

        if (noActivate)
        {
            exStyle |= NativeMethods.WS_EX_NOACTIVATE;
        }
        else
        {
            exStyle &= ~NativeMethods.WS_EX_NOACTIVATE;
        }

        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(exStyle));
        NativeMethods.SetWindowPos(
            hwnd,
            NativeMethods.HWND_TOPMOST,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED);
    }

    public static void MoveOverlayTopmost(IntPtr hwnd, int xPx, int yPx, bool noActivate)
    {
        if (hwnd == IntPtr.Zero) return;

        var flags = NativeMethods.SWP_NOSIZE | (noActivate ? NativeMethods.SWP_NOACTIVATE : 0u);
        NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST, xPx, yPx, 0, 0, flags);
    }

    public static void ActivateOverlay(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;

        var fg = NativeMethods.GetForegroundWindow();
        var fgThread = fg != IntPtr.Zero ? NativeMethods.GetWindowThreadProcessId(fg, out _) : 0u;
        var curThread = NativeMethods.GetCurrentThreadId();
        var attached = false;

        try
        {
            if (fgThread != 0 && fgThread != curThread)
            {
                attached = NativeMethods.AttachThreadInput(curThread, fgThread, true);
            }

            NativeMethods.BringWindowToTop(hwnd);
            NativeMethods.SetForegroundWindow(hwnd);
            NativeMethods.SetActiveWindow(hwnd);
        }
        finally
        {
            if (attached)
            {
                NativeMethods.AttachThreadInput(curThread, fgThread, false);
            }
        }
    }

    public static IntPtr GetForegroundWindowHandle() => NativeMethods.GetForegroundWindow();
}
