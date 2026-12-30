using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace DesktopWidgets.Core.Config;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AppLanguage
{
    ZhCN,
    EnUS
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SettingsAppearance
{
    System,
    Light,
    Dark
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum WidgetTheme
{
    LiquidGlass,
    DarkFrost,
    LightFrost
}

public sealed class WidgetPlacement
{
    public bool Enabled { get; set; } = true;
    public double? Left { get; set; }
    public double? Top { get; set; }
    public double? RestingHeight { get; set; }
    public bool ClickThroughWhenLocked { get; set; } = true;
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum GlassBackdropMode
{
    CrystalLiquid,
    SoftBlur,
    HeavyAcrylic
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum WeatherSiteProvider
{
    MsnWeather,
    ChinaWeather,
    Windy
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CalendarViewMode
{
    MinimalMonth,
    CompactAgenda,
    ExpandedMonthAgenda
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SearchWebEngine
{
    Bing,
    Google,
    Baidu,
    Custom
}

public sealed class SearchConfig
{
    public const int MinTriggerDistancePx = 48;
    public const int MaxTriggerDistancePx = 160;
    public const int DefaultTriggerDistancePx = 84;
    public const string DefaultHotkeyGesture = "Alt+Space";

    public bool Enabled { get; set; } = true;
    public bool AllowGlobalTrigger { get; set; } = false;
    public int TriggerDistancePx { get; set; } = DefaultTriggerDistancePx;
    public SearchWebEngine DefaultEngine { get; set; } = SearchWebEngine.Bing;
    public string CustomSearchUrlTemplate { get; set; } = string.Empty;
    public bool EnableHotkey { get; set; } = false;
    public string HotkeyGesture { get; set; } = DefaultHotkeyGesture;
    public List<string> ExcludedProcesses { get; set; } = [];
}

public sealed class IcloudCalDavConfig
{
    public bool Enabled { get; set; } = false;
    public string AppleId { get; set; } = string.Empty;
    public string ProtectedAppPasswordBase64 { get; set; } = string.Empty;
    public string CachedPrincipalUrl { get; set; } = string.Empty;
    public string CachedCalendarHomeUrl { get; set; } = string.Empty;
    public List<string> DisabledCalendarIds { get; set; } = [];
}

public sealed class IcsSubscriptionConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "ICS Calendar";
    public string Url { get; set; } = string.Empty;
    public string ColorHex { get; set; } = "#38BDF8";
    public bool Enabled { get; set; } = true;
}

public sealed class CalendarConfig
{
    public CalendarViewMode DefaultViewMode { get; set; } = CalendarViewMode.MinimalMonth;
    public int RefreshMinutes { get; set; } = 15;
    public int UpcomingDays { get; set; } = 7;
    public bool WeekStartsOnMonday { get; set; } = true;
    public bool ShowLunarDate { get; set; } = true;
    public bool EnableImminentGlow { get; set; } = true;
    public IcloudCalDavConfig Icloud { get; set; } = new();
    public List<IcsSubscriptionConfig> Subscriptions { get; set; } = [];
}

public sealed class GeneralConfig
{
    public const int CurrentConfigVersion = 3;
    public const double MinCardWidth = 240.0;
    public const double MaxCardWidth = 360.0;
    public const double DefaultCardWidth = 280.0;

    public int ConfigVersion { get; set; } = 0;
    public AppLanguage Language { get; set; } = AppLanguage.ZhCN;
    public WidgetTheme Theme { get; set; } = WidgetTheme.LiquidGlass;
    public SettingsAppearance SettingsAppearance { get; set; } = SettingsAppearance.System;
    public GlassBackdropMode BackdropMode { get; set; } = GlassBackdropMode.CrystalLiquid;
    public string AccentHex { get; set; } = "#7DD3FC";
    public double Opacity { get; set; } = 0.14;
    public bool EnableBackdropBlur { get; set; } = false;
    public double CardWidth { get; set; } = DefaultCardWidth;
    public int SystemRefreshSeconds { get; set; } = 1;
    public bool LayoutLocked { get; set; } = false;
    public bool PauseInFullscreen { get; set; } = true;
    public bool LaunchAtStartup { get; set; } = false;
}

public sealed class MediaConfig
{
    public bool HideWhenIdle { get; set; } = false;
    public bool ShowLyrics { get; set; }
    public string ProtectedLyricsApiKeyBase64 { get; set; } = string.Empty;
}

public sealed class WeatherConfig
{
    public bool AutoDetectLocation { get; set; } = true;
    public WeatherSiteProvider ClickTargetSite { get; set; } = WeatherSiteProvider.MsnWeather;
    public string CityName { get; set; } = "定位中...";
    public double Latitude { get; set; } = 31.2304;
    public double Longitude { get; set; } = 121.4737;
    public int RefreshMinutes { get; set; } = 20;
}

public sealed class BatteryConfig
{
    public int RefreshSeconds { get; set; } = 30;
    public bool HideWhenEmpty { get; set; } = false;
    public int LowBatteryThreshold { get; set; } = 20;
    public List<string> HiddenDeviceIds { get; set; } = [];
    public Dictionary<string, string> DeviceAliases { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class CustomApiFieldMapping
{
    public string Label { get; set; } = string.Empty;
    public string JsonPath { get; set; } = string.Empty;
    public string Prefix { get; set; } = string.Empty;
    public string Suffix { get; set; } = string.Empty;
}

public sealed class CustomApiWidgetConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Title { get; set; } = "Custom API";
    public string Url { get; set; } = string.Empty;
    public Dictionary<string, string> Headers { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public int RefreshSeconds { get; set; } = 60;
    public List<CustomApiFieldMapping> Fields { get; set; } = [];
    public WidgetPlacement Placement { get; set; } = new() { Enabled = true, ClickThroughWhenLocked = true };
}

public sealed partial class AppConfig
{
    public GeneralConfig General { get; set; } = new();
    public WidgetPlacement SystemMonitor { get; set; } = new() { Enabled = true, ClickThroughWhenLocked = false };
    public WidgetPlacement MediaWidget { get; set; } = new() { Enabled = true, ClickThroughWhenLocked = false };
    public WidgetPlacement BatteryWidget { get; set; } = new() { Enabled = true, ClickThroughWhenLocked = false };
    public WidgetPlacement WeatherWidget { get; set; } = new() { Enabled = true, ClickThroughWhenLocked = false };
    public WidgetPlacement SunMoonWidget { get; set; } = new() { Enabled = true, ClickThroughWhenLocked = false };
    public WidgetPlacement AudioWidget { get; set; } = new() { Enabled = true, ClickThroughWhenLocked = false };
    public WidgetPlacement CalendarWidget { get; set; } = new() { Enabled = true, ClickThroughWhenLocked = false };
    public MediaConfig Media { get; set; } = new();
    public WeatherConfig Weather { get; set; } = new();
    public BatteryConfig Battery { get; set; } = new();
    public CalendarConfig Calendar { get; set; } = new();
    public SearchConfig Search { get; set; } = new();
    public List<CustomApiWidgetConfig> CustomApis { get; set; } = [];

    public static AppConfig CreateDefault()
    {
        var cfg = new AppConfig();
        cfg.Normalize();
        return cfg;
    }

    public void Normalize()
    {
        General ??= new GeneralConfig();
        SystemMonitor ??= new WidgetPlacement { Enabled = true, ClickThroughWhenLocked = true };
        MediaWidget ??= new WidgetPlacement { Enabled = true, ClickThroughWhenLocked = false };
        BatteryWidget ??= new WidgetPlacement { Enabled = true, ClickThroughWhenLocked = true };
        WeatherWidget ??= new WidgetPlacement { Enabled = true, ClickThroughWhenLocked = true };
        SunMoonWidget ??= new WidgetPlacement { Enabled = true, ClickThroughWhenLocked = false };
        AudioWidget ??= new WidgetPlacement { Enabled = true, ClickThroughWhenLocked = false };
        CalendarWidget ??= new WidgetPlacement { Enabled = true, ClickThroughWhenLocked = false };
        Media ??= new MediaConfig();
        Weather ??= new WeatherConfig();
        Battery ??= new BatteryConfig();
        Calendar ??= new CalendarConfig();
        Search ??= new SearchConfig();
        CustomApis ??= [];

        if (General.ConfigVersion < GeneralConfig.CurrentConfigVersion)
        {
            // Upgrade v1/v2 configs to v3 Crystal Liquid Glass + interactive hover/click + IP auto-location.
            General.Theme = WidgetTheme.LiquidGlass;
            General.BackdropMode = GlassBackdropMode.CrystalLiquid;
            General.EnableBackdropBlur = false;
            General.Opacity = 0.14;
            General.AccentHex = "#7DD3FC";
            SystemMonitor.ClickThroughWhenLocked = false;
            MediaWidget.ClickThroughWhenLocked = false;
            BatteryWidget.ClickThroughWhenLocked = false;
            WeatherWidget.ClickThroughWhenLocked = false;
            SunMoonWidget.ClickThroughWhenLocked = false;
            AudioWidget.ClickThroughWhenLocked = false;
            CalendarWidget.ClickThroughWhenLocked = false;
            Weather.AutoDetectLocation = true;
            General.ConfigVersion = GeneralConfig.CurrentConfigVersion;
        }

        if (!Enum.IsDefined(General.SettingsAppearance)) General.SettingsAppearance = SettingsAppearance.System;

        General.Opacity = Math.Clamp(General.Opacity, 0.0, 0.90);
        General.CardWidth = Math.Clamp(General.CardWidth, GeneralConfig.MinCardWidth, GeneralConfig.MaxCardWidth);
        General.SystemRefreshSeconds = Math.Clamp(General.SystemRefreshSeconds, 1, 10);
        if (string.IsNullOrWhiteSpace(General.AccentHex) || !HexColorRegex().IsMatch(General.AccentHex))
        {
            General.AccentHex = "#7DD3FC";
        }

        if (string.IsNullOrWhiteSpace(Weather.CityName))
        {
            Weather.CityName = "Shanghai";
            Weather.Latitude = 31.2304;
            Weather.Longitude = 121.4737;
        }
        Weather.Latitude = Math.Clamp(Weather.Latitude, -90.0, 90.0);
        Weather.Longitude = Math.Clamp(Weather.Longitude, -180.0, 180.0);
        Weather.RefreshMinutes = Math.Clamp(Weather.RefreshMinutes, 5, 180);

        Battery.RefreshSeconds = Math.Clamp(Battery.RefreshSeconds, 10, 300);
        Battery.LowBatteryThreshold = Math.Clamp(Battery.LowBatteryThreshold, 5, 50);
        Battery.HiddenDeviceIds ??= [];
        Battery.DeviceAliases ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        Calendar.RefreshMinutes = Math.Clamp(Calendar.RefreshMinutes, 5, 120);
        Calendar.UpcomingDays = Math.Clamp(Calendar.UpcomingDays, 1, 30);
        Calendar.Icloud ??= new IcloudCalDavConfig();
        Calendar.Icloud.AppleId = Calendar.Icloud.AppleId?.Trim() ?? string.Empty;
        Calendar.Icloud.ProtectedAppPasswordBase64 = Calendar.Icloud.ProtectedAppPasswordBase64?.Trim() ?? string.Empty;
        Calendar.Icloud.CachedPrincipalUrl = Calendar.Icloud.CachedPrincipalUrl?.Trim() ?? string.Empty;
        Calendar.Icloud.CachedCalendarHomeUrl = Calendar.Icloud.CachedCalendarHomeUrl?.Trim() ?? string.Empty;
        Calendar.Icloud.DisabledCalendarIds ??= [];
        var seenDisabledIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var normalizedDisabledIds = new List<string>(Calendar.Icloud.DisabledCalendarIds.Count);
        foreach (var rawId in Calendar.Icloud.DisabledCalendarIds)
        {
            var trimmed = rawId?.Trim();
            if (!string.IsNullOrWhiteSpace(trimmed) && seenDisabledIds.Add(trimmed))
            {
                normalizedDisabledIds.Add(trimmed);
            }
        }
        Calendar.Icloud.DisabledCalendarIds = normalizedDisabledIds;

        Calendar.Subscriptions ??= [];
        Calendar.Subscriptions.RemoveAll(s => s is null);
        var seenSubIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var sub in Calendar.Subscriptions)
        {
            var trimmedId = sub.Id?.Trim();
            if (string.IsNullOrWhiteSpace(trimmedId) || !seenSubIds.Add(trimmedId))
            {
                string generated;
                do
                {
                    generated = Guid.NewGuid().ToString("N")[..8];
                }
                while (!seenSubIds.Add(generated));
                sub.Id = generated;
            }
            else
            {
                sub.Id = trimmedId;
            }

            sub.Name = string.IsNullOrWhiteSpace(sub.Name) ? "ICS Calendar" : sub.Name.Trim();
            sub.Url = sub.Url?.Trim() ?? string.Empty;
            sub.ColorHex = sub.ColorHex?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(sub.ColorHex) || !HexColorRegex().IsMatch(sub.ColorHex))
            {
                sub.ColorHex = "#38BDF8";
            }
        }

        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var api in CustomApis)
        {
            if (string.IsNullOrWhiteSpace(api.Id) || !seenIds.Add(api.Id))
            {
                api.Id = Guid.NewGuid().ToString("N")[..8];
                seenIds.Add(api.Id);
            }
            api.Title = string.IsNullOrWhiteSpace(api.Title) ? "Custom API" : api.Title.Trim();
            api.Url = api.Url?.Trim() ?? string.Empty;
            api.RefreshSeconds = Math.Clamp(api.RefreshSeconds, 10, 86400);
            api.Headers ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            api.Fields ??= [];
            api.Placement ??= new WidgetPlacement { Enabled = true, ClickThroughWhenLocked = true };
        }

        Search.TriggerDistancePx = Math.Clamp(Search.TriggerDistancePx, SearchConfig.MinTriggerDistancePx, SearchConfig.MaxTriggerDistancePx);
        var trimmedTemplate = Search.CustomSearchUrlTemplate?.Trim() ?? string.Empty;
        Search.CustomSearchUrlTemplate = DesktopWidgets.Core.Search.SearchQueryRouter.IsValidCustomSearchTemplate(trimmedTemplate)
            ? trimmedTemplate
            : string.Empty;
        Search.HotkeyGesture = string.IsNullOrWhiteSpace(Search.HotkeyGesture)
            ? SearchConfig.DefaultHotkeyGesture
            : Search.HotkeyGesture.Trim();

        Search.ExcludedProcesses ??= [];
        var seenProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var normalizedProcesses = new List<string>(Search.ExcludedProcesses.Count);
        foreach (var rawProc in Search.ExcludedProcesses)
        {
            var proc = rawProc?.Trim();
            if (string.IsNullOrWhiteSpace(proc)) continue;
            if (proc.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                proc = proc[..^4].Trim();
            }
            if (!string.IsNullOrWhiteSpace(proc) && seenProcesses.Add(proc))
            {
                normalizedProcesses.Add(proc);
            }
        }
        Search.ExcludedProcesses = normalizedProcesses;
    }

    [GeneratedRegex("^#[0-9A-Fa-f]{6}([0-9A-Fa-f]{2})?$")]
    private static partial Regex HexColorRegex();
}
