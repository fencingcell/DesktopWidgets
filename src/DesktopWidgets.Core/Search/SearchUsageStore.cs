using System.Text.Json;
using DesktopWidgets.Core.Config;
using DesktopWidgets.Core.Logging;

namespace DesktopWidgets.Core.Search;

/// <summary>
/// Persists only app launch counts and timestamps (never user queries or expressions).
/// Uses atomic .tmp replacement alongside config.json.
/// </summary>
public sealed class SearchUsageStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _gate = new();
    private readonly Dictionary<string, SearchUsageRecord> _records = new(StringComparer.OrdinalIgnoreCase);

    public string StorePath { get; }

    public SearchUsageStore(string? explicitPath = null)
    {
        StorePath = string.IsNullOrWhiteSpace(explicitPath)
            ? ResolveDefaultPath()
            : explicitPath;
    }

    public static string ResolveDefaultPath(string? configFilePath = null)
    {
        var baseCfg = string.IsNullOrWhiteSpace(configFilePath)
            ? ConfigStore.ResolveDefaultPath()
            : configFilePath;
        var dir = Path.GetDirectoryName(baseCfg) ?? AppContext.BaseDirectory;
        return Path.Combine(dir, "search-usage.json");
    }

    public IReadOnlyDictionary<string, SearchUsageRecord> Load()
    {
        lock (_gate)
        {
            _records.Clear();
            if (!File.Exists(StorePath))
            {
                return new Dictionary<string, SearchUsageRecord>(_records, StringComparer.OrdinalIgnoreCase);
            }

            try
            {
                var json = File.ReadAllText(StorePath);
                var list = JsonSerializer.Deserialize<List<SearchUsageRecord>>(json, SerializerOptions);
                if (list is not null)
                {
                    foreach (var item in list)
                    {
                        if (item is not null && !string.IsNullOrWhiteSpace(item.AppKey) && item.LaunchCount > 0)
                        {
                            _records[item.AppKey] = item;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"SearchUsageStore load failed: {ex.Message}");
                _records.Clear();
            }

            return new Dictionary<string, SearchUsageRecord>(_records, StringComparer.OrdinalIgnoreCase);
        }
    }

    public void RecordLaunch(string appKey, DateTimeOffset nowUtc)
    {
        if (string.IsNullOrWhiteSpace(appKey)) return;

        lock (_gate)
        {
            var nextCount = _records.TryGetValue(appKey, out var existing)
                ? Math.Min(int.MaxValue - 1, existing.LaunchCount + 1)
                : 1;
            _records[appKey] = new SearchUsageRecord(appKey, nextCount, nowUtc);
            TrySaveLocked();
        }
    }

    public IReadOnlyDictionary<string, SearchUsageRecord> GetSnapshot()
    {
        lock (_gate)
        {
            return new Dictionary<string, SearchUsageRecord>(_records, StringComparer.OrdinalIgnoreCase);
        }
    }

    private void TrySaveLocked()
    {
        try
        {
            var dir = Path.GetDirectoryName(StorePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var payload = _records.Values
                .OrderByDescending(r => r.LaunchCount)
                .Take(256)
                .ToList();
            var json = JsonSerializer.Serialize(payload, SerializerOptions);
            var tmp = StorePath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, StorePath, overwrite: true);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"SearchUsageStore save failed: {ex.Message}");
        }
    }
}
