using System.Windows;
using System.Windows.Media.Animation;
using DesktopWidgets.Core.Config;
using DesktopWidgets.Core.Localization;
using DesktopWidgets.Core.Models;
using DesktopWidgets.Core.Services;

namespace DesktopWidgets.App.Views;

public partial class WeatherWidget : WidgetWindowBase
{
    public sealed record HourlyRow(string TimeText, int WeatherCode, string TempText);

    private AppLanguage _language = AppLanguage.ZhCN;
    private WeatherSnapshot? _lastSnapshot;
    private string _lastFallbackCity = string.Empty;

    public event Action? OpenWeatherSiteRequested;
    protected override bool HasClickAction => true;

    public WeatherWidget() : base("weather")
    {
        InitializeComponent();
        ApplyLanguage(AppLanguage.ZhCN);
    }

    public void ApplyLanguage(AppLanguage language)
    {
        _language = language;
        var s = AppStrings.For(language);
        ToolTip = s.WeatherClickTooltip;
        StaleDot.ToolTip = s.WeatherStaleTooltip;
        UpdateSnapshot(_lastSnapshot, _lastFallbackCity);
    }

    protected override void OnCardClicked() => OpenWeatherSiteRequested?.Invoke();

    protected override void OnHoverStateChanged(bool isHovered)
    {
        var to = isHovered ? 0.92 : 0.0;
        var anim = new DoubleAnimation(HoverCueText.Opacity, to, TimeSpan.FromMilliseconds(160))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        anim.Completed += (_, _) => HoverCueText.Opacity = to;
        HoverCueText.Opacity = to;
        HoverCueText.BeginAnimation(OpacityProperty, anim);
    }

    public void UpdateSnapshot(WeatherSnapshot? snapshot, string fallbackCity)
    {
        _lastSnapshot = snapshot;
        _lastFallbackCity = fallbackCity;
        var s = AppStrings.For(_language);

        if (snapshot is null)
        {
            CityText.Text = string.IsNullOrWhiteSpace(fallbackCity) ? s.WeatherLocating : fallbackCity;
            TempText.Text = "--°";
            CurrentWeatherIcon.WeatherCode = 2;
            ConditionText.Text = s.WeatherWaitingNetwork;
            HighLowText.Visibility = Visibility.Collapsed;
            HumidityText.Text = s.WeatherHumidityPlaceholder;
            StaleDot.Visibility = Visibility.Visible;
            HourlyList.ItemsSource = null;
            return;
        }

        var (localizedCondition, _) = WmoWeatherCodeMapper.Map(snapshot.WeatherCode, _language);
        CityText.Text = snapshot.CityName;
        TempText.Text = $"{Math.Round(snapshot.TemperatureCelsius):0}°";
        CurrentWeatherIcon.WeatherCode = snapshot.WeatherCode;
        ConditionText.Text = string.Format(
            s.WeatherFeelsLikeFormat,
            localizedCondition,
            Math.Round(snapshot.ApparentTemperatureCelsius));
        HighLowText.Text = string.Format(
            s.WeatherHighLowFormat,
            Math.Round(snapshot.TodayMaxCelsius),
            Math.Round(snapshot.TodayMinCelsius));
        HighLowText.Visibility = Visibility.Visible;
        HumidityText.Text = string.Format(s.WeatherHumidityFormat, snapshot.HumidityPercent);
        StaleDot.Visibility = snapshot.IsStale ? Visibility.Visible : Visibility.Collapsed;

        HourlyList.ItemsSource = snapshot.UpcomingHours
            .Take(4)
            .Select(h => new HourlyRow(
                h.Time.LocalDateTime.ToString("HH:mm"),
                h.WeatherCode,
                $"{Math.Round(h.TemperatureCelsius):0}°"))
            .ToList();
    }
}
