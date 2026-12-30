using DesktopWidgets.Core.Config;
using DesktopWidgets.Core.Services;
using Xunit;

namespace DesktopWidgets.Tests;

public sealed class RefreshChangesTests
{
    [Fact]
    public void AppearanceOnlyEditsDoNotForceNetworkSync()
    {
        var before = AppConfig.CreateDefault();
        var after = AppConfig.CreateDefault();
        after.General.Opacity = 0.2;
        after.Calendar.DefaultViewMode = CalendarViewMode.CompactAgenda;
        after.WeatherWidget.Left = 200;
        Assert.Equal(default, RefreshChanges.Compare(before, after));
        after.Battery.DeviceAliases.Add("demo", "Mouse");
        Assert.Equal(new RefreshChanges(false, false, false, true), RefreshChanges.Compare(before, after));
        after.Battery.DeviceAliases.Clear();
        after.Calendar.Subscriptions.Add(new() { Url = "https://example.com/events" });
        after.Weather.Latitude += 1;
        after.CustomApis.Add(new() { Url = "https://example.com/data" });
        Assert.Equal(new RefreshChanges(true, true, true), RefreshChanges.Compare(before, after));
    }

    [Fact]
    public void CachedCalendarDiscoveryAndApiLayoutAreNotNewRequests()
    {
        var before = AppConfig.CreateDefault();
        var after = AppConfig.CreateDefault();
        before.CustomApis.Add(new() { Id = "demo", Url = "https://example.com/data" });
        after.CustomApis.Add(new() { Id = "demo", Url = "https://example.com/data" });
        after.Calendar.Icloud.CachedCalendarHomeUrl = "https://example.com/calendars";
        after.CustomApis[0].Placement.Top = 120;
        after.CustomApis[0].RefreshSeconds = 300;
        Assert.Equal(default, RefreshChanges.Compare(before, after));
        after.Calendar.Icloud.DisabledCalendarIds.Add("example");
        after.CustomApis[0].Fields.Add(new() { JsonPath = "status" });
        Assert.Equal(new RefreshChanges(false, true, true), RefreshChanges.Compare(before, after));
    }

    [Fact]
    public void SearchConfigEditsDoNotTriggerUnrelatedWidgetRefreshes()
    {
        var before = AppConfig.CreateDefault();
        var after = AppConfig.CreateDefault();
        after.Search.AllowGlobalTrigger = true;
        after.Search.TriggerDistancePx = 104;
        after.Search.DefaultEngine = SearchWebEngine.Google;
        after.Search.EnableHotkey = true;
        after.Search.ExcludedProcesses.Add("blender");

        Assert.Equal(default, RefreshChanges.Compare(before, after));
    }
}
