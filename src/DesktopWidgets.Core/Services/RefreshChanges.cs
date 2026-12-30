using DesktopWidgets.Core.Config;

namespace DesktopWidgets.Core.Services;

public readonly record struct RefreshChanges(bool Weather, bool Calendar, bool CustomApis, bool Battery = false)
{
    // Compare fetch inputs on settings save, without serializing credentials or cache state.
    public static RefreshChanges Compare(AppConfig before, AppConfig after)
    {
        var a = before.Weather;
        var b = after.Weather;
        return new(
            before.General.Language != after.General.Language || a.AutoDetectLocation != b.AutoDetectLocation ||
            a.CityName != b.CityName || a.Latitude != b.Latitude || a.Longitude != b.Longitude,
            CalendarChanged(before.Calendar, after.Calendar),
            ApisChanged(before.CustomApis, after.CustomApis),
            !before.Battery.HiddenDeviceIds.SequenceEqual(after.Battery.HiddenDeviceIds) ||
            !before.Battery.DeviceAliases.SequenceEqual(after.Battery.DeviceAliases));
    }

    private static bool CalendarChanged(CalendarConfig before, CalendarConfig after)
    {
        var a = before.Icloud;
        var b = after.Icloud;
        static (string, string, string, string, bool) Subscription(IcsSubscriptionConfig s)
            => (s.Id, s.Name, s.Url, s.ColorHex, s.Enabled);

        return a.Enabled != b.Enabled || a.AppleId != b.AppleId ||
            a.ProtectedAppPasswordBase64 != b.ProtectedAppPasswordBase64 ||
            !a.DisabledCalendarIds.SequenceEqual(b.DisabledCalendarIds) ||
            !before.Subscriptions.Select(Subscription).SequenceEqual(after.Subscriptions.Select(Subscription));
    }

    private static bool ApisChanged(List<CustomApiWidgetConfig> before, List<CustomApiWidgetConfig> after)
    {
        static (string, string, string, string) Field(CustomApiFieldMapping f)
            => (f.Label, f.JsonPath, f.Prefix, f.Suffix);

        var previous = before.Where(a => a.Placement.Enabled).ToList();
        var current = after.Where(a => a.Placement.Enabled).ToList();
        return previous.Count != current.Count || previous.Zip(current).Any(pair =>
        {
            var (a, b) = pair;
            return a.Id != b.Id || a.Url != b.Url || a.Title != b.Title ||
                !a.Headers.SequenceEqual(b.Headers) ||
                !a.Fields.Select(Field).SequenceEqual(b.Fields.Select(Field));
        });
    }
}
