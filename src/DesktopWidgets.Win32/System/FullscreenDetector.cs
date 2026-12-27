using System.Diagnostics;
using System.Runtime.InteropServices;
using DesktopWidgets.Core.Services;
using DesktopWidgets.Win32.Interop;

namespace DesktopWidgets.Win32.Shell;

public sealed class FullscreenDetector
{
    private readonly uint _currentPid = (uint)Environment.ProcessId;
    private uint _cachedPid;
    private string? _cachedProcessName;

    public bool IsFullscreenActive()
    {
        var fg = NativeMethods.GetForegroundWindow();
        if (fg == IntPtr.Zero || NativeMethods.IsIconic(fg) || !NativeMethods.IsWindowVisible(fg))
        {
            return false;
        }

        NativeMethods.GetWindowThreadProcessId(fg, out var pid);
        var isOwn = pid == _currentPid;
        var cls = NativeMethods.GetWindowClassName(fg);
        var procName = isOwn ? "DesktopWidgets" : ResolveProcessName(pid);

        var qunsState = -1;
        if (NativeMethods.SHQueryUserNotificationState(out var state) == 0)
        {
            qunsState = (int)state;
        }

        var coversFullMonitor = DoesWindowCoverFullMonitor(fg);

        return FullscreenRules.ShouldTreatAsFullscreen(
            hasForegroundWindow: true,
            isOwnProcess: isOwn,
            foregroundClassName: cls,
            foregroundProcessName: procName,
            qunsState: qunsState,
            foregroundCoversFullMonitor: coversFullMonitor);
    }

    private string? ResolveProcessName(uint pid)
    {
        if (pid == 0) return null;
        if (pid == _cachedPid) return _cachedProcessName;

        try
        {
            using var proc = Process.GetProcessById((int)pid);
            _cachedPid = pid;
            _cachedProcessName = proc.ProcessName;
            return _cachedProcessName;
        }
        catch
        {
            return null;
        }
    }

    private static bool DoesWindowCoverFullMonitor(IntPtr hwnd)
    {
        if (!NativeMethods.GetWindowRect(hwnd, out var winRect))
        {
            return false;
        }

        var monitor = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
        if (monitor == IntPtr.Zero)
        {
            return false;
        }

        var monInfo = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        if (!NativeMethods.GetMonitorInfo(monitor, ref monInfo))
        {
            return false;
        }

        var mr = monInfo.rcMonitor;
        return winRect.Left <= mr.Left + 2 &&
               winRect.Top <= mr.Top + 2 &&
               winRect.Right >= mr.Right - 2 &&
               winRect.Bottom >= mr.Bottom - 2;
    }
}
