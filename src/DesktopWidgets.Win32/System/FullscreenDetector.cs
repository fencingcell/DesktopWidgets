using System.Runtime.InteropServices;
using DesktopWidgets.Win32.Interop;

namespace DesktopWidgets.Win32.Shell;

public sealed class FullscreenDetector
{
    private static readonly HashSet<string> IgnoredShellClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "NotifyIconOverflowWindow",
        "Windows.UI.Core.CoreWindow",
        "XamlExplorerHostIslandWindow"
    };

    private readonly uint _currentPid = (uint)Environment.ProcessId;

    public bool IsFullscreenActive()
    {
        // Fast check for D3D exclusive fullscreen games and presentation mode.
        if (NativeMethods.SHQueryUserNotificationState(out var state) == 0)
        {
            if (state is NativeMethods.QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN
                or NativeMethods.QUERY_USER_NOTIFICATION_STATE.QUNS_BUSY
                or NativeMethods.QUERY_USER_NOTIFICATION_STATE.QUNS_PRESENTATION_MODE)
            {
                return true;
            }
        }

        // Fallback check for borderless-windowed fullscreen games/videos covering an entire monitor.
        var fg = NativeMethods.GetForegroundWindow();
        if (fg == IntPtr.Zero || NativeMethods.IsIconic(fg) || !NativeMethods.IsWindowVisible(fg))
        {
            return false;
        }

        NativeMethods.GetWindowThreadProcessId(fg, out var pid);
        if (pid == _currentPid)
        {
            return false;
        }

        var cls = NativeMethods.GetWindowClassName(fg);
        if (IgnoredShellClasses.Contains(cls))
        {
            return false;
        }

        if (!NativeMethods.GetWindowRect(fg, out var winRect))
        {
            return false;
        }

        var monitor = NativeMethods.MonitorFromWindow(fg, NativeMethods.MONITOR_DEFAULTTONEAREST);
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
