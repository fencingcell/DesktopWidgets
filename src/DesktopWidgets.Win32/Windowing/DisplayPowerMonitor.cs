using System.Runtime.InteropServices;

namespace DesktopWidgets.Win32.Windowing;

public static class DisplayPowerMonitor
{
    private static readonly Guid SessionDisplayStatus = new("2B84C20E-AD23-4ddf-93DB-05FFBD7EFCA5");

    [DllImport("user32.dll")]
    private static extern IntPtr RegisterPowerSettingNotification(IntPtr hwnd, in Guid setting, uint flags);

    [DllImport("user32.dll", EntryPoint = "UnregisterPowerSettingNotification")]
    public static extern bool Unregister(IntPtr registration);

    public static IntPtr Register(IntPtr hwnd) => RegisterPowerSettingNotification(hwnd, in SessionDisplayStatus, 0);

    public static bool? GetDisplayOff(int message, IntPtr wParam, IntPtr lParam)
    {
        // WM_POWERBROADCAST / PBT_POWERSETTINGCHANGE with a DWORD payload.
        if (message != 0x218 || wParam != 0x8013 || lParam == IntPtr.Zero ||
            Marshal.PtrToStructure<Guid>(lParam) != SessionDisplayStatus || Marshal.ReadInt32(lParam, 16) < 4)
            return null;
        return Marshal.ReadInt32(lParam, 20) == 0;
    }
}
