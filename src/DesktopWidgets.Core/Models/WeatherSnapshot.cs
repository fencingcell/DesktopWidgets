namespace DesktopWidgets.Core.Models;

public sealed record HourlyWeatherPoint(
    DateTimeOffset Time,
    double TemperatureCelsius,
    int WeatherCode,
    string ConditionText,
    string IconGlyph);

public sealed record WeatherSnapshot(
    string CityName,
    double TemperatureCelsius,
    double ApparentTemperatureCelsius,
    int HumidityPercent,
    double WindSpeedKmh,
    double TodayMaxCelsius,
    double TodayMinCelsius,
    int WeatherCode,
    string ConditionText,
    string IconGlyph,
    IReadOnlyList<HourlyWeatherPoint> UpcomingHours,
    DateTimeOffset UpdatedAtUtc,
    bool IsStale);

public sealed record GeoCityResult(
    string DisplayName,
    string Name,
    string Country,
    string Admin1,
    double Latitude,
    double Longitude);
