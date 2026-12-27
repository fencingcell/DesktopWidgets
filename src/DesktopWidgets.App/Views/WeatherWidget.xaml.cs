using System.Windows;
using DesktopWidgets.Core.Models;

namespace DesktopWidgets.App.Views;

public partial class WeatherWidget : WidgetWindowBase
{
    public sealed record HourlyRow(string TimeText, string IconGlyph, string TempText);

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
            IconGlyphText.Text = "☁";
            ConditionText.Text = "等待联网刷新";
            HighLowText.Text = "Open-Meteo";
            StaleDot.Visibility = Visibility.Visible;
            HourlyList.ItemsSource = null;
            return;
        }

        CityText.Text = snapshot.CityName;
        TempText.Text = $"{Math.Round(snapshot.TemperatureCelsius):0}°";
        IconGlyphText.Text = snapshot.IconGlyph;
        ConditionText.Text = $"{snapshot.ConditionText} · 体感 {Math.Round(snapshot.ApparentTemperatureCelsius):0}°";
        HighLowText.Text = $"H {Math.Round(snapshot.TodayMaxCelsius):0}°  L {Math.Round(snapshot.TodayMinCelsius):0}° · 湿 {snapshot.HumidityPercent}%";
        StaleDot.Visibility = snapshot.IsStale ? Visibility.Visible : Visibility.Collapsed;

        HourlyList.ItemsSource = snapshot.UpcomingHours
            .Take(4)
            .Select(h => new HourlyRow(
                h.Time.LocalDateTime.ToString("HH:mm"),
                h.IconGlyph,
                $"{Math.Round(h.TemperatureCelsius):0}°"))
            .ToList();
    }
}
