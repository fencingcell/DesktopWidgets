using System.Text.Json;
using DesktopWidgets.Core.Logging;

namespace DesktopWidgets.Core.Config;

public sealed class ConfigStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _gate = new();

    public string ConfigPath { get; }

    public ConfigStore(string? explicitPath = null)
    {
        ConfigPath = string.IsNullOrWhiteSpace(explicitPath)
            ? ResolveDefaultPath()
            : explicitPath;
    }

    public static string ResolveDefaultPath()
    {
        var portablePath = Path.Combine(AppContext.BaseDirectory, "config.json");
        if (File.Exists(portablePath))
        {
            return portablePath;
        }

        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(appData, "DesktopWidgets", "config.json");
    }

    public AppConfig Load()
    {
        lock (_gate)
        {
            if (!File.Exists(ConfigPath))
            {
                var created = AppConfig.CreateDefault();
                SaveInternal(created);
                return created;
            }

            try
            {
                var json = File.ReadAllText(ConfigPath);
                var parsed = JsonSerializer.Deserialize<AppConfig>(json, SerializerOptions);
                if (parsed is null)
                {
                    throw new JsonException("Deserialized AppConfig was null.");
                }

                parsed.Normalize();
                return parsed;
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"ConfigStore failed to parse '{ConfigPath}': {ex.Message}. Backing up and regenerating defaults.");
                TryBackupCorruptFile();
                var fallback = AppConfig.CreateDefault();
                SaveInternal(fallback);
                return fallback;
            }
        }
    }

    public void Save(AppConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        lock (_gate)
        {
            config.Normalize();
            SaveInternal(config);
        }
    }

    private void SaveInternal(AppConfig config)
    {
        var dir = Path.GetDirectoryName(ConfigPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var json = JsonSerializer.Serialize(config, SerializerOptions);
        var tempPath = ConfigPath + ".tmp";
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, ConfigPath, overwrite: true);
    }

    private void TryBackupCorruptFile()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                File.Copy(ConfigPath, ConfigPath + ".bak", overwrite: true);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"ConfigStore backup failed: {ex.Message}");
        }
    }
}
