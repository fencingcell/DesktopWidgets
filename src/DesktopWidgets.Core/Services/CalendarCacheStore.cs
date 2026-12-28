using System.Text.Json;
using DesktopWidgets.Core.Logging;
using DesktopWidgets.Core.Models;

namespace DesktopWidgets.Core.Services;

public sealed class CalendarCacheStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _gate = new();

    public string CachePath { get; }

    public CalendarCacheStore(string? explicitPath = null)
    {
        CachePath = string.IsNullOrWhiteSpace(explicitPath)
            ? ResolveDefaultPath()
            : explicitPath;
    }

    public static string ResolveDefaultPath()
    {
        var portableConfigPath = Path.Combine(AppContext.BaseDirectory, "config.json");
        if (File.Exists(portableConfigPath))
        {
            return Path.Combine(AppContext.BaseDirectory, "cache", "calendar-cache.json");
        }

        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(appData, "DesktopWidgets", "cache", "calendar-cache.json");
    }

    public CalendarSnapshot? Load()
    {
        lock (_gate)
        {
            if (!File.Exists(CachePath))
            {
                return null;
            }

            try
            {
                var json = File.ReadAllText(CachePath);
                var parsed = JsonSerializer.Deserialize<CalendarSnapshot>(json, SerializerOptions);
                if (parsed is null || parsed.Sources is null || parsed.Events is null)
                {
                    return null;
                }

                return parsed;
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"CalendarCacheStore failed to parse '{CachePath}': {ex.Message}. Ignoring corrupt cache.");
                return null;
            }
        }
    }

    public void Save(CalendarSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        lock (_gate)
        {
            var dir = Path.GetDirectoryName(CachePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var json = JsonSerializer.Serialize(snapshot, SerializerOptions);
            var tempPath = CachePath + ".tmp";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, CachePath, overwrite: true);
        }
    }
}
