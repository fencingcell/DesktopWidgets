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
        Assert.Equal(GlassBackdropMode.CrystalLiquid, cfg.General.BackdropMode);
        Assert.Equal(0.14, cfg.General.Opacity);
        Assert.False(cfg.General.LayoutLocked);
        Assert.False(cfg.MediaWidget.ClickThroughWhenLocked);
        Assert.False(cfg.SystemMonitor.ClickThroughWhenLocked);
        Assert.True(cfg.Weather.AutoDetectLocation);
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

        store.Save(cfg);
        var reloaded = store.Load();

        Assert.Equal(GeneralConfig.MaxCardWidth, reloaded.General.CardWidth);
        Assert.Equal(1, reloaded.General.SystemRefreshSeconds);
        Assert.Equal(0.90, reloaded.General.Opacity);
        Assert.Equal("#7DD3FC", reloaded.General.AccentHex);
        Assert.Equal(5, reloaded.Weather.RefreshMinutes);
        Assert.Equal(10, reloaded.CustomApis[0].RefreshSeconds);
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
}
