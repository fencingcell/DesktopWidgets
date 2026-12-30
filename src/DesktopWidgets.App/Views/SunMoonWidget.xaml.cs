using System.Globalization;
using System.Windows;
using System.Windows.Media;
using DesktopWidgets.Core.Config;
using DesktopWidgets.Core.Localization;
using DesktopWidgets.Core.Models;
using DesktopWidgets.Core.Services;
using WpfColor = System.Windows.Media.Color;
using WpfPoint = System.Windows.Point;

namespace DesktopWidgets.App.Views;

public partial class SunMoonWidget : WidgetWindowBase
{
    private static readonly Geometry UpArrowGeometry = Geometry.Parse("M 3.5,7.5 L 3.5,1 M 1,3.5 L 3.5,1 L 6,3.5");
    private static readonly Geometry DownArrowGeometry = Geometry.Parse("M 3.5,0.5 L 3.5,7 M 1,4.5 L 3.5,7 L 6,4.5");

    private AppLanguage _language = AppLanguage.ZhCN;
    private SunMoonSnapshot? _snapshot;
    private bool _isExpanded;

    protected override bool HasClickAction => true;

    public SunMoonWidget() : base("sunmoon")
    {
        InitializeComponent();
        ArcView.OrbPositionUpdated += _ => SyncAmbientGlow();
        SizeChanged += (_, _) => SyncAmbientGlow();
        ApplyLanguage(AppLanguage.ZhCN);
    }

    public void ApplyLanguage(AppLanguage language)
    {
        _language = language;
        var s = AppStrings.For(language);
        ToolTip = s.SunMoonClickTooltip;
        if (_snapshot is not null)
        {
            RenderSnapshot(_snapshot);
        }
    }

    public void UpdateSnapshot(SunMoonSnapshot snapshot)
    {
        _snapshot = snapshot;
        RenderSnapshot(snapshot);
    }

    protected override void OnCardClicked()
    {
        _isExpanded = !_isExpanded;
        DetailsPanel.Visibility = _isExpanded ? Visibility.Visible : Visibility.Collapsed;
        AnimateChevronRotation(ExpandChevronRotate, _isExpanded ? 180.0 : 0.0);
        if (_isExpanded)
        {
            AnimateDisclosureReveal(DetailsPanel);
        }
        UpdateLayout();
        SyncAmbientGlow();
    }

    private void RenderSnapshot(SunMoonSnapshot snap)
    {
        var s = AppStrings.For(_language);
        var moonName = GetMoonPhaseName(snap.MoonPhase, s);
        var illumPct = (int)Math.Round(snap.MoonIllumination * 100.0);

        CityText.Text = snap.CityName;
        PhaseDot.Fill = new SolidColorBrush(WpfColor.FromRgb(snap.OrbColor.R, snap.OrbColor.G, snap.OrbColor.B));

        if (snap.IsDaytime)
        {
            PhaseTitleText.Text = GetSolarPhaseName(snap.Phase, s);
            LeftArrowPath.Data = UpArrowGeometry;
            RightArrowPath.Data = DownArrowGeometry;
            LeftTimeText.Text = snap.Sunrise.HasValue ? snap.Sunrise.Value.ToString("HH:mm", CultureInfo.InvariantCulture) : "--:--";
            RightTimeText.Text = snap.Sunset.HasValue ? snap.Sunset.Value.ToString("HH:mm", CultureInfo.InvariantCulture) : "--:--";
            CountdownText.Text = snap.IsPolarDay
                ? s.SunMoonPolarDayCountdown
                : string.Format(CultureInfo.CurrentCulture, s.SunMoonUntilSunsetFormat, SunMoonCalculator.FormatDuration(snap.CountdownToNextEvent));
        }
        else
        {
            PhaseTitleText.Text = snap.IsPolarNight
                ? s.SunMoonPhasePolarNight
                : string.Format(CultureInfo.CurrentCulture, s.SunMoonMoonHeaderFormat, moonName, illumPct);
            LeftArrowPath.Data = DownArrowGeometry;
            RightArrowPath.Data = UpArrowGeometry;
            LeftTimeText.Text = snap.PreviousSunset.HasValue ? snap.PreviousSunset.Value.ToString("HH:mm", CultureInfo.InvariantCulture) : "--:--";
            RightTimeText.Text = snap.NextSunrise.HasValue ? snap.NextSunrise.Value.ToString("HH:mm", CultureInfo.InvariantCulture) : "--:--";
            CountdownText.Text = snap.IsPolarNight
                ? s.SunMoonPolarNightCountdown
                : string.Format(CultureInfo.CurrentCulture, s.SunMoonUntilSunriseFormat, SunMoonCalculator.FormatDuration(snap.CountdownToNextEvent));
        }

        // Expanded astronomical details
        Detail1Label.Text = s.SunMoonDaylightLabel;
        Detail1Value.Text = snap.DaylightDuration > TimeSpan.Zero
            ? SunMoonCalculator.FormatDuration(snap.DaylightDuration)
            : "--";

        if (snap.IsDaytime)
        {
            Detail2Label.Text = s.SunMoonElevationLabel;
            Detail2Value.Text = $"{Math.Round(snap.SolarElevationDeg):0}°";
            Detail3Label.Text = s.SunMoonGoldenHourLabel;
            Detail3Value.Text = snap.GoldenHourStart.HasValue
                ? snap.GoldenHourStart.Value.ToString("HH:mm", CultureInfo.InvariantCulture)
                : "--:--";
        }
        else
        {
            Detail2Label.Text = s.SunMoonMoonAgeLabel;
            Detail2Value.Text = string.Format(CultureInfo.CurrentCulture, s.SunMoonMoonAgeValueFormat, snap.MoonAgeDays);
            Detail3Label.Text = s.SunMoonSolarNoonLabel;
            Detail3Value.Text = snap.SolarNoon.HasValue
                ? snap.SolarNoon.Value.ToString("HH:mm", CultureInfo.InvariantCulture)
                : "--:--";
        }

        MoonSummaryText.Text = string.Format(
            CultureInfo.CurrentCulture,
            s.SunMoonMoonDetailFormat,
            moonName,
            illumPct,
            snap.MoonAgeDays);

        ArcView.Update(snap);
        SyncAmbientGlow();
    }

    private void SyncAmbientGlow()
    {
        if (_snapshot is null)
        {
            AmbientGlowOverlay.Background = null;
            SetLensAmbientGlow(null);
            return;
        }

        var (uvX, uvY) = ComputeOrbCardUv();
        var glowRgb = _snapshot.AmbientGlowColor;
        var strength = Math.Clamp(_snapshot.AmbientGlowStrength, 0.25, 1.0);

        // 1) Drive GPU HLSL Liquid Glass internal optical glow centered on the celestial body
        SetLensAmbientGlow(glowRgb, centerX: uvX, centerY: uvY, radiusScale: 1.15, strengthScale: strength);

        // 2) Synchronized WPF radial overlay (reinforces subtle glow & provides seamless SoftBlur/Acrylic fallback)
        var coreAlpha = (byte)Math.Round(175 * strength);
        var midAlpha = (byte)Math.Round(64 * strength);
        var overlayBrush = new RadialGradientBrush
        {
            Center = new WpfPoint(uvX, uvY),
            GradientOrigin = new WpfPoint(uvX, uvY),
            RadiusX = 0.62,
            RadiusY = 0.78
        };
        overlayBrush.GradientStops.Add(new GradientStop(WpfColor.FromArgb(coreAlpha, glowRgb.R, glowRgb.G, glowRgb.B), 0.0));
        overlayBrush.GradientStops.Add(new GradientStop(WpfColor.FromArgb(midAlpha, glowRgb.R, glowRgb.G, glowRgb.B), 0.48));
        overlayBrush.GradientStops.Add(new GradientStop(WpfColor.FromArgb(0x00, glowRgb.R, glowRgb.G, glowRgb.B), 1.0));
        overlayBrush.Freeze();
        AmbientGlowOverlay.Background = overlayBrush;
    }

    private (double UvX, double UvY) ComputeOrbCardUv()
    {
        var cardW = ActualWidth > 16 ? ActualWidth : Width;
        var cardH = ActualHeight > 16 ? ActualHeight : (_isExpanded ? 204.0 : 148.0);

        try
        {
            if (IsLoaded && ArcView.IsLoaded && ArcView.ActualWidth > 1 && ArcView.ActualHeight > 1)
            {
                var ptInCard = ArcView.TranslatePoint(ArcView.OrbCenterPoint, CardRootBorder);
                return (
                    Math.Clamp(ptInCard.X / cardW, 0.08, 0.92),
                    Math.Clamp(ptInCard.Y / cardH, 0.12, 0.75));
            }
        }
        catch { }

        // Fallback estimate before first layout pass
        var progress = _snapshot is not null ? Math.Clamp(_snapshot.ArcProgress, 0.0, 1.0) : 0.5;
        var fallbackX = 0.12 + 0.76 * progress;
        var fallbackY = _isExpanded
            ? 0.34 - 0.16 * Math.Sin(Math.PI * progress)
            : 0.48 - 0.22 * Math.Sin(Math.PI * progress);
        return (fallbackX, fallbackY);
    }

    private static string GetSolarPhaseName(SolarCyclePhase phase, LocalizedStrings s) => phase switch
    {
        SolarCyclePhase.DeepNight => s.SunMoonPhaseDeepNight,
        SolarCyclePhase.Twilight => s.SunMoonPhaseTwilight,
        SolarCyclePhase.Dawn => s.SunMoonPhaseDawn,
        SolarCyclePhase.Morning => s.SunMoonPhaseMorning,
        SolarCyclePhase.Midday => s.SunMoonPhaseMidday,
        SolarCyclePhase.GoldenHour => s.SunMoonPhaseGoldenHour,
        SolarCyclePhase.Sunset => s.SunMoonPhaseSunset,
        SolarCyclePhase.Dusk => s.SunMoonPhaseDusk,
        SolarCyclePhase.PolarDay => s.SunMoonPhasePolarDay,
        SolarCyclePhase.PolarNight => s.SunMoonPhasePolarNight,
        _ => s.SunMoonPhaseMidday
    };

    private static string GetMoonPhaseName(MoonPhaseKind phase, LocalizedStrings s) => phase switch
    {
        MoonPhaseKind.NewMoon => s.MoonPhaseNew,
        MoonPhaseKind.WaxingCrescent => s.MoonPhaseWaxingCrescent,
        MoonPhaseKind.FirstQuarter => s.MoonPhaseFirstQuarter,
        MoonPhaseKind.WaxingGibbous => s.MoonPhaseWaxingGibbous,
        MoonPhaseKind.FullMoon => s.MoonPhaseFull,
        MoonPhaseKind.WaningGibbous => s.MoonPhaseWaningGibbous,
        MoonPhaseKind.LastQuarter => s.MoonPhaseLastQuarter,
        MoonPhaseKind.WaningCrescent => s.MoonPhaseWaningCrescent,
        _ => s.MoonPhaseFull
    };
}
