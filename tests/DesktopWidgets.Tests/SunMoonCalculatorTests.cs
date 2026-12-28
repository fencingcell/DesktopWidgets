using DesktopWidgets.Core.Models;
using DesktopWidgets.Core.Services;
using Xunit;

namespace DesktopWidgets.Tests;

public sealed class SunMoonCalculatorTests
{
    private const double ShanghaiLat = 31.2304;
    private const double ShanghaiLon = 121.4737;
    private static readonly TimeSpan ChinaOffset = TimeSpan.FromHours(8);

    [Fact]
    public void Calculate_ShanghaiWinterSolstice_MatchesAstronomicalSunriseAndSunset()
    {
        var noon = new DateTimeOffset(2026, 12, 21, 12, 0, 0, ChinaOffset);

        var snap = SunMoonCalculator.Calculate(ShanghaiLat, ShanghaiLon, noon, "上海");

        Assert.True(snap.IsDaytime);
        Assert.False(snap.IsPolarDay);
        Assert.False(snap.IsPolarNight);
        Assert.NotNull(snap.Sunrise);
        Assert.NotNull(snap.Sunset);
        Assert.NotNull(snap.SolarNoon);
        Assert.NotNull(snap.GoldenHourStart);

        // Shanghai winter solstice: sunrise ~06:49, sunset ~16:55
        var expectedRise = new DateTimeOffset(2026, 12, 21, 6, 49, 0, ChinaOffset);
        var expectedSet = new DateTimeOffset(2026, 12, 21, 16, 55, 0, ChinaOffset);
        Assert.InRange(Math.Abs((snap.Sunrise!.Value - expectedRise).TotalMinutes), 0, 3.0);
        Assert.InRange(Math.Abs((snap.Sunset!.Value - expectedSet).TotalMinutes), 0, 3.0);
        Assert.InRange(snap.DaylightDuration.TotalHours, 9.9, 10.3);
        Assert.InRange(snap.ArcProgress, 0.45, 0.56);
    }

    [Fact]
    public void Calculate_ShanghaiSummerSolstice_MatchesAstronomicalSunriseAndSunset()
    {
        var noon = new DateTimeOffset(2026, 6, 21, 12, 0, 0, ChinaOffset);

        var snap = SunMoonCalculator.Calculate(ShanghaiLat, ShanghaiLon, noon, "上海");

        Assert.True(snap.IsDaytime);
        Assert.NotNull(snap.Sunrise);
        Assert.NotNull(snap.Sunset);

        // Shanghai summer solstice: sunrise ~04:50, sunset ~19:01
        var expectedRise = new DateTimeOffset(2026, 6, 21, 4, 50, 0, ChinaOffset);
        var expectedSet = new DateTimeOffset(2026, 6, 21, 19, 1, 0, ChinaOffset);
        Assert.InRange(Math.Abs((snap.Sunrise!.Value - expectedRise).TotalMinutes), 0, 3.0);
        Assert.InRange(Math.Abs((snap.Sunset!.Value - expectedSet).TotalMinutes), 0, 3.0);
        Assert.InRange(snap.DaylightDuration.TotalHours, 14.0, 14.4);
    }

    [Fact]
    public void Calculate_DaytimeProgression_MovesAlongArcAndShiftsOrangeRedNearSunset()
    {
        var morning = new DateTimeOffset(2026, 12, 21, 8, 30, 0, ChinaOffset);
        var midday = new DateTimeOffset(2026, 12, 21, 12, 0, 0, ChinaOffset);
        var nearSunset = new DateTimeOffset(2026, 12, 21, 16, 42, 0, ChinaOffset);

        var snapMorning = SunMoonCalculator.Calculate(ShanghaiLat, ShanghaiLon, morning, "上海");
        var snapMidday = SunMoonCalculator.Calculate(ShanghaiLat, ShanghaiLon, midday, "上海");
        var snapSunset = SunMoonCalculator.Calculate(ShanghaiLat, ShanghaiLon, nearSunset, "上海");

        Assert.True(snapMorning.IsDaytime && snapMidday.IsDaytime && snapSunset.IsDaytime);
        Assert.True(snapMorning.ArcProgress < snapMidday.ArcProgress);
        Assert.True(snapMidday.ArcProgress < snapSunset.ArcProgress);
        Assert.True(snapMidday.SolarElevationDeg > snapMorning.SolarElevationDeg);
        Assert.True(snapMidday.SolarElevationDeg > snapSunset.SolarElevationDeg);

        // Near sunset, orb should shift warm orange-red (high R, significantly lower G & B than midday gold)
        Assert.True(snapSunset.OrbColor.R >= 230);
        Assert.True(snapSunset.OrbColor.B < snapMidday.OrbColor.B);
        Assert.True(snapSunset.OrbColor.G < snapMidday.OrbColor.G);
        Assert.True(snapSunset.Phase is SolarCyclePhase.Sunset or SolarCyclePhase.GoldenHour);
    }

    [Fact]
    public void Calculate_CrossMidnightNighttime_SwitchesToMoonWithContinuousCountdown()
    {
        var lateEvening = new DateTimeOffset(2026, 12, 21, 22, 30, 0, ChinaOffset);
        var preDawn = new DateTimeOffset(2026, 12, 22, 3, 30, 0, ChinaOffset);

        var snapEvening = SunMoonCalculator.Calculate(ShanghaiLat, ShanghaiLon, lateEvening, "上海");
        var snapPreDawn = SunMoonCalculator.Calculate(ShanghaiLat, ShanghaiLon, preDawn, "上海");

        Assert.False(snapEvening.IsDaytime);
        Assert.False(snapPreDawn.IsDaytime);
        Assert.NotNull(snapEvening.PreviousSunset);
        Assert.NotNull(snapEvening.NextSunrise);
        Assert.NotNull(snapPreDawn.PreviousSunset);
        Assert.NotNull(snapPreDawn.NextSunrise);

        // Both belong to the exact same night interval (Dec 21 sunset -> Dec 22 sunrise)
        Assert.Equal(snapEvening.PreviousSunset!.Value.Date, snapPreDawn.PreviousSunset!.Value.Date);
        Assert.Equal(snapEvening.NextSunrise!.Value.Date, snapPreDawn.NextSunrise!.Value.Date);
        Assert.InRange(Math.Abs((snapEvening.NextSunrise.Value - snapPreDawn.NextSunrise.Value).TotalMinutes), 0, 1.0);

        Assert.True(snapPreDawn.ArcProgress > snapEvening.ArcProgress);
        Assert.InRange(snapEvening.ArcProgress, 0.30, 0.50);
        Assert.InRange(snapPreDawn.ArcProgress, 0.65, 0.88);
        Assert.True(snapPreDawn.CountdownToNextEvent < snapEvening.CountdownToNextEvent);
        Assert.InRange(snapPreDawn.CountdownToNextEvent.TotalHours, 3.0, 3.6);

        // Deep night ambient glow should be cool lunar blue (B > R)
        Assert.True(snapPreDawn.AmbientGlowColor.B > snapPreDawn.AmbientGlowColor.R);
    }

    [Theory]
    [InlineData(2025, 1, 29, 12, 36, MoonPhaseKind.NewMoon, 0.0, 0.04)]
    [InlineData(2025, 2, 5, 8, 2, MoonPhaseKind.FirstQuarter, 0.44, 0.56)]
    [InlineData(2025, 2, 12, 13, 53, MoonPhaseKind.FullMoon, 0.96, 1.0)]
    [InlineData(2025, 2, 20, 17, 32, MoonPhaseKind.LastQuarter, 0.44, 0.56)]
    public void Calculate_KnownLunarDates_MatchesMoonPhaseAndIllumination(
        int year, int month, int day, int hour, int minute,
        MoonPhaseKind expectedPhase, double minIllum, double maxIllum)
    {
        var utc = new DateTimeOffset(year, month, day, hour, minute, 0, TimeSpan.Zero);

        var snap = SunMoonCalculator.Calculate(ShanghaiLat, ShanghaiLon, utc, "Test");

        Assert.Equal(expectedPhase, snap.MoonPhase);
        Assert.InRange(snap.MoonIllumination, minIllum, maxIllum);
        Assert.InRange(snap.MoonPhaseFraction, 0.0, 1.0);
        Assert.InRange(snap.MoonAgeDays, 0.0, 29.6);
    }

    [Fact]
    public void Calculate_SouthernHemisphere_SetsFlag()
    {
        var time = new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.FromHours(11));

        var sydney = SunMoonCalculator.Calculate(-33.8688, 151.2093, time, "Sydney");
        var shanghai = SunMoonCalculator.Calculate(ShanghaiLat, ShanghaiLon, time, "Shanghai");

        Assert.True(sydney.IsSouthernHemisphere);
        Assert.False(shanghai.IsSouthernHemisphere);
    }

    [Fact]
    public void Calculate_PolarDayAndPolarNight_HandlesGracefullyWithoutNaN()
    {
        var summerArctic = new DateTimeOffset(2026, 6, 21, 12, 0, 0, TimeSpan.FromHours(2));
        var winterArctic = new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.FromHours(2));

        var polarDay = SunMoonCalculator.Calculate(70.0, 25.0, summerArctic, "Tromsø");
        var polarNight = SunMoonCalculator.Calculate(70.0, 25.0, winterArctic, "Tromsø");

        Assert.True(polarDay.IsPolarDay);
        Assert.True(polarDay.IsDaytime);
        Assert.False(double.IsNaN(polarDay.ArcProgress));
        Assert.False(double.IsNaN(polarDay.SolarElevationDeg));
        Assert.InRange(polarDay.ArcProgress, 0.0, 1.0);
        Assert.Equal(SolarCyclePhase.PolarDay, polarDay.Phase);

        Assert.True(polarNight.IsPolarNight);
        Assert.False(polarNight.IsDaytime);
        Assert.False(double.IsNaN(polarNight.ArcProgress));
        Assert.False(double.IsNaN(polarNight.SolarElevationDeg));
        Assert.InRange(polarNight.ArcProgress, 0.0, 1.0);
        Assert.Equal(SolarCyclePhase.PolarNight, polarNight.Phase);
    }

    [Fact]
    public void FormatDuration_FormatsHoursAndMinutesCleanly()
    {
        Assert.Equal("2h 05m", SunMoonCalculator.FormatDuration(TimeSpan.FromMinutes(125)));
        Assert.Equal("42m", SunMoonCalculator.FormatDuration(TimeSpan.FromMinutes(42)));
        Assert.Equal("1m", SunMoonCalculator.FormatDuration(TimeSpan.FromSeconds(15)));
    }
}
