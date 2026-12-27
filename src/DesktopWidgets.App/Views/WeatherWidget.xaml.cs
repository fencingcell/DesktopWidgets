using System.Windows;
using DesktopWidgets.Core.Models;

namespace DesktopWidgets.App.Views;

public partial class WeatherWidget : WidgetWindowBase
{
    public sealed record HourlyRow(string TimeText, int WeatherCode, string TempText);

    public event Action? OpenWeatherSiteRequested;
    protected override bool HasClickAction => true;

    public WeatherWidget() : base("weather")
    {
        InitializeComponent();
        ToolTip = "点击跳转权威天气详情页";
    }

    protected override void OnCardClicked() => OpenWeatherSiteRequested?.Invoke();

    public void UpdateSnapshot(WeatherSnapshot? snapshot, string fallbackCity)
    {
        if (snapshot is null)
        {
            CityText.Text = fallbackCity;
            TempText.Text = "--°";
            CurrentWeatherIcon.WeatherCode = 2;
            ConditionText.Text = "等待联网刷新";
            HighLowText.Text = "湿度 --%";
            StaleDot.Visibility = Visibility.Visible;
            HourlyList.ItemsSource = null;
            return;
        }

        CityText.Text = snapshot.CityName;
        TempText.Text = $"{Math.Round(snapshot.TemperatureCelsius):0}°";
        CurrentWeatherIcon.WeatherCode = snapshot.WeatherCode;
        ConditionText.Text = $"{snapshot.ConditionText} · 体感 {Math.Round(snapshot.ApparentTemperatureCelsius):0}°";
        HighLowText.Text = $"最高 {Math.Round(snapshot.TodayMaxCelsius):0}°  最低 {Math.Round(snapshot.TodayMinCelsius):0}° · 湿度 {snapshot.HumidityPercent}%";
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
