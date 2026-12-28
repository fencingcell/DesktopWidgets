using DesktopWidgets.Core.Models;

namespace DesktopWidgets.Core.Services;

/// <summary>
/// Pure offline astronomical calculator for the Sun &amp; Moon Arc widget.
/// Uses NOAA solar equations (with 1-pass sunrise/sunset refinement) and Jean Meeus Eq. 48.4 lunar phase formulas.
/// </summary>
public static class SunMoonCalculator
{
    private const double SynodicMonthDays = 29.530588853;
    private const double SunriseSunsetZenithDeg = 90.833;
    private const double GoldenHourZenithDeg = 84.0; // +6° solar elevation
    private static readonly DateTimeOffset J2000Utc = new(2000, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly record struct SolarParams(double DeclinationRad, double EquationOfTimeMinutes);

    private readonly record struct DailySolarEvents(
        DateTimeOffset? Sunrise,
        DateTimeOffset? Sunset,
        DateTimeOffset SolarNoon,
        DateTimeOffset? GoldenHourStart,
        bool IsPolarDay,
        bool IsPolarNight);

    public static SunMoonSnapshot Calculate(
        double latitude,
        double longitude,
        DateTimeOffset localTime,
        string cityName)
    {
        var clampedLat = Math.Clamp(latitude, -89.9, 89.9);
        var clampedLon = Math.Clamp(longitude, -180.0, 180.0);

        var elevationDeg = ComputeSolarElevationDeg(clampedLat, clampedLon, localTime);
        var today = ComputeDailySolarEvents(clampedLat, clampedLon, localTime.Date, localTime.Offset);
        var (moonFraction, moonIllumination, moonAgeDays, moonPhase) = ComputeMoonPhase(localTime);

        bool isDaytime;
        bool isPolarDay = today.IsPolarDay;
        bool isPolarNight = today.IsPolarNight;
        double arcProgress;
        DateTimeOffset? sunrise = today.Sunrise;
        DateTimeOffset? sunset = today.Sunset;
        DateTimeOffset? previousSunset = null;
        DateTimeOffset? nextSunrise = null;
        DateTimeOffset? displaySolarNoon = today.SolarNoon;
        DateTimeOffset? goldenHourStart = today.GoldenHourStart;
        TimeSpan daylightDuration;
        TimeSpan countdown;

        if (isPolarDay)
        {
            isDaytime = true;
            daylightDuration = TimeSpan.FromHours(24);
            countdown = TimeSpan.Zero;
            arcProgress = Math.Clamp(localTime.TimeOfDay.TotalHours / 24.0, 0.0, 1.0);
        }
        else if (isPolarNight)
        {
            isDaytime = false;
            daylightDuration = TimeSpan.Zero;
            countdown = TimeSpan.Zero;
            arcProgress = Math.Clamp(localTime.TimeOfDay.TotalHours / 24.0, 0.0, 1.0);
        }
        else
        {
            var todayRise = today.Sunrise!.Value;
            var todaySet = today.Sunset!.Value;
            daylightDuration = todaySet > todayRise ? todaySet - todayRise : TimeSpan.Zero;

            if (localTime >= todayRise && localTime < todaySet)
            {
                isDaytime = true;
                var totalSec = Math.Max(1.0, (todaySet - todayRise).TotalSeconds);
                arcProgress = Math.Clamp((localTime - todayRise).TotalSeconds / totalSec, 0.0, 1.0);
                countdown = todaySet - localTime;
            }
            else if (localTime < todayRise)
            {
                isDaytime = false;
                var yesterday = ComputeDailySolarEvents(clampedLat, clampedLon, localTime.Date.AddDays(-1), localTime.Offset);
                previousSunset = yesterday.Sunset ?? todayRise.AddHours(-12);
                nextSunrise = todayRise;
                countdown = todayRise - localTime;

                var nightSec = Math.Max(1.0, (nextSunrise.Value - previousSunset.Value).TotalSeconds);
                arcProgress = Math.Clamp((localTime - previousSunset.Value).TotalSeconds / nightSec, 0.0, 1.0);
            }
            else
            {
                isDaytime = false;
                var tomorrow = ComputeDailySolarEvents(clampedLat, clampedLon, localTime.Date.AddDays(1), localTime.Offset);
                previousSunset = todaySet;
                nextSunrise = tomorrow.Sunrise ?? todaySet.AddHours(12);
                countdown = nextSunrise.Value - localTime;
                displaySolarNoon = tomorrow.SolarNoon;
                if (tomorrow.Sunrise.HasValue && tomorrow.Sunset.HasValue && tomorrow.Sunset > tomorrow.Sunrise)
                {
                    daylightDuration = tomorrow.Sunset.Value - tomorrow.Sunrise.Value;
                }

                var nightSec = Math.Max(1.0, (nextSunrise.Value - previousSunset.Value).TotalSeconds);
                arcProgress = Math.Clamp((localTime - previousSunset.Value).TotalSeconds / nightSec, 0.0, 1.0);
            }
        }

        if (countdown < TimeSpan.Zero)
        {
            countdown = TimeSpan.Zero;
        }

        var isBeforeNoon = localTime < today.SolarNoon;
        var phase = ClassifySolarPhase(elevationDeg, isDaytime, isBeforeNoon, isPolarDay, isPolarNight);
        var (orbColor, glowColor, glowStrength) = ComputeLighting(elevationDeg, moonIllumination, isDaytime);

        return new SunMoonSnapshot(
            CityName: string.IsNullOrWhiteSpace(cityName) ? "--" : cityName.Trim(),
            Latitude: clampedLat,
            Longitude: clampedLon,
            LocalTime: localTime,
            IsDaytime: isDaytime,
            Phase: phase,
            SolarElevationDeg: elevationDeg,
            ArcProgress: arcProgress,
            Sunrise: sunrise,
            Sunset: sunset,
            PreviousSunset: previousSunset,
            NextSunrise: nextSunrise,
            SolarNoon: displaySolarNoon,
            GoldenHourStart: goldenHourStart,
            DaylightDuration: daylightDuration,
            CountdownToNextEvent: countdown,
            IsPolarDay: isPolarDay,
            IsPolarNight: isPolarNight,
            MoonPhaseFraction: moonFraction,
            MoonIllumination: moonIllumination,
            MoonAgeDays: moonAgeDays,
            MoonPhase: moonPhase,
            IsSouthernHemisphere: clampedLat < 0,
            OrbColor: orbColor,
            AmbientGlowColor: glowColor,
            AmbientGlowStrength: glowStrength);
    }

    public static string FormatDuration(TimeSpan span)
    {
        if (span <= TimeSpan.Zero)
        {
            return "0m";
        }

        var totalMinutes = Math.Max(1, (int)Math.Ceiling(span.TotalMinutes));
        var hours = totalMinutes / 60;
        var minutes = totalMinutes % 60;
        return hours > 0 ? $"{hours}h {minutes:D2}m" : $"{minutes}m";
    }

    private static double ToJulianDay(DateTimeOffset time)
        => 2451545.0 + (time.ToUniversalTime() - J2000Utc).TotalDays;

    private static SolarParams ComputeSolarParams(DateTimeOffset time)
    {
        var jd = ToJulianDay(time);
        var t = (jd - 2451545.0) / 36525.0;

        var l0 = NormalizeDegrees(280.46646 + t * (36000.76983 + 0.0003032 * t));
        var m = 357.52911 + t * (35999.05029 - 0.0001537 * t);
        var mRad = DegToRad(m);
        var e = 0.016708634 - t * (0.000042037 + 0.0000001267 * t);

        var sunEqCenter =
            Math.Sin(mRad) * (1.914602 - t * (0.004817 + 0.000014 * t)) +
            Math.Sin(2.0 * mRad) * (0.019993 - 0.000101 * t) +
            Math.Sin(3.0 * mRad) * 0.000289;

        var sunTrueLong = l0 + sunEqCenter;
        var omega = 125.04 - 1934.136 * t;
        var sunAppLong = sunTrueLong - 0.00569 - 0.00478 * Math.Sin(DegToRad(omega));

        var meanObliq = 23.0 + (26.0 + (21.448 - t * (46.815 + t * (0.00059 - t * 0.001813))) / 60.0) / 60.0;
        var obliqCorr = meanObliq + 0.00256 * Math.Cos(DegToRad(omega));
        var obliqCorrRad = DegToRad(obliqCorr);

        var declRad = Math.Asin(Math.Sin(obliqCorrRad) * Math.Sin(DegToRad(sunAppLong)));

        var y = Math.Tan(obliqCorrRad / 2.0);
        y *= y;

        var l0Rad = DegToRad(l0);
        var eqTime = 4.0 * RadToDeg(
            y * Math.Sin(2.0 * l0Rad) -
            2.0 * e * Math.Sin(mRad) +
            4.0 * e * y * Math.Sin(mRad) * Math.Cos(2.0 * l0Rad) -
            0.5 * y * y * Math.Sin(4.0 * l0Rad) -
            1.25 * e * e * Math.Sin(2.0 * mRad));

        return new SolarParams(declRad, eqTime);
    }

    private static double ComputeSolarElevationDeg(double latDeg, double lonDeg, DateTimeOffset localTime)
    {
        var p = ComputeSolarParams(localTime);
        var tzMin = localTime.Offset.TotalMinutes;
        var timeMin = localTime.TimeOfDay.TotalMinutes;
        var trueSolarTime = NormalizeMinutes(timeMin + p.EquationOfTimeMinutes + 4.0 * lonDeg - tzMin);

        var hourAngleDeg = trueSolarTime / 4.0 - 180.0;
        var latRad = DegToRad(latDeg);
        var haRad = DegToRad(hourAngleDeg);

        var cosZenith = Math.Clamp(
            Math.Sin(latRad) * Math.Sin(p.DeclinationRad) +
            Math.Cos(latRad) * Math.Cos(p.DeclinationRad) * Math.Cos(haRad),
            -1.0,
            1.0);

        var zenithDeg = RadToDeg(Math.Acos(cosZenith));
        var rawElevation = 90.0 - zenithDeg;

        // Standard NOAA atmospheric refraction approximation
        double refractionDeg;
        if (rawElevation > 85.0)
        {
            refractionDeg = 0.0;
        }
        else if (rawElevation > 5.0)
        {
            var tanE = Math.Tan(DegToRad(rawElevation));
            refractionDeg = (58.1 / tanE - 0.07 / (tanE * tanE * tanE) + 0.000086 / Math.Pow(tanE, 5)) / 3600.0;
        }
        else if (rawElevation > -0.575)
        {
            refractionDeg = (1735.0 + rawElevation * (-518.2 + rawElevation * (103.4 + rawElevation * (-12.79 + rawElevation * 0.711)))) / 3600.0;
        }
        else
        {
            var tanE = Math.Tan(DegToRad(rawElevation));
            refractionDeg = Math.Abs(tanE) > 1e-6 ? (-20.772 / tanE) / 3600.0 : 0.0;
            refractionDeg = Math.Clamp(refractionDeg, 0.0, 0.6);
        }

        return rawElevation + refractionDeg;
    }

    private static DailySolarEvents ComputeDailySolarEvents(double latDeg, double lonDeg, DateTime localDate, TimeSpan offset)
    {
        var dayStart = new DateTimeOffset(localDate.Year, localDate.Month, localDate.Day, 0, 0, 0, offset);
        var noonProbe = dayStart.AddHours(12);
        var pNoon = ComputeSolarParams(noonProbe);
        var tzMin = offset.TotalMinutes;

        var noonMin = 720.0 - 4.0 * lonDeg - pNoon.EquationOfTimeMinutes + tzMin;
        var solarNoon = dayStart.AddMinutes(noonMin);

        // Refine solar noon once
        var pNoonRefined = ComputeSolarParams(solarNoon);
        noonMin = 720.0 - 4.0 * lonDeg - pNoonRefined.EquationOfTimeMinutes + tzMin;
        solarNoon = dayStart.AddMinutes(noonMin);

        var (riseCosHa, riseHaDeg) = SolveHourAngle(latDeg, pNoonRefined.DeclinationRad, SunriseSunsetZenithDeg);
        if (riseCosHa < -1.0)
        {
            return new DailySolarEvents(null, null, solarNoon, null, IsPolarDay: true, IsPolarNight: false);
        }
        if (riseCosHa > 1.0)
        {
            return new DailySolarEvents(null, null, solarNoon, null, IsPolarDay: false, IsPolarNight: true);
        }

        // First-pass sunrise/sunset
        var riseEst = dayStart.AddMinutes(noonMin - 4.0 * riseHaDeg);
        var setEst = dayStart.AddMinutes(noonMin + 4.0 * riseHaDeg);

        // Second-pass refinement using actual declination & EoT at rise/set moments
        var sunrise = RefineSolarEvent(latDeg, lonDeg, dayStart, tzMin, riseEst, SunriseSunsetZenithDeg, isRising: true) ?? riseEst;
        var sunset = RefineSolarEvent(latDeg, lonDeg, dayStart, tzMin, setEst, SunriseSunsetZenithDeg, isRising: false) ?? setEst;

        // Afternoon golden hour start (+6° elevation)
        DateTimeOffset? goldenHour = null;
        var (goldCosHa, goldHaDeg) = SolveHourAngle(latDeg, pNoonRefined.DeclinationRad, GoldenHourZenithDeg);
        if (goldCosHa is >= -1.0 and <= 1.0)
        {
            var goldEst = dayStart.AddMinutes(noonMin + 4.0 * goldHaDeg);
            goldenHour = RefineSolarEvent(latDeg, lonDeg, dayStart, tzMin, goldEst, GoldenHourZenithDeg, isRising: false) ?? goldEst;
        }
        else if (sunset > solarNoon)
        {
            goldenHour = sunset.AddMinutes(-40);
        }

        return new DailySolarEvents(sunrise, sunset, solarNoon, goldenHour, IsPolarDay: false, IsPolarNight: false);
    }

    private static DateTimeOffset? RefineSolarEvent(
        double latDeg,
        double lonDeg,
        DateTimeOffset dayStart,
        double tzMin,
        DateTimeOffset estimate,
        double zenithDeg,
        bool isRising)
    {
        var p = ComputeSolarParams(estimate);
        var (cosHa, haDeg) = SolveHourAngle(latDeg, p.DeclinationRad, zenithDeg);
        if (cosHa < -1.0 || cosHa > 1.0)
        {
            return null;
        }

        var refinedNoonMin = 720.0 - 4.0 * lonDeg - p.EquationOfTimeMinutes + tzMin;
        var eventMin = isRising
            ? refinedNoonMin - 4.0 * haDeg
            : refinedNoonMin + 4.0 * haDeg;
        return dayStart.AddMinutes(eventMin);
    }

    private static (double CosHa, double HaDeg) SolveHourAngle(double latDeg, double declRad, double zenithDeg)
    {
        var latRad = DegToRad(latDeg);
        var zenithRad = DegToRad(zenithDeg);
        var denom = Math.Cos(latRad) * Math.Cos(declRad);
        if (Math.Abs(denom) < 1e-9)
        {
            return (0.0, 90.0);
        }

        var cosHa = Math.Cos(zenithRad) / denom - Math.Tan(latRad) * Math.Tan(declRad);
        if (cosHa < -1.0 || cosHa > 1.0)
        {
            return (cosHa, 0.0);
        }

        return (cosHa, RadToDeg(Math.Acos(cosHa)));
    }

    private static (double Fraction, double Illumination, double AgeDays, MoonPhaseKind Phase) ComputeMoonPhase(DateTimeOffset time)
    {
        var jd = ToJulianDay(time);
        var t = (jd - 2451545.0) / 36525.0;
        var t2 = t * t;
        var t3 = t2 * t;
        var t4 = t3 * t;

        // Jean Meeus, Astronomical Algorithms, Ch. 47 & 48
        var d = NormalizeDegrees(297.8501921 + 445267.1114034 * t - 0.0018819 * t2 + t3 / 545868.0 - t4 / 113065000.0);
        var m = NormalizeDegrees(357.5291092 + 35999.0502909 * t - 0.0001536 * t2 + t3 / 24490000.0);
        var mp = NormalizeDegrees(134.9633964 + 477198.8675055 * t + 0.0087414 * t2 + t3 / 69699.0 - t4 / 14712000.0);

        var dRad = DegToRad(d);
        var mRad = DegToRad(m);
        var mpRad = DegToRad(mp);

        var correctedElongDeg = NormalizeDegrees(
            d
            + 6.289 * Math.Sin(mpRad)
            - 2.100 * Math.Sin(mRad)
            + 1.274 * Math.Sin(2.0 * dRad - mpRad)
            + 0.658 * Math.Sin(2.0 * dRad)
            + 0.214 * Math.Sin(2.0 * mpRad)
            + 0.110 * Math.Sin(dRad));

        var fraction = correctedElongDeg / 360.0;
        var illumination = Math.Clamp((1.0 - Math.Cos(DegToRad(correctedElongDeg))) * 0.5, 0.0, 1.0);
        var ageDays = fraction * SynodicMonthDays;

        var phase = fraction switch
        {
            < 0.03 or >= 0.97 => MoonPhaseKind.NewMoon,
            < 0.22 => MoonPhaseKind.WaxingCrescent,
            < 0.28 => MoonPhaseKind.FirstQuarter,
            < 0.47 => MoonPhaseKind.WaxingGibbous,
            < 0.53 => MoonPhaseKind.FullMoon,
            < 0.72 => MoonPhaseKind.WaningGibbous,
            < 0.78 => MoonPhaseKind.LastQuarter,
            _ => MoonPhaseKind.WaningCrescent
        };

        return (fraction, illumination, ageDays, phase);
    }

    private static SolarCyclePhase ClassifySolarPhase(
        double elevationDeg,
        bool isDaytime,
        bool isBeforeNoon,
        bool isPolarDay,
        bool isPolarNight)
    {
        if (isPolarDay) return SolarCyclePhase.PolarDay;
        if (isPolarNight) return SolarCyclePhase.PolarNight;

        if (isDaytime)
        {
            if (isBeforeNoon)
            {
                if (elevationDeg < 5.0) return SolarCyclePhase.Dawn;
                if (elevationDeg < 22.0) return SolarCyclePhase.Morning;
                return SolarCyclePhase.Midday;
            }

            if (elevationDeg < 3.5) return SolarCyclePhase.Sunset;
            if (elevationDeg < 11.0) return SolarCyclePhase.GoldenHour;
            return SolarCyclePhase.Midday;
        }

        if (elevationDeg >= -6.0)
        {
            return isBeforeNoon ? SolarCyclePhase.Dawn : SolarCyclePhase.Dusk;
        }
        if (elevationDeg >= -12.0)
        {
            return SolarCyclePhase.Twilight;
        }
        return SolarCyclePhase.DeepNight;
    }

    private static (RgbColor OrbColor, RgbColor GlowColor, double GlowStrength) ComputeLighting(
        double elevationDeg,
        double moonIllumination,
        bool isDaytime)
    {
        var nightStrength = 0.38 + 0.34 * moonIllumination;

        // Ambient glass glow smoothly sweeps with real solar altitude
        var (glowColor, glowStrength) = elevationDeg switch
        {
            <= -12.0 => (new RgbColor(123, 167, 224), nightStrength),
            <= -6.0 => LerpGlow(
                new RgbColor(123, 167, 224), nightStrength,
                new RgbColor(110, 122, 216), 0.58,
                (elevationDeg + 12.0) / 6.0),
            <= -1.0 => LerpGlow(
                new RgbColor(110, 122, 216), 0.58,
                new RgbColor(220, 88, 68), 0.82,
                (elevationDeg + 6.0) / 5.0),
            <= 2.5 => LerpGlow(
                new RgbColor(220, 88, 68), 0.82,
                new RgbColor(246, 106, 56), 0.90,
                (elevationDeg + 1.0) / 3.5),
            <= 9.0 => LerpGlow(
                new RgbColor(246, 106, 56), 0.90,
                new RgbColor(244, 162, 82), 0.78,
                (elevationDeg - 2.5) / 6.5),
            <= 22.0 => LerpGlow(
                new RgbColor(244, 162, 82), 0.78,
                new RgbColor(239, 198, 108), 0.64,
                (elevationDeg - 9.0) / 13.0),
            <= 40.0 => LerpGlow(
                new RgbColor(239, 198, 108), 0.64,
                new RgbColor(242, 216, 150), 0.55,
                (elevationDeg - 22.0) / 18.0),
            _ => (new RgbColor(242, 216, 150), 0.55)
        };

        if (!isDaytime)
        {
            var moonOrb = elevationDeg > -6.0
                ? LerpColor(new RgbColor(220, 233, 250), new RgbColor(244, 216, 206), (elevationDeg + 6.0) / 6.0)
                : new RgbColor(220, 233, 250);
            return (moonOrb, glowColor, glowStrength);
        }

        // Daytime sun orb: golden midday -> warm apricot -> rich sunset orange-red near horizon
        var sunOrb = elevationDeg switch
        {
            <= 1.5 => new RgbColor(255, 96, 54),
            <= 6.0 => LerpColor(new RgbColor(255, 96, 54), new RgbColor(255, 160, 78), (elevationDeg - 1.5) / 4.5),
            <= 18.0 => LerpColor(new RgbColor(255, 160, 78), new RgbColor(248, 209, 112), (elevationDeg - 6.0) / 12.0),
            <= 38.0 => LerpColor(new RgbColor(248, 209, 112), new RgbColor(253, 229, 166), (elevationDeg - 18.0) / 20.0),
            _ => new RgbColor(253, 229, 166)
        };

        return (sunOrb, glowColor, glowStrength);
    }

    private static (RgbColor Color, double Strength) LerpGlow(
        RgbColor a, double sa, RgbColor b, double sb, double t)
    {
        var k = Math.Clamp(t, 0.0, 1.0);
        return (LerpColor(a, b, k), sa + (sb - sa) * k);
    }

    private static RgbColor LerpColor(RgbColor a, RgbColor b, double t)
    {
        var k = Math.Clamp(t, 0.0, 1.0);
        var r = (byte)Math.Round(a.R + (b.R - a.R) * k);
        var g = (byte)Math.Round(a.G + (b.G - a.G) * k);
        var bl = (byte)Math.Round(a.B + (b.B - a.B) * k);
        return new RgbColor(r, g, bl);
    }

    private static double DegToRad(double deg) => deg * (Math.PI / 180.0);
    private static double RadToDeg(double rad) => rad * (180.0 / Math.PI);

    private static double NormalizeDegrees(double deg)
    {
        var r = deg % 360.0;
        return r < 0 ? r + 360.0 : r;
    }

    private static double NormalizeMinutes(double min)
    {
        var r = min % 1440.0;
        return r < 0 ? r + 1440.0 : r;
    }
}
