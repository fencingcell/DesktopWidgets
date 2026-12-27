namespace DesktopWidgets.Core.Services;

public static class FullscreenRules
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

    private static readonly HashSet<string> IgnoredProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer",
        "wallpaper32",
        "wallpaper64",
        "webwallpaper32",
        "DesktopWidgets"
    };

    /// <summary>
    /// Pure rule deciding whether the desktop widgets should enter fullscreen game sleep.
    /// Deliberately ignores QUNS_BUSY (2) because Wallpaper Engine and Windows Focus Assist / DND
    /// frequently report QUNS_BUSY even while viewing the desktop or taskbar.
    /// </summary>
    public static bool ShouldTreatAsFullscreen(
        bool hasForegroundWindow,
        bool isOwnProcess,
        string? foregroundClassName,
        string? foregroundProcessName,
        int qunsState,
        bool foregroundCoversFullMonitor)
    {
        if (!hasForegroundWindow || isOwnProcess)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(foregroundClassName) && IgnoredShellClasses.Contains(foregroundClassName))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(foregroundProcessName) && IgnoredProcesses.Contains(foregroundProcessName))
        {
            return false;
        }

        // QUNS_RUNNING_D3D_FULL_SCREEN == 3 (true exclusive Direct3D fullscreen game).
        if (qunsState == 3)
        {
            return true;
        }

        return foregroundCoversFullMonitor;
    }
}
