using DesktopWidgets.Core.Logging;
using Microsoft.Win32;

namespace DesktopWidgets.Win32.Shell;

public static class StartupRegistryManager
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppValueName = "DesktopWidgets";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var value = key?.GetValue(AppValueName) as string;
            return !string.IsNullOrWhiteSpace(value);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"StartupRegistryManager.IsEnabled failed: {ex.Message}");
            return false;
        }
    }

    public static bool SetEnabled(bool enabled, string? executablePath = null)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                            ?? Registry.CurrentUser.CreateSubKey(RunKeyPath);

            if (enabled)
            {
                var path = string.IsNullOrWhiteSpace(executablePath)
                    ? Environment.ProcessPath
                    : executablePath;
                if (string.IsNullOrWhiteSpace(path))
                {
                    return false;
                }
                key.SetValue(AppValueName, $"\"{path}\"");
            }
            else
            {
                key.DeleteValue(AppValueName, throwOnMissingValue: false);
            }

            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"StartupRegistryManager.SetEnabled({enabled}) failed: {ex.Message}");
            return false;
        }
    }
}
