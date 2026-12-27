using System.Text.RegularExpressions;
using DesktopWidgets.Core.Config;
using DesktopWidgets.Core.Logging;
using DesktopWidgets.Core.Models;
using DesktopWidgets.Core.Providers;

namespace DesktopWidgets.Core.Services;

public sealed partial class BatteryAggregator
{
    private readonly IReadOnlyList<IBatteryProvider> _providers;

    public BatteryAggregator(IEnumerable<IBatteryProvider> providers)
    {
        _providers = providers.OrderByDescending(p => p.Priority).ToList();
    }

    public async Task<IReadOnlyList<WirelessDeviceBattery>> QueryAllAsync(
        BatteryConfig? config = null,
        CancellationToken ct = default)
    {
        var tasks = _providers.Select(async provider =>
        {
            try
            {
                var items = await provider.QueryAsync(ct).ConfigureAwait(false);
                return (provider.Priority, Items: items);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"Battery provider '{provider.ProviderName}' failed: {ex.Message}");
                return (provider.Priority, Items: (IReadOnlyList<WirelessDeviceBattery>)[]);
            }
        });

        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        return Merge(results, config);
    }

    public async Task<IReadOnlyList<WirelessDiagnosticEntry>> DiagnoseAllAsync(CancellationToken ct = default)
    {
        var tasks = _providers.Select(async provider =>
        {
            try
            {
                return await provider.DiagnoseAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return (IReadOnlyList<WirelessDiagnosticEntry>)
                [
                    new WirelessDiagnosticEntry(
                        $"err:{provider.ProviderName}",
                        provider.ProviderName,
                        provider.ProviderName,
                        $"Error: {ex.Message}")
                ];
            }
        });

        var groups = await Task.WhenAll(tasks).ConfigureAwait(false);
        return groups.SelectMany(g => g).ToList();
    }

    public static IReadOnlyList<WirelessDeviceBattery> Merge(
        IEnumerable<(int Priority, IReadOnlyList<WirelessDeviceBattery> Items)> providerResults,
        BatteryConfig? config = null)
    {
        var hidden = config?.HiddenDeviceIds is { Count: > 0 }
            ? new HashSet<string>(config.HiddenDeviceIds, StringComparer.OrdinalIgnoreCase)
            : null;
        var aliases = config?.DeviceAliases;

        var merged = new Dictionary<string, (int Priority, WirelessDeviceBattery Device)>(StringComparer.OrdinalIgnoreCase);

        foreach (var (priority, items) in providerResults.OrderByDescending(r => r.Priority))
        {
            foreach (var raw in items)
            {
                if (string.IsNullOrWhiteSpace(raw.Name))
                {
                    continue;
                }

                var clampedPct = Math.Clamp(raw.Percentage, 0, 100);
                var key = BuildDedupKey(raw);
                if (merged.TryGetValue(key, out var existing))
                {
                    // Preserve higher-priority source, but enrich missing charging state if lower-priority has it.
                    if (existing.Device.IsCharging is null && raw.IsCharging is not null)
                    {
                        merged[key] = (existing.Priority, existing.Device with { IsCharging = raw.IsCharging });
                    }
                    continue;
                }

                var normalized = raw with { Percentage = clampedPct };
                merged[key] = (priority, normalized);
            }
        }

        var output = new List<WirelessDeviceBattery>(merged.Count);
        foreach (var (_, device) in merged.Values)
        {
            if (hidden is not null && hidden.Contains(device.DeviceId))
            {
                continue;
            }

            var finalName = device.Name;
            if (aliases is not null && aliases.TryGetValue(device.DeviceId, out var alias) && !string.IsNullOrWhiteSpace(alias))
            {
                finalName = alias.Trim();
            }

            output.Add(device with { Name = finalName });
        }

        return output
            .OrderBy(d => d.Category)
            .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static string BuildDedupKey(WirelessDeviceBattery device)
    {
        if (!string.IsNullOrWhiteSpace(device.HardwareKey))
        {
            return "hw:" + NormalizeToken(device.HardwareKey);
        }

        return "name:" + NormalizeToken(device.Name);
    }

    public static WirelessDeviceCategory GuessCategoryFromName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return WirelessDeviceCategory.Other;
        }

        var lower = name.ToLowerInvariant();
        if (lower.Contains("xbox") || lower.Contains("dualsense") || lower.Contains("dualshock") ||
            lower.Contains("wireless controller") || lower.Contains("gamepad") || lower.Contains("pro controller") ||
            lower.Contains("手柄"))
        {
            return WirelessDeviceCategory.Gamepad;
        }

        if (lower.Contains("mouse") || lower.Contains("superlight") || lower.Contains("g pro") ||
            lower.Contains("mx master") || lower.Contains("mx anywhere") || lower.Contains("viper") ||
            lower.Contains("deathadder") || lower.Contains("鼠标"))
        {
            return WirelessDeviceCategory.Mouse;
        }

        if (lower.Contains("keyboard") || lower.Contains("keychron") || lower.Contains("mx keys") ||
            lower.Contains("mx mechanical") || lower.Contains("键盘") || lower.Contains("kb"))
        {
            return WirelessDeviceCategory.Keyboard;
        }

        if (lower.Contains("airpods") || lower.Contains("buds") || lower.Contains("headset") ||
            lower.Contains("headphone") || lower.Contains("wh-1000") || lower.Contains("wf-1000") ||
            lower.Contains("earphone") || lower.Contains("audio") || lower.Contains("freebuds") ||
            lower.Contains("bose") || lower.Contains("sony") || lower.Contains("sennheiser") ||
            lower.Contains("耳机") || lower.Contains("音箱"))
        {
            return WirelessDeviceCategory.Headphones;
        }

        return WirelessDeviceCategory.Other;
    }

    private static string NormalizeToken(string input)
    {
        var cleaned = NonAlphaNumRegex().Replace(input.Trim().ToLowerInvariant(), string.Empty);
        return cleaned.Length > 0 ? cleaned : input.Trim().ToLowerInvariant();
    }

    [GeneratedRegex(@"[\s\-_:\.]+")]
    private static partial Regex NonAlphaNumRegex();
}
