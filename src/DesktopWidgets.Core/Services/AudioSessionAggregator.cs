using System.Globalization;
using DesktopWidgets.Core.Models;

namespace DesktopWidgets.Core.Services;

public static class AudioSessionAggregator
{
    public const string SystemSoundsGroupKey = "__system_sounds__";

    public static IReadOnlyList<AudioAppVolumeItem> Aggregate(
        IReadOnlyList<RawAudioSession> rawSessions,
        string systemSoundsLabel)
    {
        if (rawSessions.Count == 0)
        {
            return [];
        }

        var groups = new Dictionary<string, List<RawAudioSession>>(StringComparer.OrdinalIgnoreCase);

        foreach (var session in rawSessions)
        {
            var key = ComputeGroupKey(session);
            if (!groups.TryGetValue(key, out var list))
            {
                list = [];
                groups[key] = list;
            }
            list.Add(session);
        }

        var result = new List<AudioAppVolumeItem>(groups.Count);
        foreach (var (groupKey, list) in groups)
        {
            var isSystem = string.Equals(groupKey, SystemSoundsGroupKey, StringComparison.Ordinal);
            var isActive = list.Any(s => s.IsActive);
            var primary = list.FirstOrDefault(s => s.IsActive) ?? list[0];

            var displayName = isSystem
                ? (string.IsNullOrWhiteSpace(systemSoundsLabel) ? "System Sounds" : systemSoundsLabel)
                : ResolveFriendlyName(list);

            var exePath = list
                .Select(s => s.ExecutablePath)
                .FirstOrDefault(p => !string.IsNullOrWhiteSpace(p));

            var volumePercent = (int)Math.Round(Math.Clamp(primary.Volume, 0f, 1f) * 100.0);
            var isMuted = list.All(s => s.IsMuted);
            var sessionIds = list
                .Select(s => s.SessionId)
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            result.Add(new AudioAppVolumeItem(
                GroupKey: groupKey,
                DisplayName: displayName,
                ExecutablePath: exePath,
                IsSystemSounds: isSystem,
                IsActive: isActive,
                VolumePercent: volumePercent,
                IsMuted: isMuted,
                SessionIds: sessionIds));
        }

        return result
            .OrderBy(item => item.IsSystemSounds ? 2 : (item.IsActive ? 0 : 1))
            .ThenBy(item => item.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public static string ComputeGroupKey(RawAudioSession session)
    {
        if (session.IsSystemSounds || session.ProcessId == 0)
        {
            return SystemSoundsGroupKey;
        }

        if (!string.IsNullOrWhiteSpace(session.ExecutablePath))
        {
            return "exe:" + session.ExecutablePath.Trim().ToLowerInvariant();
        }

        if (!string.IsNullOrWhiteSpace(session.ProcessName))
        {
            return "proc:" + session.ProcessName.Trim().ToLowerInvariant();
        }

        return $"pid:{session.ProcessId}";
    }

    private static string ResolveFriendlyName(List<RawAudioSession> sessions)
    {
        foreach (var s in sessions)
        {
            var candidate = s.DisplayName?.Trim();
            if (IsUsableDisplayName(candidate))
            {
                return candidate!;
            }
        }

        var proc = sessions
            .Select(s => s.ProcessName?.Trim())
            .FirstOrDefault(p => !string.IsNullOrWhiteSpace(p));

        if (!string.IsNullOrWhiteSpace(proc))
        {
            if (proc.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                proc = proc[..^4];
            }
            if (proc.Length > 0 && char.IsLower(proc[0]))
            {
                return char.ToUpper(proc[0], CultureInfo.InvariantCulture) + proc[1..];
            }
            return proc;
        }

        return "App";
    }

    private static bool IsUsableDisplayName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        if (name.StartsWith('@') || name.Contains("%SystemRoot%", StringComparison.OrdinalIgnoreCase)) return false;
        if (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }
}
