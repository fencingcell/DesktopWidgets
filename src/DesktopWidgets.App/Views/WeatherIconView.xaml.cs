using System.Windows;
using System.Windows.Controls;

namespace DesktopWidgets.App.Views;

public partial class WeatherIconView : System.Windows.Controls.UserControl
{
    public static readonly DependencyProperty WeatherCodeProperty =
        DependencyProperty.Register(
            nameof(WeatherCode),
            typeof(int),
            typeof(WeatherIconView),
            new PropertyMetadata(-1, OnWeatherCodeChanged));

    public int WeatherCode
    {
        get => (int)GetValue(WeatherCodeProperty);
        set => SetValue(WeatherCodeProperty, value);
    }

    public WeatherIconView()
    {
        InitializeComponent();
        ApplyVisualForCode(-1);
    }

    private static void OnWeatherCodeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is WeatherIconView view)
        {
            view.ApplyVisualForCode((int)e.NewValue);
        }
    }

    private void ApplyVisualForCode(int code)
    {
        SunLayer.Visibility = Visibility.Collapsed;
        MiniSunLayer.Visibility = Visibility.Collapsed;
        CloudLayer.Visibility = Visibility.Collapsed;
        FogLayer.Visibility = Visibility.Collapsed;
        RainLayer.Visibility = Visibility.Collapsed;
        SnowLayer.Visibility = Visibility.Collapsed;
        StormLayer.Visibility = Visibility.Collapsed;

        // Supports both WMO codes (Open-Meteo: 0..99) and WWO codes (wttr.in: 113..395).
        switch (code)
        {
            case 0 or 113:
                SunLayer.Visibility = Visibility.Visible;
                break;

            case 1 or 2 or 116:
                MiniSunLayer.Visibility = Visibility.Visible;
                CloudLayer.Visibility = Visibility.Visible;
                break;

            case 3 or 119 or 122:
                CloudLayer.Visibility = Visibility.Visible;
                break;

            case 45 or 48 or 143 or 248 or 260:
                CloudLayer.Visibility = Visibility.Visible;
                FogLayer.Visibility = Visibility.Visible;
                break;

            case 51 or 53 or 55 or 56 or 57 or 61 or 63 or 65 or 66 or 67 or 80 or 81 or 82
                or 176 or 263 or 266 or 293 or 296 or 299 or 302 or 305 or 308 or 353 or 356 or 359:
                CloudLayer.Visibility = Visibility.Visible;
                RainLayer.Visibility = Visibility.Visible;
                break;

            case 71 or 73 or 75 or 77 or 85 or 86
                or 179 or 227 or 323 or 326 or 329 or 332 or 335 or 338:
                CloudLayer.Visibility = Visibility.Visible;
                SnowLayer.Visibility = Visibility.Visible;
                break;

            case 95 or 96 or 99 or 200 or 386 or 389:
                CloudLayer.Visibility = Visibility.Visible;
                StormLayer.Visibility = Visibility.Visible;
                break;

            default:
                MiniSunLayer.Visibility = Visibility.Visible;
                CloudLayer.Visibility = Visibility.Visible;
                break;
        }
    }
}
