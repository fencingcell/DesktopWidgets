using DesktopWidgets.Core.Config;
using DesktopWidgets.Core.Localization;
using DesktopWidgets.Core.Services;
using Xunit;

namespace DesktopWidgets.Tests;

public sealed class LocalizationTests
{
    [Fact]
    public void AppStrings_ProvidesDistinctNonEmptyChineseAndEnglishStrings()
    {
        var zh = AppStrings.For(AppLanguage.ZhCN);
        var en = AppStrings.For(AppLanguage.EnUS);

        Assert.Equal("系统监测", zh.SysTitle);
        Assert.Equal("SYSTEM", en.SysTitle);
        Assert.Equal("无线电量", zh.BatteryTitle);
        Assert.Equal("WIRELESS", en.BatteryTitle);
        Assert.NotEqual(zh.SaveAndApply, en.SaveAndApply);
        Assert.NotEqual(zh.TrayOpenSettings, en.TrayOpenSettings);
        Assert.NotEqual(zh.CalendarTitle, en.CalendarTitle);
        Assert.NotEqual(zh.TrayCalendar, en.TrayCalendar);
        Assert.NotEqual(zh.NavCalendar, en.NavCalendar);

        // Verify every string property on both locales is populated.
        foreach (var prop in typeof(LocalizedStrings).GetProperties())
        {
            var zhVal = prop.GetValue(zh) as string;
            var enVal = prop.GetValue(en) as string;
            Assert.False(string.IsNullOrWhiteSpace(zhVal), $"Missing ZhCN string: {prop.Name}");
            Assert.False(string.IsNullOrWhiteSpace(enVal), $"Missing EnUS string: {prop.Name}");
        }
    }

    [Fact]
    public void WmoWeatherCodeMapper_SupportsChineseAndEnglish()
    {
        Assert.Equal(("晴朗", "☀"), WmoWeatherCodeMapper.Map(0, AppLanguage.ZhCN));
        Assert.Equal(("Clear", "☀"), WmoWeatherCodeMapper.Map(0, AppLanguage.EnUS));
        Assert.Equal(("雷暴", "⛈"), WmoWeatherCodeMapper.Map(95, AppLanguage.ZhCN));
        Assert.Equal(("Thunderstorm", "⛈"), WmoWeatherCodeMapper.Map(95, AppLanguage.EnUS));
    }
}
