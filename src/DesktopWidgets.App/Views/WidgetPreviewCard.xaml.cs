using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using DesktopWidgets.Core.Config;
using DesktopWidgets.Core.Localization;
using DesktopWidgets.Core.Models;
using DesktopWidgets.Core.Services;
using WpfBrush = System.Windows.Media.Brush;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfOrientation = System.Windows.Controls.Orientation;
using WpfPoint = System.Windows.Point;
using WpfUserControl = System.Windows.Controls.UserControl;

namespace DesktopWidgets.App.Views;

public partial class WidgetPreviewCard : WpfUserControl
{
    private const double DragThresholdDip = 8.0;

    private bool _isPointerDown;
    private bool _isDraggingOut;
    private WpfPoint _pointerDownScreenDip;
    private bool _isEnabledOnDesktop;
    private bool _showCaption = true;

    public string WidgetKey { get; private set; } = string.Empty;
    public string DisplayTitle { get; private set; } = string.Empty;
    public bool SupportsDragToDesktop { get; set; } = true;

    public event Action<string>? CardClicked;
    public event Action<string>? QuickToggleRequested;
    public event Action<string, bool>? DragStateChanged;
    public event Action<string, double, double>? DroppedAtScreenDip;

    public WidgetPreviewCard()
    {
        InitializeComponent();
    }

    public void Configure(
        string widgetKey,
        string title,
        string subtitle,
        bool isEnabledOnDesktop,
        bool showCaption,
        bool showQuickToggle,
        double tileWidth,
        double tileHeight,
        AppLanguage language,
        WeatherSnapshot? liveWeather,
        IReadOnlyList<WirelessDeviceBattery> liveBatteries,
        int customApiCount,
        double latitude,
        double longitude)
    {
        WidgetKey = widgetKey;
        DisplayTitle = title;
        _isEnabledOnDesktop = isEnabledOnDesktop;
        _showCaption = showCaption;

        OuterStack.Width = tileWidth;
        TileContainer.Width = tileWidth;
        TileContainer.Height = tileHeight;
        CaptionPanel.Visibility = showCaption ? Visibility.Visible : Visibility.Collapsed;
        QuickToggleButton.Visibility = showQuickToggle ? Visibility.Visible : Visibility.Collapsed;

        TitleText.Text = title;
        SubtitleText.Text = subtitle;
        SubtitleText.SetResourceReference(
            TextBlock.ForegroundProperty,
            isEnabledOnDesktop ? "AccentBlue" : "TextMuted");

        ApplyBadgeVisual();
        PreviewHost.Content = BuildPreviewVisual(widgetKey, language, liveWeather, liveBatteries, customApiCount, latitude, longitude, showQuickToggle);
    }

    public void UpdateEnabledState(bool isEnabledOnDesktop, string subtitle)
    {
        _isEnabledOnDesktop = isEnabledOnDesktop;
        SubtitleText.Text = subtitle;
        SubtitleText.SetResourceReference(
            TextBlock.ForegroundProperty,
            isEnabledOnDesktop ? "AccentBlue" : "TextMuted");
        ApplyBadgeVisual();
    }

    private void ApplyBadgeVisual()
    {
        if (_isEnabledOnDesktop)
        {
            QuickToggleButton.SetResourceReference(BackgroundProperty, "ActionBg");
            QuickToggleButton.SetResourceReference(BorderBrushProperty, "ActionBorder");
            PlusGlyph.Visibility = Visibility.Collapsed;
            CheckGlyph.Visibility = Visibility.Visible;
        }
        else
        {
            QuickToggleButton.SetResourceReference(BackgroundProperty, "ControlBg");
            QuickToggleButton.SetResourceReference(BorderBrushProperty, "CardBorder");
            PlusGlyph.Visibility = Visibility.Visible;
            CheckGlyph.Visibility = Visibility.Collapsed;
        }
    }

    private void OnQuickToggleClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        QuickToggleRequested?.Invoke(WidgetKey);
    }

    private void OnTileMouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        AnimateScale(1.022, 160);
    }

    private void OnTileMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isPointerDown)
        {
            AnimateScale(1.0, 160);
        }
    }

    private void OnTileMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject dep && IsInsideButton(dep)) return;

        _isPointerDown = true;
        _isDraggingOut = false;
        _pointerDownScreenDip = GetScreenDip(e);
        TileContainer.CaptureMouse();
        AnimateScale(0.985, 110);
        e.Handled = true;
    }

    private void OnTileMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isPointerDown || !SupportsDragToDesktop) return;

        var current = GetScreenDip(e);
        var dx = current.X - _pointerDownScreenDip.X;
        var dy = current.Y - _pointerDownScreenDip.Y;
        if (!_isDraggingOut && Math.Sqrt(dx * dx + dy * dy) >= DragThresholdDip)
        {
            _isDraggingOut = true;
            Mouse.OverrideCursor = System.Windows.Input.Cursors.SizeAll;
            DragStateChanged?.Invoke(WidgetKey, true);
        }
    }

    private void OnTileMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isPointerDown) return;

        var wasDragging = _isDraggingOut;
        _isPointerDown = false;
        _isDraggingOut = false;
        TileContainer.ReleaseMouseCapture();
        Mouse.OverrideCursor = null;
        AnimateScale(TileContainer.IsMouseOver ? 1.022 : 1.0, 140);

        if (wasDragging)
        {
            DragStateChanged?.Invoke(WidgetKey, false);
            var drop = GetScreenDip(e);
            DroppedAtScreenDip?.Invoke(WidgetKey, drop.X, drop.Y);
        }
        else
        {
            CardClicked?.Invoke(WidgetKey);
        }
        e.Handled = true;
    }

    private WpfPoint GetScreenDip(System.Windows.Input.MouseEventArgs e)
    {
        var screenPx = TileContainer.PointToScreen(e.GetPosition(TileContainer));
        var source = PresentationSource.FromVisual(this);
        return source?.CompositionTarget is { } target
            ? target.TransformFromDevice.Transform(screenPx)
            : screenPx;
    }

    private static bool IsInsideButton(DependencyObject? dep)
    {
        while (dep is not null)
        {
            if (dep is System.Windows.Controls.Primitives.ButtonBase) return true;
            dep = VisualTreeHelper.GetParent(dep);
        }
        return false;
    }

    private void AnimateScale(double target, int ms)
    {
        if (!SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast)
        {
            TileScale.ScaleX = target;
            TileScale.ScaleY = target;
            return;
        }

        var animX = new DoubleAnimation(TileScale.ScaleX, target, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        var animY = new DoubleAnimation(TileScale.ScaleY, target, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        TileScale.ScaleX = target;
        TileScale.ScaleY = target;
        TileScale.BeginAnimation(ScaleTransform.ScaleXProperty, animX);
        TileScale.BeginAnimation(ScaleTransform.ScaleYProperty, animY);
    }

    private static UIElement BuildPreviewVisual(
        string key,
        AppLanguage lang,
        WeatherSnapshot? weather,
        IReadOnlyList<WirelessDeviceBattery> batteries,
        int customApiCount,
        double latitude,
        double longitude,
        bool hasTopRightBadge) => key switch
    {
        "system" => BuildSystemPreview(lang),
        "media" => BuildMediaPreview(lang),
        "audio" => BuildAudioPreview(lang),
        "battery" => BuildBatteryPreview(lang, batteries),
        "weather" => BuildWeatherPreview(lang, weather, hasTopRightBadge),
        "sunmoon" => BuildSunMoonPreview(lang, latitude, longitude),
        "calendar" => BuildCalendarPreview(lang),
        "customapi" => BuildCustomApiPreview(lang, customApiCount),
        _ => new Grid()
    };

    private static UIElement BuildSystemPreview(AppLanguage lang)
    {
        var s = AppStrings.For(lang);
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = MakeText(s.SysTitle, 9.5, FontWeights.SemiBold, "TextMuted");
        header.Margin = new Thickness(2, 0, 26, 5);
        root.Children.Add(header);

        var duo = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        duo.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        duo.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
        duo.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(duo, 1);

        duo.Children.Add(MakeStatCapsule("CPU", "24%", "48°", 0.24, ColorBrush(0x38, 0x9E, 0xF8)));
        var gpu = MakeStatCapsule("GPU", "18%", "37°", 0.18, ColorBrush(0x63, 0xC6, 0xFA));
        Grid.SetColumn(gpu, 2);
        duo.Children.Add(gpu);
        root.Children.Add(duo);

        var bottom = MakeInnerPill(new Thickness(7, 5, 7, 5));
        Grid.SetRow(bottom, 2);
        var bottomGrid = new Grid();
        bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var mem = MakeText($"{s.SysMemory} 52%", 9.5, FontWeights.Medium, "TextSecondary");
        var net = MakeText("↓ 2.4 MB/s", 9.5, FontWeights.SemiBold, "SuccessInk");
        Grid.SetColumn(net, 1);
        bottomGrid.Children.Add(mem);
        bottomGrid.Children.Add(net);
        bottom.Child = bottomGrid;
        root.Children.Add(bottom);

        return root;
    }

    private static Border MakeStatCapsule(string label, string pct, string temp, double fill, WpfBrush accent)
    {
        var box = MakeInnerPill(new Thickness(7, 5, 7, 5));
        var sp = new StackPanel();
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.Children.Add(MakeText(label, 8.5, FontWeights.SemiBold, "TextMuted"));
        var t = MakeText(temp, 8.5, FontWeights.SemiBold, "AccentBlue");
        Grid.SetColumn(t, 1);
        top.Children.Add(t);
        sp.Children.Add(top);

        var val = MakeText(pct, 16, FontWeights.SemiBold, "TextPrimary");
        val.Margin = new Thickness(0, 1, 0, 4);
        sp.Children.Add(val);

        sp.Children.Add(MakeMiniBar(fill, accent));
        box.Child = sp;
        return box;
    }

    private static UIElement BuildMediaPreview(AppLanguage lang)
    {
        var isEn = lang == AppLanguage.EnUS;
        var root = new Grid { VerticalAlignment = VerticalAlignment.Center };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var top = new Grid { Margin = new Thickness(0, 0, 26, 8) };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var art = new Border
        {
            Width = 44,
            Height = 44,
            CornerRadius = new CornerRadius(11),
            Margin = new Thickness(0, 0, 9, 0),
            Background = new LinearGradientBrush(
                WpfColor.FromRgb(0xFA, 0x2D, 0x48),
                WpfColor.FromRgb(0x7B, 0x4D, 0xFF),
                45)
        };
        art.Child = new TextBlock
        {
            Text = "♪",
            FontSize = 18,
            Foreground = WpfBrushes.White,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        top.Children.Add(art);

        var meta = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(meta, 1);
        meta.Children.Add(MakeText(isEn ? "Midnight Glass" : "夜色液态", 12, FontWeights.SemiBold, "TextPrimary"));
        var artist = MakeText(isEn ? "Apple Music" : "Apple Music · 同步歌词", 9.5, FontWeights.Normal, "TextSecondary");
        artist.Margin = new Thickness(0, 2, 0, 0);
        meta.Children.Add(artist);
        top.Children.Add(meta);
        root.Children.Add(top);

        var bar = MakeMiniBar(0.62, ColorBrush(0xFA, 0x2D, 0x48));
        bar.Margin = new Thickness(0, 0, 0, 8);
        Grid.SetRow(bar, 1);
        root.Children.Add(bar);

        var controls = new Grid();
        Grid.SetRow(controls, 2);
        controls.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        controls.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var time = MakeText("02:14 / 03:38", 9, FontWeights.Normal, "TextMuted");
        time.VerticalAlignment = VerticalAlignment.Center;
        controls.Children.Add(time);

        var btns = new StackPanel { Orientation = WpfOrientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(btns, 1);
        btns.Children.Add(MakeMiniIcon("M1,1 V8 M8,1.2 L2.8,4.5 L8,7.8 Z", 9, 9));
        var playPill = MakeInnerPill(new Thickness(6, 4, 5, 4));
        playPill.CornerRadius = new CornerRadius(11);
        playPill.Margin = new Thickness(6, 0, 6, 0);
        playPill.Child = MakeMiniIcon("M1,0.5 L8.5,4.5 L1,8.5 Z", 9, 9);
        btns.Children.Add(playPill);
        btns.Children.Add(MakeMiniIcon("M8,1 V8 M1,1.2 L6.2,4.5 L1,7.8 Z", 9, 9));
        controls.Children.Add(btns);
        root.Children.Add(controls);

        return root;
    }

    private static UIElement BuildAudioPreview(AppLanguage lang)
    {
        var isEn = lang == AppLanguage.EnUS;
        var root = new StackPanel { VerticalAlignment = VerticalAlignment.Center };

        var top = new Grid { Margin = new Thickness(0, 0, 26, 9) };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var devPill = MakeInnerPill(new Thickness(8, 5, 8, 5));
        devPill.CornerRadius = new CornerRadius(10);
        devPill.Child = MakeText(isEn ? "Headphones ▾" : "无线耳机 ▾", 10, FontWeights.SemiBold, "TextPrimary");
        top.Children.Add(devPill);

        var micDot = MakeInnerPill(new Thickness(6, 5, 6, 5));
        micDot.CornerRadius = new CornerRadius(10);
        micDot.Margin = new Thickness(5, 0, 0, 0);
        micDot.Child = MakeText("≡", 10, FontWeights.Bold, "TextSecondary");
        Grid.SetColumn(micDot, 1);
        top.Children.Add(micDot);
        root.Children.Add(top);

        var volPill = MakeInnerPill(new Thickness(8, 8, 8, 8));
        var volGrid = new Grid();
        volGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        volGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var sliderWrap = new Grid { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        sliderWrap.Children.Add(MakeMiniBar(0.68, ColorBrush(0x30, 0xB0, 0xC7), 5));
        var knob = new Ellipse
        {
            Width = 10,
            Height = 10,
            Fill = WpfBrushes.White,
            Stroke = ColorBrush(0x30, 0xB0, 0xC7),
            StrokeThickness = 1.5,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
            Margin = new Thickness(82, 0, 0, 0)
        };
        sliderWrap.Children.Add(knob);
        volGrid.Children.Add(sliderWrap);

        var pct = MakeText("68%", 10.5, FontWeights.SemiBold, "TextPrimary");
        Grid.SetColumn(pct, 1);
        volGrid.Children.Add(pct);
        volPill.Child = volGrid;
        root.Children.Add(volPill);

        return root;
    }

    private static UIElement BuildBatteryPreview(AppLanguage lang, IReadOnlyList<WirelessDeviceBattery> liveBatteries)
    {
        var s = AppStrings.For(lang);
        var isEn = lang == AppLanguage.EnUS;
        var root = new StackPanel();

        var count = liveBatteries.Count > 0 ? liveBatteries.Count : 2;
        var header = MakeText($"{s.BatteryTitle} · {string.Format(CultureInfo.CurrentCulture, s.BatteryCountFormat, count)}", 9.5, FontWeights.SemiBold, "TextMuted");
        header.Margin = new Thickness(2, 0, 26, 6);
        root.Children.Add(header);

        var well = MakeInnerPill(new Thickness(8, 6, 8, 6));
        var list = new StackPanel();
        var items = liveBatteries.Count > 0
            ? liveBatteries.Take(2).Select(d => (d.Name, d.Percentage, d.IsCharging == true)).ToList()
            : [(isEn ? "Headphones" : "蓝牙耳机", 86, false), (isEn ? "Wireless Mouse" : "无线鼠标", 54, true)];

        for (var i = 0; i < items.Count; i++)
        {
            if (i > 0)
            {
                var div = new Border { Height = 1, Margin = new Thickness(0, 6, 0, 6) };
                div.SetResourceReference(Border.BackgroundProperty, "DividerBrush");
                list.Children.Add(div);
            }

            var (name, pct, charging) = items[i];
            var row = new StackPanel();
            var top = new Grid { Margin = new Thickness(0, 0, 0, 3) };
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.Children.Add(MakeText(name, 10, FontWeights.Medium, "TextPrimary"));
            var p = MakeText(charging ? $"⚡ {pct}%" : $"{pct}%", 10, FontWeights.SemiBold, pct <= 20 ? "DangerInk" : "SuccessInk");
            Grid.SetColumn(p, 1);
            top.Children.Add(p);
            row.Children.Add(top);
            row.Children.Add(MakeMiniBar(Math.Clamp(pct, 0, 100) / 100.0, pct <= 20 ? ColorBrush(0xFB, 0x71, 0x85) : ColorBrush(0x30, 0xD1, 0x58)));
            list.Children.Add(row);
        }

        well.Child = list;
        root.Children.Add(well);
        return root;
    }

    private static UIElement BuildWeatherPreview(AppLanguage lang, WeatherSnapshot? weather, bool hasTopRightBadge)
    {
        var isEn = lang == AppLanguage.EnUS;
        var city = !string.IsNullOrWhiteSpace(weather?.CityName) ? weather!.CityName : (isEn ? "Hangzhou" : "杭州");
        var temp = weather is not null ? $"{Math.Round(weather.TemperatureCelsius):0}°" : "22°";
        var cond = !string.IsNullOrWhiteSpace(weather?.ConditionText)
            ? weather!.ConditionText
            : (isEn ? "Mostly Sunny" : "大部晴朗");
        var hiLo = weather is not null
            ? (isEn ? $"H {Math.Round(weather.TodayMaxCelsius):0}° L {Math.Round(weather.TodayMinCelsius):0}°" : $"最高{Math.Round(weather.TodayMaxCelsius):0}° 最低{Math.Round(weather.TodayMinCelsius):0}°")
            : (isEn ? "H 26° L 15°" : "最高26° 最低15°");

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var top = new Grid { Margin = new Thickness(2, 0, hasTopRightBadge ? 28 : 2, 4) };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(MakeText($"{city} ↗", 10.5, FontWeights.SemiBold, "TextPrimary"));
        var bigTemp = MakeText(temp, 28, FontWeights.Light, "TextPrimary");
        bigTemp.Margin = new Thickness(-1, -3, 0, -2);
        left.Children.Add(bigTemp);
        top.Children.Add(left);

        var right = new StackPanel
        {
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(right, 1);
        var sun = new Ellipse
        {
            Width = 14,
            Height = 14,
            Fill = new RadialGradientBrush(WpfColor.FromRgb(0xFF, 0xE5, 0x5C), WpfColor.FromRgb(0xFF, 0xA8, 0x00)),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            Margin = new Thickness(0, 0, 0, 3)
        };
        right.Children.Add(sun);
        var condText = MakeText(cond, 9.5, FontWeights.Medium, "TextPrimary");
        condText.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
        right.Children.Add(condText);
        var rangeText = MakeText(hiLo, 8.8, FontWeights.Normal, "TextSecondary");
        rangeText.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
        right.Children.Add(rangeText);
        top.Children.Add(right);
        root.Children.Add(top);

        var forecast = MakeInnerPill(new Thickness(4, 5, 4, 5));
        Grid.SetRow(forecast, 1);
        var slots = new UniformGrid { Rows = 1, Columns = 4 };
        var hourly = weather?.UpcomingHours.Take(4).ToList();
        var fallback = isEn
            ? new[] { ("Now", "22°"), ("10h", "23°"), ("11h", "24°"), ("12h", "25°") }
            : new[] { ("现在", "22°"), ("10时", "23°"), ("11时", "24°"), ("12时", "25°") };
        for (var i = 0; i < 4; i++)
        {
            var label = hourly is not null && i < hourly.Count
                ? (i == 0 ? (isEn ? "Now" : "现在") : hourly[i].Time.ToString("HH:00", CultureInfo.InvariantCulture))
                : fallback[i].Item1;
            var tVal = hourly is not null && i < hourly.Count
                ? $"{Math.Round(hourly[i].TemperatureCelsius):0}°"
                : fallback[i].Item2;

            var col = new StackPanel { HorizontalAlignment = System.Windows.HorizontalAlignment.Center };
            var lt = MakeText(label, 8.5, FontWeights.Normal, "TextMuted");
            lt.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
            col.Children.Add(lt);
            col.Children.Add(new Ellipse
            {
                Width = 7,
                Height = 7,
                Margin = new Thickness(0, 2, 0, 2),
                Fill = ColorBrush(0xFF, 0xBE, 0x2E)
            });
            var tv = MakeText(tVal, 9.5, FontWeights.SemiBold, "TextPrimary");
            tv.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
            col.Children.Add(tv);
            slots.Children.Add(col);
        }
        forecast.Child = slots;
        root.Children.Add(forecast);

        return root;
    }

    private static UIElement BuildSunMoonPreview(AppLanguage lang, double lat, double lon)
    {
        var isEn = lang == AppLanguage.EnUS;
        var snap = SunMoonCalculator.Calculate(lat, lon, DateTimeOffset.Now, string.Empty);
        var primaryLabel = snap.IsDaytime ? (isEn ? "Sunset" : "日落") : (isEn ? "Sunrise" : "日出");
        var primaryTime = snap.IsDaytime
            ? (snap.Sunset?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "17:12")
            : (snap.NextSunrise?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "06:48");
        var secondaryText = snap.IsDaytime
            ? $"{(isEn ? "Sunrise" : "日出")}: {snap.Sunrise?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "06:41"}"
            : $"{(isEn ? "Sunset" : "日落")}: {snap.PreviousSunset?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "16:58"}";

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new StackPanel { HorizontalAlignment = System.Windows.HorizontalAlignment.Center };
        var labelRow = new StackPanel { Orientation = WpfOrientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Center };
        labelRow.Children.Add(new Ellipse
        {
            Width = 8,
            Height = 8,
            Margin = new Thickness(0, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Fill = new RadialGradientBrush(WpfColor.FromRgb(0xFF, 0xEA, 0x70), WpfColor.FromRgb(0xF5, 0x9E, 0x0B))
        });
        var topLabel = MakeText(primaryLabel, 9.5, FontWeights.SemiBold, "AccentWarm");
        topLabel.VerticalAlignment = VerticalAlignment.Center;
        labelRow.Children.Add(topLabel);
        header.Children.Add(labelRow);
        var time = MakeText(primaryTime, 22, FontWeights.SemiBold, "TextPrimary");
        time.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
        time.Margin = new Thickness(0, -1, 0, 0);
        header.Children.Add(time);
        root.Children.Add(header);

        // Signature horizon + golden arc matching the reference tile
        var arcCanvas = new Canvas { Height = 36, Width = 186, HorizontalAlignment = System.Windows.HorizontalAlignment.Center };
        Grid.SetRow(arcCanvas, 1);
        var horizon = new Line { X1 = 6, Y1 = 22, X2 = 180, Y2 = 22, StrokeThickness = 1 };
        horizon.SetResourceReference(Shape.StrokeProperty, "DividerBrush");
        arcCanvas.Children.Add(horizon);

        var arcPath = new System.Windows.Shapes.Path
        {
            Stroke = ColorBrush(0xF5, 0xB8, 0x2E),
            StrokeThickness = 2,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Data = Geometry.Parse("M 10,27 Q 93,-2 176,27")
        };
        arcCanvas.Children.Add(arcPath);

        var p = Math.Clamp(snap.ArcProgress, 0.12, 0.88);
        var dotX = 10 + (176 - 10) * p;
        var dotY = (1 - p) * (1 - p) * 27 + 2 * (1 - p) * p * -2 + p * p * 27;
        var orb = new Ellipse
        {
            Width = 9,
            Height = 9,
            Fill = new RadialGradientBrush(WpfColor.FromRgb(0xFF, 0xF5, 0xB8), WpfColor.FromRgb(0xFF, 0xB3, 0x00)),
            Stroke = WpfBrushes.White,
            StrokeThickness = 1.2
        };
        Canvas.SetLeft(orb, dotX - 4.5);
        Canvas.SetTop(orb, dotY - 4.5);
        arcCanvas.Children.Add(orb);
        root.Children.Add(arcCanvas);

        var footer = MakeText(secondaryText, 9.5, FontWeights.Medium, "TextSecondary");
        footer.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);

        return root;
    }

    private static UIElement BuildCalendarPreview(AppLanguage lang)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var s = AppStrings.For(lang);
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = MakeText(string.Format(CultureInfo.CurrentCulture, s.CalendarMonthHeaderFormat, today), 10.5, FontWeights.SemiBold, "DangerInk");
        header.Margin = new Thickness(2, 0, 26, 5);
        root.Children.Add(header);

        var well = MakeInnerPill(new Thickness(6, 5, 6, 5));
        Grid.SetRow(well, 1);
        var grid = new UniformGrid { Rows = 4, Columns = 7 };
        var days = s.CalendarWeekdaysMon.Split(',');
        foreach (var wd in days.Take(7))
        {
            var t = MakeText(wd[..Math.Min(1, wd.Length)], 8, FontWeights.SemiBold, "TextMuted");
            t.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
            t.VerticalAlignment = VerticalAlignment.Center;
            grid.Children.Add(t);
        }

        var startDay = Math.Max(1, today.Day - 10);
        for (var i = 0; i < 21; i++)
        {
            var d = startDay + i;
            if (d > DateTime.DaysInMonth(today.Year, today.Month))
            {
                grid.Children.Add(new Grid());
                continue;
            }
            var isToday = d == today.Day;
            var cell = new Grid();
            if (isToday)
            {
                var badge = new Border
                {
                    Width = 17,
                    Height = 17,
                    CornerRadius = new CornerRadius(8.5),
                    Background = ColorBrush(0xFF, 0x3B, 0x30)
                };
                var num = new TextBlock
                {
                    Text = d.ToString(CultureInfo.InvariantCulture),
                    FontSize = 8.5,
                    FontWeight = FontWeights.Bold,
                    Foreground = WpfBrushes.White,
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                badge.Child = num;
                cell.Children.Add(badge);
            }
            else
            {
                var stack = new StackPanel { HorizontalAlignment = System.Windows.HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                var num = MakeText(d.ToString(CultureInfo.InvariantCulture), 8.5, FontWeights.Medium, "TextPrimary");
                num.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
                stack.Children.Add(num);
                if (i % 5 == 1 || i % 7 == 3)
                {
                    stack.Children.Add(new Border
                    {
                        Width = 10,
                        Height = 2,
                        CornerRadius = new CornerRadius(1),
                        Background = i % 2 == 0 ? ColorBrush(0x00, 0x7A, 0xFF) : ColorBrush(0x30, 0xD1, 0x58)
                    });
                }
                cell.Children.Add(stack);
            }
            grid.Children.Add(cell);
        }

        well.Child = grid;
        root.Children.Add(well);
        return root;
    }

    private static UIElement BuildCustomApiPreview(AppLanguage lang, int apiCount)
    {
        var s = AppStrings.For(lang);
        var isEn = lang == AppLanguage.EnUS;
        var root = new StackPanel();

        var header = MakeText(
            apiCount > 0 ? string.Format(CultureInfo.CurrentCulture, s.GalleryCustomApiCountFormat, apiCount) : "JSON API",
            9.5, FontWeights.SemiBold, "TextMuted");
        header.Margin = new Thickness(2, 0, 26, 6);
        root.Children.Add(header);

        var well = MakeInnerPill(new Thickness(8, 6, 8, 6));
        var rows = new StackPanel();
        var samples = isEn
            ? new[] { ("Endpoint", "200 OK"), ("Latency", "28 ms"), ("Active", $"{Math.Max(1, apiCount)} card") }
            : new[] { ("接口状态", "200 OK"), ("延迟", "28 ms"), ("已建卡片", $"{apiCount} 张") };
        for (var i = 0; i < samples.Length; i++)
        {
            if (i > 0)
            {
                var div = new Border { Height = 1, Margin = new Thickness(0, 5, 0, 5) };
                div.SetResourceReference(Border.BackgroundProperty, "DividerBrush");
                rows.Children.Add(div);
            }
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(MakeText(samples[i].Item1, 9.5, FontWeights.Normal, "TextSecondary"));
            var v = MakeText(samples[i].Item2, 9.5, FontWeights.SemiBold, i == 0 ? "SuccessInk" : "TextPrimary");
            Grid.SetColumn(v, 1);
            g.Children.Add(v);
            rows.Children.Add(g);
        }
        well.Child = rows;
        root.Children.Add(well);
        return root;
    }

    private static Border MakeInnerPill(Thickness padding)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(11),
            Padding = padding,
            BorderThickness = new Thickness(0.8)
        };
        border.SetResourceReference(Border.BackgroundProperty, "PreviewInnerBg");
        border.SetResourceReference(Border.BorderBrushProperty, "DividerBrush");
        return border;
    }

    private static Border MakeMiniBar(double fraction, WpfBrush fill, double height = 3.5)
    {
        var track = new Border { Height = height, CornerRadius = new CornerRadius(height / 2) };
        track.SetResourceReference(Border.BackgroundProperty, "PreviewTrackBg");
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Clamp(fraction, 0.05, 1.0), GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.01, 1.0 - Math.Clamp(fraction, 0.05, 1.0)), GridUnitType.Star) });
        var bar = new Border { CornerRadius = new CornerRadius(height / 2), Background = fill };
        grid.Children.Add(bar);
        track.Child = grid;
        return track;
    }

    private static TextBlock MakeText(string text, double size, FontWeight weight, string brushKey)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = size,
            FontWeight = weight,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Typography.SetNumeralAlignment(tb, FontNumeralAlignment.Tabular);
        tb.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        return tb;
    }

    private static System.Windows.Shapes.Path MakeMiniIcon(string data, double w, double h)
    {
        var p = new System.Windows.Shapes.Path
        {
            Width = w,
            Height = h,
            Stretch = Stretch.Uniform,
            Data = Geometry.Parse(data)
        };
        p.SetResourceReference(Shape.FillProperty, "TextPrimary");
        return p;
    }

    private static SolidColorBrush ColorBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(WpfColor.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
