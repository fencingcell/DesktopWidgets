using DesktopWidgets.Core.Services;

namespace DesktopWidgets.Core.Models;

public enum SolarCyclePhase
{
    DeepNight,
    Twilight,
    Dawn,
    Morning,
    Midday,
    GoldenHour,
    Sunset,
    Dusk,
    PolarDay,
    PolarNight
}

public enum MoonPhaseKind
{
    NewMoon,
    WaxingCrescent,
    FirstQuarter,
    WaxingGibbous,
    FullMoon,
    WaningGibbous,
    LastQuarter,
    WaningCrescent
}

public sealed record SunMoonSnapshot(
    string CityName,
    double Latitude,
    double Longitude,
    DateTimeOffset LocalTime,
    bool IsDaytime,
    SolarCyclePhase Phase,
    double SolarElevationDeg,
    double ArcProgress,
    DateTimeOffset? Sunrise,
    DateTimeOffset? Sunset,
    DateTimeOffset? PreviousSunset,
    DateTimeOffset? NextSunrise,
    DateTimeOffset? SolarNoon,
    DateTimeOffset? GoldenHourStart,
    TimeSpan DaylightDuration,
    TimeSpan CountdownToNextEvent,
    bool IsPolarDay,
    bool IsPolarNight,
    double MoonPhaseFraction,
    double MoonIllumination,
    double MoonAgeDays,
    MoonPhaseKind MoonPhase,
    bool IsSouthernHemisphere,
    RgbColor OrbColor,
    RgbColor AmbientGlowColor,
    double AmbientGlowStrength);
