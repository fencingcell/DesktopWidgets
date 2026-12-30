using DesktopWidgets.Core.Config;
using Xunit;

namespace DesktopWidgets.Tests;

public sealed class ConfigStoreTests : IDisposable
{
    private readonly string _tempDir;

    public ConfigStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "dw_tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void Load_WhenMissing_CreatesNormalizedDefaultConfig()
    {
        var path = Path.Combine(_tempDir, "config.json");
        var store = new ConfigStore(path);

        var cfg = store.Load();

        Assert.True(File.Exists(path));
        Assert.Equal(GeneralConfig.DefaultCardWidth, cfg.General.CardWidth);
        Assert.Equal(WidgetTheme.LiquidGlass, cfg.General.Theme);
        Assert.Equal(SettingsAppearance.System, cfg.General.SettingsAppearance);
        Assert.Equal(GlassBackdropMode.CrystalLiquid, cfg.General.BackdropMode);
        Assert.Equal(0.14, cfg.General.Opacity);
        Assert.False(cfg.General.LayoutLocked);
        Assert.False(cfg.MediaWidget.ClickThroughWhenLocked);
        Assert.False(cfg.SystemMonitor.ClickThroughWhenLocked);
        Assert.True(cfg.SunMoonWidget.Enabled);
        Assert.False(cfg.SunMoonWidget.ClickThroughWhenLocked);
        Assert.True(cfg.AudioWidget.Enabled);
        Assert.False(cfg.AudioWidget.ClickThroughWhenLocked);
        Assert.True(cfg.CalendarWidget.Enabled);
        Assert.False(cfg.CalendarWidget.ClickThroughWhenLocked);
        Assert.Equal(CalendarViewMode.MinimalMonth, cfg.Calendar.DefaultViewMode);
        Assert.Equal(15, cfg.Calendar.RefreshMinutes);
        Assert.Equal(7, cfg.Calendar.UpcomingDays);
        Assert.True(cfg.Calendar.WeekStartsOnMonday);
        Assert.True(cfg.Calendar.ShowLunarDate);
        Assert.True(cfg.Calendar.EnableImminentGlow);
        Assert.True(cfg.Weather.AutoDetectLocation);
    }

    [Theory]
    [InlineData(SettingsAppearance.System)]
    [InlineData(SettingsAppearance.Light)]
    [InlineData(SettingsAppearance.Dark)]
    public void SettingsAppearance_PersistsIndependentlyOfWidgetTheme(SettingsAppearance appearance)
    {
        var path = Path.Combine(_tempDir, "config.json");
        var store = new ConfigStore(path);
        var cfg = AppConfig.CreateDefault();
        cfg.General.SettingsAppearance = appearance;
        cfg.General.Theme = WidgetTheme.DarkFrost;

        store.Save(cfg);
        var reloaded = store.Load();

        Assert.Equal(appearance, reloaded.General.SettingsAppearance);
        Assert.Equal(WidgetTheme.DarkFrost, reloaded.General.Theme);
    }

    [Fact]
    public void SettingsAppearance_UsesSystemForOldOrInvalidConfiguration()
    {
        var path = Path.Combine(_tempDir, "config.json");
        var store = new ConfigStore(path);
        File.WriteAllText(path, """{"General":{"ConfigVersion":3,"Theme":"DarkFrost","CardWidth":320}}""");

        var cfg = store.Load();
        Assert.Equal(SettingsAppearance.System, cfg.General.SettingsAppearance);
        Assert.Equal(320.0, cfg.General.CardWidth);
        Assert.Equal(WidgetTheme.DarkFrost, cfg.General.Theme);

        cfg.General.SettingsAppearance = (SettingsAppearance)999;
        cfg.Normalize();
        Assert.Equal(SettingsAppearance.System, cfg.General.SettingsAppearance);
    }

    [Fact]
    public void SaveAndLoad_NormalizesOutOfRangeValues()
    {
        var path = Path.Combine(_tempDir, "config.json");
        var store = new ConfigStore(path);
        var cfg = AppConfig.CreateDefault();
        cfg.General.CardWidth = 999;
        cfg.General.SystemRefreshSeconds = 0;
        cfg.General.Opacity = 1.5;
        cfg.General.AccentHex = "not-a-color";
        cfg.Weather.RefreshMinutes = 1;
        cfg.CustomApis.Add(new CustomApiWidgetConfig { Title = "BTC", Url = "https://example.com", RefreshSeconds = 2 });
        cfg.Calendar.RefreshMinutes = 1;
        cfg.Calendar.UpcomingDays = 99;
        cfg.Calendar.Subscriptions.Add(new IcsSubscriptionConfig
        {
            Id = "",
            Name = "  ",
            Url = "  webcal://calendar.example.com/holidays.ics  ",
            ColorHex = "invalid"
        });

        store.Save(cfg);
        var reloaded = store.Load();

        Assert.Equal(GeneralConfig.MaxCardWidth, reloaded.General.CardWidth);
        Assert.Equal(1, reloaded.General.SystemRefreshSeconds);
        Assert.Equal(0.90, reloaded.General.Opacity);
        Assert.Equal("#7DD3FC", reloaded.General.AccentHex);
        Assert.Equal(5, reloaded.Weather.RefreshMinutes);
        Assert.Equal(10, reloaded.CustomApis[0].RefreshSeconds);
        Assert.Equal(5, reloaded.Calendar.RefreshMinutes);
        Assert.Equal(30, reloaded.Calendar.UpcomingDays);
        Assert.Single(reloaded.Calendar.Subscriptions);
        Assert.False(string.IsNullOrWhiteSpace(reloaded.Calendar.Subscriptions[0].Id));
        Assert.Equal("ICS Calendar", reloaded.Calendar.Subscriptions[0].Name);
        Assert.Equal("webcal://calendar.example.com/holidays.ics", reloaded.Calendar.Subscriptions[0].Url);
        Assert.Equal("#38BDF8", reloaded.Calendar.Subscriptions[0].ColorHex);
    }

    [Fact]
    public void Load_WhenCorruptJson_BacksUpFileAndRecoversDefaults()
    {
        var path = Path.Combine(_tempDir, "config.json");
        File.WriteAllText(path, "{ broken json !!!");
        var store = new ConfigStore(path);

        var cfg = store.Load();

        Assert.True(File.Exists(path + ".bak"));
        Assert.Equal("{ broken json !!!", File.ReadAllText(path + ".bak"));
        Assert.Equal(280.0, cfg.General.CardWidth);
    }

    [Fact]
    public void Load_MigratesLegacyV1ConfigToLiquidGlassWhilePreservingV2Customizations()
    {
        var path = Path.Combine(_tempDir, "config.json");
        File.WriteAllText(path, """
        {
          "General": {
            "Theme": "DarkFrost",
            "Opacity": 0.62,
            "CardWidth": 280
          }
        }
        """);
        var store = new ConfigStore(path);

        var migrated = store.Load();
        Assert.Equal(GeneralConfig.CurrentConfigVersion, migrated.General.ConfigVersion);
        Assert.Equal(WidgetTheme.LiquidGlass, migrated.General.Theme);
        Assert.Equal(GlassBackdropMode.CrystalLiquid, migrated.General.BackdropMode);
        Assert.Equal(0.14, migrated.General.Opacity);
        Assert.False(migrated.SystemMonitor.ClickThroughWhenLocked);
        Assert.True(migrated.Weather.AutoDetectLocation);

        // Now user chooses DarkFrost with Opacity 0.50 in v2 -> must stay preserved!
        migrated.General.Theme = WidgetTheme.DarkFrost;
        migrated.General.Opacity = 0.50;
        store.Save(migrated);

        var reloaded = store.Load();
        Assert.Equal(WidgetTheme.DarkFrost, reloaded.General.Theme);
        Assert.Equal(0.50, reloaded.General.Opacity);
    }

    [Fact]
    public void Load_LegacyV3ConfigWithoutSunMoon_PreservesSettingsAndEnablesSunMoon()
    {
        var path = Path.Combine(_tempDir, "config.json");
        File.WriteAllText(path, """
        {
          "General": {
            "ConfigVersion": 3,
            "Theme": "DarkFrost",
            "Opacity": 0.45,
            "CardWidth": 300
          }
        }
        """);
        var store = new ConfigStore(path);

        var cfg = store.Load();

        Assert.Equal(WidgetTheme.DarkFrost, cfg.General.Theme);
        Assert.Equal(0.45, cfg.General.Opacity);
        Assert.Equal(300.0, cfg.General.CardWidth);
        Assert.True(cfg.SunMoonWidget.Enabled);
        Assert.False(cfg.SunMoonWidget.ClickThroughWhenLocked);
        Assert.True(cfg.AudioWidget.Enabled);
        Assert.False(cfg.AudioWidget.ClickThroughWhenLocked);
        Assert.True(cfg.CalendarWidget.Enabled);
        Assert.False(cfg.CalendarWidget.ClickThroughWhenLocked);
        Assert.NotNull(cfg.Calendar);
        Assert.NotNull(cfg.Calendar.Icloud);
        Assert.Equal(15, cfg.Calendar.RefreshMinutes);
    }

    [Fact]
    public void SaveAndLoad_TrimsAndDeduplicatesCalendarConfig()
    {
        var path = Path.Combine(_tempDir, "config.json");
        var store = new ConfigStore(path);
        var cfg = AppConfig.CreateDefault();
        cfg.Calendar.RefreshMinutes = 999;
        cfg.Calendar.UpcomingDays = 0;
        cfg.Calendar.Icloud.AppleId = "  calendar-user-1@example.com  ";
        cfg.Calendar.Icloud.CachedPrincipalUrl = "  https://calendar.example.com/123/principal/  ";
        cfg.Calendar.Icloud.CachedCalendarHomeUrl = "  https://calendar.example.com/123/calendars/  ";
        cfg.Calendar.Icloud.DisabledCalendarIds = ["  cal-a ", "CAL-A", "", "  ", "cal-b"];
        cfg.Calendar.Subscriptions =
        [
            new IcsSubscriptionConfig { Id = " dup ", Name = " Work ", Url = " https://calendar.example.com/1.ics ", ColorHex = "#10B981" },
            new IcsSubscriptionConfig { Id = "DUP", Name = "Personal", Url = "https://calendar.example.com/2.ics", ColorHex = "#F59E0B" }
        ];

        store.Save(cfg);
        var reloaded = store.Load();

        Assert.Equal(120, reloaded.Calendar.RefreshMinutes);
        Assert.Equal(1, reloaded.Calendar.UpcomingDays);
        Assert.Equal("calendar-user-1@example.com", reloaded.Calendar.Icloud.AppleId);
        Assert.Equal("https://calendar.example.com/123/principal/", reloaded.Calendar.Icloud.CachedPrincipalUrl);
        Assert.Equal("https://calendar.example.com/123/calendars/", reloaded.Calendar.Icloud.CachedCalendarHomeUrl);
        Assert.Equal(["cal-a", "cal-b"], reloaded.Calendar.Icloud.DisabledCalendarIds);
        Assert.Equal(2, reloaded.Calendar.Subscriptions.Count);
        Assert.Equal("dup", reloaded.Calendar.Subscriptions[0].Id);
        Assert.NotEqual("DUP", reloaded.Calendar.Subscriptions[1].Id, StringComparer.OrdinalIgnoreCase);
        Assert.False(string.IsNullOrWhiteSpace(reloaded.Calendar.Subscriptions[1].Id));
        Assert.Equal("Work", reloaded.Calendar.Subscriptions[0].Name);
        Assert.Equal("https://calendar.example.com/1.ics", reloaded.Calendar.Subscriptions[0].Url);
        Assert.Equal("#10B981", reloaded.Calendar.Subscriptions[0].ColorHex);
    }

    [Fact]
    public void SearchConfig_DefaultsAndLegacyJsonNormalization_WorkSafely()
    {
        var path = Path.Combine(_tempDir, "config-search.json");
        File.WriteAllText(path, """{"General":{"ConfigVersion":3,"Theme":"DarkFrost","CardWidth":300}}""");
        var store = new ConfigStore(path);

        var cfg = store.Load();
        Assert.Equal(WidgetTheme.DarkFrost, cfg.General.Theme);
        Assert.Equal(300.0, cfg.General.CardWidth);
        Assert.NotNull(cfg.Search);
        Assert.True(cfg.Search.Enabled);
        Assert.False(cfg.Search.AllowGlobalTrigger);
        Assert.Equal(SearchConfig.DefaultTriggerDistancePx, cfg.Search.TriggerDistancePx);
        Assert.Equal(SearchWebEngine.Bing, cfg.Search.DefaultEngine);
        Assert.False(cfg.Search.EnableHotkey);
        Assert.Equal("Alt+Space", cfg.Search.HotkeyGesture);
        Assert.Empty(cfg.Search.ExcludedProcesses);

        cfg.Search.TriggerDistancePx = 999;
        cfg.Search.ExcludedProcesses = [" Blender.exe ", "CS2", "blender", ""];
        cfg.Search.CustomSearchUrlTemplate = "javascript:alert(1)";
        store.Save(cfg);

        var reloaded = store.Load();
        Assert.Equal(SearchConfig.MaxTriggerDistancePx, reloaded.Search.TriggerDistancePx);
        Assert.Equal(["Blender", "CS2"], reloaded.Search.ExcludedProcesses);
        Assert.Equal(string.Empty, reloaded.Search.CustomSearchUrlTemplate);
    }
}
